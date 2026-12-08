using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using CloudSSD.App;
using Xunit;

namespace CloudSSD.Tests;

public sealed class FilesAndActivityTests
{
    [Fact]
    public async Task Search_supports_kind_and_size_filters_with_or_without_query()
    {
        await BridgeHarness.With(async env =>
        {
            var photos = Directory.CreateDirectory(Path.Combine(env.Cloud, "Photos"));
            await File.WriteAllBytesAsync(Path.Combine(photos.FullName, "small.jpg"), new byte[120]);
            await File.WriteAllBytesAsync(Path.Combine(photos.FullName, "large.jpg"), new byte[5000]);
            await File.WriteAllBytesAsync(Path.Combine(env.Cloud, "clip.mp4"), new byte[8000]);
            await File.WriteAllTextAsync(Path.Combine(env.Cloud, "notes.txt"), "hello world");

            // Query-less search filtered by kind=photos + minSize=1000 finds only large.jpg
            var res = await env.Get("/api/fs/search?path=cloudssd:&kind=photos&minSize=1000&maxSize=6000");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var json = await env.Json(res);
            var entries = json.GetProperty("entries");
            Assert.Equal(1, entries.GetArrayLength());
            Assert.Equal("large.jpg", entries[0].GetProperty("entry").GetProperty("name").GetString());

            // Missing query AND filters returns 400
            var emptyRes = await env.Get("/api/fs/search?path=cloudssd:");
            Assert.Equal(HttpStatusCode.BadRequest, emptyRes.StatusCode);
        });
    }

    [Fact]
    public async Task BatchZip_packages_selected_files_and_folders_and_blocks_traversal()
    {
        await BridgeHarness.With(async env =>
        {
            var sub = Directory.CreateDirectory(Path.Combine(env.Cloud, "Docs"));
            await File.WriteAllTextAsync(Path.Combine(sub.FullName, "readme.txt"), "zip-content-1");
            await File.WriteAllTextAsync(Path.Combine(env.Cloud, "top.md"), "zip-content-2");

            var body = new StringContent(
                JsonSerializer.Serialize(new { paths = new[] { "cloudssd:Docs", "cloudssd:top.md" }, name = "bundle.zip" }),
                Encoding.UTF8,
                "application/json");
            var res = await env.Http.PostAsync($"{env.Base}/api/fs/batch-zip?token={BridgeHarness.Shared}", body);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("application/zip", res.Content.Headers.ContentType?.MediaType);

            var zipBytes = await res.Content.ReadAsByteArrayAsync();
            await using var ms = new MemoryStream(zipBytes);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
            Assert.Contains("Docs/readme.txt", names);
            Assert.Contains("top.md", names);

            // Traversal / escape attempt fails
            var badRes = await env.Get("/api/fs/batch-zip?paths=" + Uri.EscapeDataString("cloudssd:../secret.txt"));
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        });
    }

    [Fact]
    public async Task Activity_logs_and_trash_endpoints_return_structured_records()
    {
        await BridgeHarness.With(async env =>
        {
            var token = await env.PairNew("Pixel9", "inst-act-01", "&kind=phone");
            // Trigger an access-logged action + delete action
            await File.WriteAllTextAsync(Path.Combine(env.Cloud, "temp.txt"), "delete me");
            var del = await env.Post("/api/fs/delete?path=" + Uri.EscapeDataString("cloudssd:temp.txt"), token);
            Assert.Equal(HttpStatusCode.OK, del.StatusCode);

            var actRes = await env.Get("/api/activity/logs?limit=20", token);
            Assert.Equal(HttpStatusCode.OK, actRes.StatusCode);
            var actJson = await env.Json(actRes);
            Assert.True(actJson.GetProperty("logs").GetArrayLength() >= 1);

            var trashRes = await env.Get("/api/trash/list", token);
            Assert.Equal(HttpStatusCode.OK, trashRes.StatusCode);
            var trashJson = await env.Json(trashRes);
            var items = trashJson.GetProperty("items");
            Assert.Contains(items.EnumerateArray(), x => x.GetProperty("name").GetString() == "temp.txt");
        });
    }
}
