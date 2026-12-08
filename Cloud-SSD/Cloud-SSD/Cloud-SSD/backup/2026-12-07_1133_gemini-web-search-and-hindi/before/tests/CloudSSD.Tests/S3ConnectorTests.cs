using CloudSSD.App;
using CloudSSD.Core;
using CloudSSD.Mount;
using CloudSSD.Providers;
using Xunit;

namespace CloudSSD.Tests;

public sealed class S3ConnectorTests
{
    [Fact]
    public void ProviderRegistry_lists_s3_as_supported()
    {
        var s3 = ProviderRegistry.ForBackend("s3");
        Assert.NotNull(s3);
        Assert.Equal(SupportLevel.Supported, s3.Support);
        Assert.Equal("s3", s3.RcloneBackend);
    }

    [Fact]
    public void BuildParameters_handles_cloudflare_r2_and_aws_presets_correctly()
    {
        var r2 = new S3Connector.Request(
            "s3_r2",
            "Cloudflare R2",
            "/my-media-bucket/",
            "AKIATEST123",
            "SECRETTEST456",
            "https://abc123.r2.cloudflarestorage.com/",
            null,
            null,
            false,
            10L * 1024 * 1024 * 1024);

        var (bucket, param) = S3Connector.BuildParameters(r2);
        Assert.Equal("my-media-bucket", bucket);
        Assert.Equal("Cloudflare", param["provider"]);
        Assert.Equal("https://abc123.r2.cloudflarestorage.com", param["endpoint"]);
        Assert.Equal("auto", param["region"]);
        Assert.Equal("true", param["force_path_style"]);
        Assert.Equal("false", param["env_auth"]);

        var aws = new S3Connector.Request("s3_aws", "AWS S3", "prod-backup", "AKIA", "SECRET", null, "ap-south-1", false);
        var (awsBucket, awsParam) = S3Connector.BuildParameters(aws);
        Assert.Equal("prod-backup", awsBucket);
        Assert.Equal("AWS", awsParam["provider"]);
        Assert.Equal("ap-south-1", awsParam["region"]);
        Assert.Equal("false", awsParam["force_path_style"]);
        Assert.False(awsParam.ContainsKey("endpoint"));
    }

    [Fact]
    public void BuildParameters_rejects_invalid_remote_bucket_or_endpoint()
    {
        Assert.Throws<ArgumentException>(() => S3Connector.BuildParameters(
            new S3Connector.Request("bad name!", "MinIO", "bucket", "k", "s", "https://minio.local:9000")));

        Assert.Throws<ArgumentException>(() => S3Connector.BuildParameters(
            new S3Connector.Request("s3", "MinIO", "../escape", "k", "s", "https://minio.local:9000")));

        Assert.Throws<ArgumentException>(() => S3Connector.BuildParameters(
            new S3Connector.Request("s3", "Cloudflare R2", "bucket", "k", "s", null)));

        Assert.Throws<ArgumentException>(() => S3Connector.BuildParameters(
            new S3Connector.Request("s3", "MinIO", "bucket", "k", "s", "ftp://bad-scheme")));
    }

    [Fact]
    public async Task AppHost_RemoteFsTarget_and_CombinedRemoteSpec_target_configured_s3_bucket()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_s3host_" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var host = AppHost.Create(new AppPaths(temp));
            host.Settings.S3Accounts["s3_r2"] = new S3AccountMeta
            {
                Provider = "Cloudflare R2",
                Bucket = "assets",
                Endpoint = "https://x.r2.cloudflarestorage.com",
                QuotaBytes = 10L * 1024 * 1024 * 1024
            };
            host.SaveSettings();

            Assert.Equal("s3_r2:assets", host.RemoteFsTarget("s3_r2"));
            Assert.Equal("gdrive:", host.RemoteFsTarget("gdrive"));

            var single = AppHost.CombinedRemoteSpec(["s3_r2"], new HashSet<string>(), host.RemoteFsTarget);
            Assert.Equal(("alias", "remote", "s3_r2:assets"), single);

            var multi = AppHost.CombinedRemoteSpec(["gdrive", "s3_r2"], new HashSet<string> { "s3_r2" }, host.RemoteFsTarget);
            Assert.Equal(("union", "upstreams", "gdrive: s3_r2:assets:ro"), multi);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }
}
