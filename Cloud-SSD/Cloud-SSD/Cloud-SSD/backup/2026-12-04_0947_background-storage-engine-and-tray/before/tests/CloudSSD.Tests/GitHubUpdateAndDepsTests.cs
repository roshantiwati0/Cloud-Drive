using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudSSD.App;
using CloudSSD.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CloudSSD.Tests;

public sealed class GitHubUpdateAndDepsTests
{
    [Fact]
    public void WinFspSetup_builds_silent_hidden_msi_arguments()
    {
        var args = WinFspSetup.BuildSilentMsiArgs(@"C:\app\tools\winfsp\winfsp-2.1.25156.msi");
        Assert.Contains("/qn", args);
        Assert.Contains("/norestart", args);
        Assert.Contains("ARPSYSTEMCOMPONENT=1", args);
    }

    [Fact]
    public void DependencyRepairService_parses_sha256sums_and_hashes_file()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_dep_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var f = Path.Combine(temp, "sample.bin");
            var bytes = Encoding.UTF8.GetBytes("cloud-ssd-integrity-test");
            File.WriteAllBytes(f, bytes);

            var expected = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Assert.Equal(expected, DependencyRepairService.ComputeSha256Hex(f));

            var sums = $"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  other.zip\n{expected} *rclone-v1.75.2-windows-amd64.zip\n";
            Assert.Equal(expected, DependencyRepairService.ParseSha256SumsLine(sums, "rclone-v1.75.2-windows-amd64.zip"));
            Assert.Null(DependencyRepairService.ParseSha256SumsLine(sums, "missing.zip"));
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    [Fact]
    public async Task GitHubUpdateService_enforces_plugin_gate_until_connected()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_upd_gate_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var calls = 0;
            var handler = new StubHttpHandler(_ =>
            {
                calls++;
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            await using var host = AppHost.Create(new AppPaths(temp));
            var svc = new GitHubUpdateService(host, NullLogger<GitHubUpdateService>.Instance, () => new HttpClient(handler), "0.9.0");

            Assert.True(host.Settings.Updates.RequirePluginConnection);
            Assert.False(svc.IsPluginUnlocked());

            var check = await svc.CheckForUpdatesAsync();
            Assert.Equal(UpdateCheckState.Locked, check.State);
            Assert.Equal(0, calls); // Must not hit GitHub while plugin gate is locked
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    [Fact]
    public async Task GitHubUpdateService_connects_private_repo_protects_token_and_verifies_download()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_upd_priv_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            // Minimal valid PE ("MZ") installer bytes
            var fakeExe = new byte[128];
            fakeExe[0] = (byte)'M';
            fakeExe[1] = (byte)'Z';
            Array.Fill(fakeExe, (byte)0x41, 2, fakeExe.Length - 2);
            var exeSha = Convert.ToHexString(SHA256.HashData(fakeExe)).ToLowerInvariant();
            const string token = "ghp_test_private_plugin_token_123456";

            var handler = new StubHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url == "https://api.github.com/user")
                {
                    Assert.Equal(token, req.Headers.Authorization?.Parameter);
                    return JsonResp(new { login = "roshan-dev" });
                }
                if (url == "https://api.github.com/repos/allproject121/Cloud-Drive")
                {
                    Assert.Equal(token, req.Headers.Authorization?.Parameter);
                    return JsonResp(new { full_name = "allproject121/Cloud-Drive", @private = true });
                }
                if (url == "https://api.github.com/repos/allproject121/Cloud-Drive/releases/latest")
                {
                    Assert.Equal(token, req.Headers.Authorization?.Parameter);
                    return JsonResp(new
                    {
                        tag_name = "v0.9.1",
                        body = $"SHA256 Cloud-SSD-0.9.1-setup.exe: {exeSha}",
                        assets = new object[]
                        {
                            new
                            {
                                name = "Cloud-SSD-0.9.1-setup.exe",
                                url = "https://api.github.com/repos/allproject121/Cloud-Drive/releases/assets/991",
                                browser_download_url = "https://github.com/allproject121/Cloud-Drive/releases/download/v0.9.1/Cloud-SSD-0.9.1-setup.exe",
                                size = fakeExe.Length
                            }
                        }
                    });
                }
                if (url == "https://api.github.com/repos/allproject121/Cloud-Drive/releases/assets/991")
                {
                    Assert.Equal(token, req.Headers.Authorization?.Parameter);
                    Assert.Contains(req.Headers.Accept, a => a.MediaType == "application/octet-stream");
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakeExe) };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            await using var host = AppHost.Create(new AppPaths(temp));
            var svc = new GitHubUpdateService(host, NullLogger<GitHubUpdateService>.Instance, () => new HttpClient(handler), "0.9.0");

            var conn = await svc.ConnectWithTokenAsync(token);
            Assert.True(conn.Connected);
            Assert.True(conn.RepoIsPrivate);
            Assert.Equal("roshan-dev", conn.Username);
            Assert.True(svc.IsPluginUnlocked());

            // Token must be DPAPI-encrypted on disk, never plaintext
            var rawSettings = File.ReadAllText(host.Paths.SettingsFile);
            Assert.DoesNotContain(token, rawSettings);

            var check = await svc.CheckForUpdatesAsync();
            Assert.Equal(UpdateCheckState.UpdateAvailable, check.State);
            Assert.NotNull(check.Update);
            Assert.Equal("0.9.1", check.Update.Version);
            Assert.True(check.Update.UsesGitHubAssetApi);

            var (dlOk, dlPath, _) = await svc.DownloadUpdateAsync(check.Update);
            Assert.True(dlOk);
            Assert.NotNull(dlPath);
            Assert.True(File.Exists(dlPath));
            Assert.Equal(fakeExe, File.ReadAllBytes(dlPath));

            // Disconnecting re-locks updates
            svc.DisconnectPlugin();
            Assert.False(svc.IsPluginUnlocked());
            var lockedCheck = await svc.CheckForUpdatesAsync();
            Assert.Equal(UpdateCheckState.Locked, lockedCheck.State);
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    [Fact]
    public async Task GitHubUpdateService_supports_public_repo_mode_and_rejects_bad_sha256()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_upd_pub_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var fakeExe = new byte[] { (byte)'M', (byte)'Z', 1, 2, 3, 4 };
            var handler = new StubHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.EndsWith("/releases/latest"))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (url.Contains("/contents/Cloud-SSD/Cloud-SSD/Cloud-SSD/update-manifest.json"))
                    return JsonResp(new
                    {
                        version = "0.9.2",
                        fileName = "Cloud-SSD-0.9.2-setup.exe",
                        repoFilePath = "Cloud-SSD/Cloud-SSD/Cloud-SSD/releases/Cloud-SSD-0.9.2-setup.exe",
                        sha256 = "0000000000000000000000000000000000000000000000000000000000000000",
                        sizeBytes = fakeExe.Length,
                        releaseNotes = "Public manifest test"
                    });
                if (url.EndsWith("/Cloud-SSD-0.9.2-setup.exe"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakeExe) };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            await using var host = AppHost.Create(new AppPaths(temp));
            host.Settings.Updates.RequirePluginConnection = false;
            var svc = new GitHubUpdateService(host, NullLogger<GitHubUpdateService>.Instance, () => new HttpClient(handler), "0.9.0");

            var check = await svc.CheckForUpdatesAsync();
            Assert.Equal(UpdateCheckState.UpdateAvailable, check.State);
            Assert.NotNull(check.Update);

            var (dlOk, dlPath, msg) = await svc.DownloadUpdateAsync(check.Update);
            Assert.False(dlOk);
            Assert.Null(dlPath);
            Assert.Contains("checksum mismatch", msg, StringComparison.OrdinalIgnoreCase);
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    [Fact]
    public void Version_comparison_handles_tags_and_prefixes()
    {
        Assert.True(GitHubUpdateService.IsNewerVersion("v0.9.1", "0.9.0"));
        Assert.True(GitHubUpdateService.IsNewerVersion("1.0.0", "0.9.9"));
        Assert.False(GitHubUpdateService.IsNewerVersion("v0.9.0", "0.9.0"));
        Assert.False(GitHubUpdateService.IsNewerVersion("0.8.9", "0.9.0"));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(fn(request));
    }

    private static HttpResponseMessage JsonResp(object obj) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(obj), Encoding.UTF8, "application/json")
        };
}
