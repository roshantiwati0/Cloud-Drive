using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CloudSSD.App;
using CloudSSD.Core;
using CloudSSD.Mount;
using Xunit;

namespace CloudSSD.Tests;

public sealed class QuotaRoutingTests
{
    [Fact]
    public void UploadRoutingModes_normalize_maps_supported_policies_and_defaults_to_mfs()
    {
        Assert.Equal("mfs", UploadRoutingModes.Normalize(null));
        Assert.Equal("mfs", UploadRoutingModes.Normalize(""));
        Assert.Equal("mfs", UploadRoutingModes.Normalize("unknown"));
        Assert.Equal("mfs", UploadRoutingModes.Normalize("MFS"));
        Assert.Equal("lus", UploadRoutingModes.Normalize("lus"));
        Assert.Equal("ff", UploadRoutingModes.Normalize(" FF "));
        Assert.Equal("rand", UploadRoutingModes.Normalize("rand"));
    }

    [Fact]
    public void OrderRemotes_places_priority_remotes_first_without_dropping_new_accounts()
    {
        var routing = new UploadRoutingSettings
        {
            Mode = UploadRoutingModes.PriorityOrder,
            PriorityRemotes = ["gdrive3", "missing_remote", "gdrive1"]
        };

        var ordered = UploadRoutingSettings.OrderRemotes(["gdrive1", "gdrive2", "gdrive3"], routing);

        Assert.Equal(["gdrive3", "gdrive1", "gdrive2"], ordered);
    }

    [Fact]
    public void UnionCreatePolicy_reads_policy_from_rclone_dump_json()
    {
        var dump = JsonNode.Parse("""
        {
          "CloudSSD": { "type": "union", "upstreams": "a: b:", "create_policy": "ff" },
          "Accounts": { "type": "combine", "upstreams": "a=a:" }
        }
        """)!.AsObject();

        Assert.Equal("ff", RcloneConfigService.UnionCreatePolicy(dump, "CloudSSD"));
        Assert.Equal("", RcloneConfigService.UnionCreatePolicy(dump, "Accounts"));
        Assert.Equal("", RcloneConfigService.UnionCreatePolicy(dump, "DoesNotExist"));
    }

    [Fact]
    public async Task AppHost_SetUploadRoutingAsync_persists_mode_and_priority_order()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_routing_" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var host = AppHost.Create(new AppPaths(temp)))
            {
                await host.SetUploadRoutingAsync("ff", ["acc2", "acc1", "acc2"]);
            }

            await using var reloaded = AppHost.Create(new AppPaths(temp));
            Assert.Equal("ff", reloaded.Settings.UploadRouting.Mode);
            Assert.Equal(["acc2", "acc1"], reloaded.Settings.UploadRouting.PriorityRemotes);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public async Task Bridge_storage_quota_and_routing_endpoints_enforce_validation_and_update_policy()
    {
        await BridgeHarness.With(async env =>
        {
            env.Host.Settings.MobileBridge.AllowPcControl = true;
            env.Host.SaveSettings();

            var qRes = await env.Get("/api/storage/quota");
            Assert.Equal(HttpStatusCode.OK, qRes.StatusCode);
            var qJson = await env.Json(qRes);
            Assert.Equal("mfs", qJson.GetProperty("routing").GetProperty("mode").GetString());
            Assert.True(qJson.GetProperty("routing").GetProperty("options").GetArrayLength() >= 4);

            // Invalid mode is rejected
            var badContent = new StringContent("""{"mode":"invalid-policy"}""", Encoding.UTF8, "application/json");
            var badRes = await env.Http.PostAsync($"{env.Base}/api/storage/routing?token={BridgeHarness.Shared}", badContent);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);

            // Valid update switches policy and stores priority list
            var okContent = new StringContent("""{"mode":"ff","priorityRemotes":["r2","r1"]}""", Encoding.UTF8, "application/json");
            var okRes = await env.Http.PostAsync($"{env.Base}/api/storage/routing?token={BridgeHarness.Shared}", okContent);
            Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
            var okJson = await env.Json(okRes);
            Assert.True(okJson.GetProperty("success").GetBoolean());
            Assert.Equal("ff", okJson.GetProperty("mode").GetString());
            Assert.Equal("ff", env.Host.Settings.UploadRouting.Mode);
            Assert.Equal(["r2", "r1"], env.Host.Settings.UploadRouting.PriorityRemotes);

            // GET /api/storage/routing reflects saved settings
            var getRes = await env.Get("/api/storage/routing");
            Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
            var getJson = await env.Json(getRes);
            Assert.Equal("ff", getJson.GetProperty("mode").GetString());
        });
    }
}
