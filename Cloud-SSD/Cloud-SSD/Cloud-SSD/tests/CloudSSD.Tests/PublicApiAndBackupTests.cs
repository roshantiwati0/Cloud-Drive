using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CloudSSD.App;
using CloudSSD.Core;
using Xunit;

namespace CloudSSD.Tests;

public sealed class PublicApiAndBackupTests
{
    [Fact]
    public void ApiKeyStore_hashes_tokens_enforces_scopes_and_revocation()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_keys_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var keyFile = Path.Combine(temp, "api-keys.json");
            var store = new ApiKeyStore(keyFile);

            var (rec, token) = store.CreateKey("CI Runner", ["files:upload"]);
            Assert.StartsWith("cssd_live_", token);
            Assert.Equal(rec.Prefix, token[..rec.Prefix.Length]);

            // Plaintext secret is never written to disk
            var diskJson = File.ReadAllText(keyFile);
            Assert.DoesNotContain(token, diskJson);
            Assert.Contains(rec.KeyHash, diskJson);

            // Valid bearer + matching scope succeeds and updates LastUsedAt
            var matched = store.ValidateBearer(token, "files:upload");
            Assert.NotNull(matched);
            Assert.NotNull(matched.LastUsedAt);

            // Unscoped permission rejected
            Assert.Null(store.ValidateBearer(token, "admin:delete"));

            // Reloaded store verifies identical hash
            var reloaded = new ApiKeyStore(keyFile);
            Assert.NotNull(reloaded.ValidateBearer(token, "files:upload"));

            // Revoke invalidates token immediately
            Assert.True(reloaded.Revoke(rec.Id));
            Assert.Null(reloaded.ValidateBearer(token, "files:upload"));

            // Running server instance (store) immediately sees CLI (reloaded) create & revoke updates
            var (cliRec, cliToken) = reloaded.CreateKey("Separate CLI Process", ["files:upload"]);
            Assert.NotNull(store.ValidateBearer(cliToken, "files:upload"));
            Assert.True(reloaded.Revoke(cliRec.Id));
            Assert.Null(store.ValidateBearer(cliToken, "files:upload"));
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public async Task Public_v1_uploads_accepts_raw_and_multipart_with_bearer_token_and_rejects_revoked()
    {
        await BridgeHarness.With(async env =>
        {
            var (rec, token) = env.Host.ApiKeys.CreateKey("Upload Bot", ["files:upload"]);
            var payload = Encoding.UTF8.GetBytes("hello-public-upload-stream-" + new string('Z', 4096));

            // 1. Raw octet-stream upload
            using var rawReq = new HttpRequestMessage(HttpMethod.Post, $"{env.Base}/api/v1/uploads?filename=raw_test.bin");
            rawReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            rawReq.Content = new ByteArrayContent(payload);
            rawReq.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var rawRes = await env.Http.SendAsync(rawReq);
            Assert.Equal(HttpStatusCode.Created, rawRes.StatusCode);
            var rawJson = await env.Json(rawRes);
            Assert.Equal(payload.Length, rawJson.GetProperty("bytes").GetInt64());
            var savedRaw = rawJson.GetProperty("destination").GetString()!;
            Assert.Equal(payload, await File.ReadAllBytesAsync(savedRaw));

            // 2. Multipart/form-data upload into subfolder
            Directory.CreateDirectory(Path.Combine(env.Cloud, "Incoming"));
            var boundary = "----CssdTestBoundary789";
            var multipartPayload = new MemoryStream();
            var mpHeader = Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"report.txt\"\r\nContent-Type: text/plain\r\n\r\n");
            var fileBody = Encoding.UTF8.GetBytes("multipart-line-1\nmultipart-line-2");
            var mpFooter = Encoding.UTF8.GetBytes($"\r\n--{boundary}--\r\n");
            multipartPayload.Write(mpHeader);
            multipartPayload.Write(fileBody);
            multipartPayload.Write(mpFooter);

            using var mpReq = new HttpRequestMessage(HttpMethod.Post, $"{env.Base}/api/v1/uploads?path=cloudssd:Incoming");
            mpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            mpReq.Content = new ByteArrayContent(multipartPayload.ToArray());
            mpReq.Content.Headers.TryAddWithoutValidation("Content-Type", $"multipart/form-data; boundary={boundary}");
            var mpRes = await env.Http.SendAsync(mpReq);
            Assert.Equal(HttpStatusCode.Created, mpRes.StatusCode);
            var mpJson = await env.Json(mpRes);
            Assert.Equal("report.txt", mpJson.GetProperty("file").GetString());
            Assert.Equal(fileBody, await File.ReadAllBytesAsync(Path.Combine(env.Cloud, "Incoming", "report.txt")));

            // 2b. Upload directly to received: and cloudssd: drive roots cleanly (RequireCreatable allows adding into root)
            using var recvReq = new HttpRequestMessage(HttpMethod.Post, $"{env.Base}/api/v1/uploads?path=received:&filename=root_recv.txt");
            recvReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            recvReq.Content = new ByteArrayContent("root-recv-ok"u8.ToArray());
            var recvRes = await env.Http.SendAsync(recvReq);
            Assert.Equal(HttpStatusCode.Created, recvRes.StatusCode);

            // 3. Revoked token is refused with 401
            Assert.True(env.Host.ApiKeys.Revoke(rec.Id));
            using var revokedReq = new HttpRequestMessage(HttpMethod.Post, $"{env.Base}/api/v1/uploads?filename=blocked.bin");
            revokedReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            revokedReq.Content = new ByteArrayContent([1, 2, 3]);
            var revokedRes = await env.Http.SendAsync(revokedReq);
            Assert.Equal(HttpStatusCode.Unauthorized, revokedRes.StatusCode);
        });
    }

    [Fact]
    public async Task ConfigBackupService_exports_validates_and_restores_with_safety_snapshot()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_cfgbak_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(temp);
            await using var host = AppHost.Create(paths);
            host.Settings.UploadRouting.Mode = "ff";
            host.Settings.UploadRouting.PriorityRemotes = ["accA", "accB"];
            host.SaveSettings();
            host.ApiKeys.CreateKey("Backup Key");

            var zipPath = Path.Combine(temp, "backup.zip");
            var manifest = ConfigBackupService.Export(paths, zipPath, host);
            Assert.True(File.Exists(zipPath));
            Assert.Contains("settings.json", manifest.Files);
            Assert.Contains("api-keys.json", manifest.Files);
            Assert.Contains("games.json", manifest.Files);

            // Mutate live settings cleanly
            host.Settings.UploadRouting.Mode = "rand";
            host.Settings.UploadRouting.PriorityRemotes = [];
            host.SaveSettings();
            Assert.Equal("rand", host.Settings.UploadRouting.Mode);

            // Restore from backup and reload into host
            var res = ConfigBackupService.Restore(paths, zipPath);
            Assert.True(res.Success);
            Assert.NotNull(res.SafetyBackupPath);
            Assert.True(File.Exists(res.SafetyBackupPath));
            host.ReloadSettingsFromDisk();
            Assert.Equal("ff", host.Settings.UploadRouting.Mode);
            Assert.Equal(["accA", "accB"], host.Settings.UploadRouting.PriorityRemotes);

            // Corrupted archive fails gracefully without touching disk
            var badZip = Path.Combine(temp, "bad.zip");
            await File.WriteAllTextAsync(badZip, "not a zip archive");
            Assert.False(ConfigBackupService.Restore(paths, badZip).Success);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }
}
