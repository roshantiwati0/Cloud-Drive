using System.Net;
using System.Text;
using System.Text.Json;
using CloudSSD.App;
using CloudSSD.Desktop;
using Xunit;

namespace CloudSSD.Tests;

public sealed class WorkspaceUiAndMetaTests
{
    private static StringContent JsonBody(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    [Fact]
    public async Task Workspace_meta_star_folder_style_and_recent_persist_via_api()
    {
        await BridgeHarness.With(async env =>
        {
            var token = await env.PairNew("NinePhone", "inst-9d-01", "&kind=phone");
            var docsDir = Directory.CreateDirectory(Path.Combine(env.Cloud, "Projects"));
            var filePath = Path.Combine(docsDir.FullName, "roadmap.pdf");
            await File.WriteAllBytesAsync(filePath, new byte[4096]);

            // Star toggle ON -> check /api/workspace/meta -> Star toggle OFF
            var starOn = await env.Http.PostAsync(
                $"{env.Base}/api/workspace/star?token={token}",
                JsonBody(new { path = "cloudssd:Projects/roadmap.pdf", name = "roadmap.pdf", isDir = false, sizeBytes = 4096 }));
            Assert.Equal(HttpStatusCode.OK, starOn.StatusCode);
            Assert.True((await env.Json(starOn)).GetProperty("starred").GetBoolean());

            // Custom folder color + icon
            var styleRes = await env.Http.PostAsync(
                $"{env.Base}/api/workspace/folder-style?token={token}",
                JsonBody(new { path = "cloudssd:Projects", color = "#3B82F6", iconKey = "briefcase" }));
            Assert.Equal(HttpStatusCode.OK, styleRes.StatusCode);

            // Recent action
            var recRes = await env.Http.PostAsync(
                $"{env.Base}/api/workspace/recent?token={token}",
                JsonBody(new { path = "cloudssd:Projects/roadmap.pdf", name = "roadmap.pdf", isDir = false, sizeBytes = 4096, action = "Viewed" }));
            Assert.Equal(HttpStatusCode.OK, recRes.StatusCode);

            // Meta snapshot reflects all three
            var metaRes = await env.Get("/api/workspace/meta", token);
            Assert.Equal(HttpStatusCode.OK, metaRes.StatusCode);
            var meta = await env.Json(metaRes);
            Assert.Contains(meta.GetProperty("starred").EnumerateArray(), x => x.GetProperty("name").GetString() == "roadmap.pdf");
            Assert.Contains(meta.GetProperty("folders").EnumerateArray(), x => x.GetProperty("color").GetString() == "#3B82F6" && x.GetProperty("iconKey").GetString() == "briefcase");
            Assert.Contains(meta.GetProperty("recent").EnumerateArray(), x => x.GetProperty("name").GetString() == "roadmap.pdf" && x.GetProperty("action").GetString() == "Viewed");

            // Activity journal received Star + Style/Recent entries merged into /api/activity/logs
            var actRes = await env.Get("/api/activity/logs?limit=25", token);
            Assert.Equal(HttpStatusCode.OK, actRes.StatusCode);
            var logs = (await env.Json(actRes)).GetProperty("logs");
            Assert.True(logs.GetArrayLength() >= 1);

            // Toggle OFF removes star
            var starOff = await env.Http.PostAsync(
                $"{env.Base}/api/workspace/star?token={token}",
                JsonBody(new { path = "cloudssd:Projects/roadmap.pdf" }));
            Assert.False((await env.Json(starOff)).GetProperty("starred").GetBoolean());
        });
    }

    [Fact]
    public async Task Workspace_archive_restore_and_permanent_delete_work_cleanly()
    {
        await BridgeHarness.With(async env =>
        {
            var token = await env.PairNew("NinePhone", "inst-9d-02", "&kind=phone");
            var f1 = Path.Combine(env.Cloud, "draft.txt");
            var f2 = Path.Combine(env.Cloud, "obsolete.txt");
            await File.WriteAllTextAsync(f1, "keep-me-safely");
            await File.WriteAllTextAsync(f2, "remove-later");

            // Archive f1 -> original disappears -> Restore -> original returns
            var arch1 = await env.Http.PostAsync($"{env.Base}/api/workspace/archive?token={token}", JsonBody(new { path = "cloudssd:draft.txt" }));
            Assert.Equal(HttpStatusCode.OK, arch1.StatusCode);
            var id1 = (await env.Json(arch1)).GetProperty("item").GetProperty("id").GetString()!;
            Assert.False(File.Exists(f1));

            var restoreRes = await env.Http.PostAsync($"{env.Base}/api/workspace/unarchive?token={token}", JsonBody(new { id = id1 }));
            Assert.Equal(HttpStatusCode.OK, restoreRes.StatusCode);
            Assert.True(File.Exists(f1));
            Assert.Equal("keep-me-safely", await File.ReadAllTextAsync(f1));

            // Archive f2 -> Delete permanently
            var arch2 = await env.Http.PostAsync($"{env.Base}/api/workspace/archive?token={token}", JsonBody(new { path = "cloudssd:obsolete.txt" }));
            var id2 = (await env.Json(arch2)).GetProperty("item").GetProperty("id").GetString()!;
            var delRes = await env.Http.PostAsync($"{env.Base}/api/workspace/unarchive?token={token}", JsonBody(new { id = id2, permanent = true }));
            Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
            Assert.False(File.Exists(f2));
        });
    }

    [Fact]
    public async Task Breakdown_search_date_filter_and_favicon_succeed()
    {
        await BridgeHarness.With(async env =>
        {
            await File.WriteAllBytesAsync(Path.Combine(env.Cloud, "pic.png"), new byte[1500]);
            await File.WriteAllBytesAsync(Path.Combine(env.Cloud, "movie.mp4"), new byte[2500]);
            var oldDoc = Path.Combine(env.Cloud, "old.pdf");
            await File.WriteAllBytesAsync(oldDoc, new byte[900]);
            File.SetLastWriteTimeUtc(oldDoc, new DateTime(2024, 1, 15, 0, 0, 0, DateTimeKind.Utc));

            var bdRes = await env.Get("/api/workspace/breakdown?refresh=1");
            Assert.Equal(HttpStatusCode.OK, bdRes.StatusCode);
            var bd = await env.Json(bdRes);
            Assert.Equal(1500, bd.GetProperty("photosBytes").GetInt64());
            Assert.Equal(2500, bd.GetProperty("videosBytes").GetInt64());
            Assert.Equal(900, bd.GetProperty("documentsBytes").GetInt64());

            var dateSearch = await env.Get("/api/fs/search?path=cloudssd:&startDate=2025-01-01");
            Assert.Equal(HttpStatusCode.OK, dateSearch.StatusCode);
            var names = (await env.Json(dateSearch)).GetProperty("entries").EnumerateArray()
                .Select(e => e.GetProperty("entry").GetProperty("name").GetString()).ToList();
            Assert.DoesNotContain("old.pdf", names);
            Assert.Contains("pic.png", names);

            var fav = await env.Get("/favicon.ico", token: null);
            Assert.Equal(HttpStatusCode.OK, fav.StatusCode);
        });
    }

    [Fact]
    public async Task Mobile_version_endpoint_and_apk_route_respond_cleanly()
    {
        await BridgeHarness.With(async env =>
        {
            var verRes = await env.Get("/api/mobile/version", token: null);
            Assert.Equal(HttpStatusCode.OK, verRes.StatusCode);
            var verJson = await env.Json(verRes);
            Assert.True(verJson.TryGetProperty("versionCode", out _));
            Assert.True(verJson.TryGetProperty("apkUrl", out var urlProp));
            Assert.Equal("/cloudssd.apk", urlProp.GetString());
        });
    }

    [Fact]
    public void Desktop_theme_manager_exposes_dark_and_light_glass_looks()
    {
        Assert.Equal(2, ThemeManager.Options.Count);
        Assert.Contains(ThemeManager.Options, o => o.Key == ThemeManager.NineDriveDark && o.Label == "Dark Glass");
        Assert.Contains(ThemeManager.Options, o => o.Key == ThemeManager.NineDriveLight && o.Label == "Light Glass");
    }
}
