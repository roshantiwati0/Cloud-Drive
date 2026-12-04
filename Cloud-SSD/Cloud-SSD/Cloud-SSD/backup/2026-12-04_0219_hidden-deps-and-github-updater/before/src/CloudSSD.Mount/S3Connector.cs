using System.Diagnostics;
using System.Text.RegularExpressions;
using CloudSSD.Core;
using CloudSSD.Diagnostics;
using Microsoft.Extensions.Logging;

namespace CloudSSD.Mount;

/// <summary>
/// Connects Amazon S3, Cloudflare R2, Backblaze B2, MinIO, Wasabi, and custom S3-compatible object buckets
/// via rclone's loopback rc interface. Credentials remain encrypted inside rclone's config (and never enter logs).
/// </summary>
public sealed class S3Connector
{
    public sealed record S3Preset(
        string Id,
        string Label,
        string RcloneProvider,
        string EndpointHint,
        string DefaultRegion,
        bool ForcePathStyle,
        double? SuggestedQuotaGb = null);

    public static readonly IReadOnlyList<S3Preset> Presets =
    [
        new("Cloudflare R2", "Cloudflare R2 (10 GB Free tier)", "Cloudflare", "https://<account-id>.r2.cloudflarestorage.com", "auto", true, 10),
        new("AWS S3", "Amazon AWS S3", "AWS", "Leave blank for standard AWS regions", "us-east-1", false, null),
        new("Backblaze B2", "Backblaze B2 (S3-compatible)", "Other", "https://s3.us-west-004.backblazeb2.com", "us-west-004", true, 10),
        new("MinIO", "MinIO / Self-hosted S3", "Minio", "https://minio.example.com:9000", "us-east-1", true, null),
        new("Wasabi", "Wasabi Hot Cloud Storage", "Wasabi", "https://s3.wasabisys.com", "us-east-1", false, null),
        new("Other", "Other S3-compatible service", "Other", "https://s3.example.com", "us-east-1", true, null)
    ];

    public static S3Preset FindPreset(string? id) =>
        Presets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? Presets[^1];

    public sealed record Request(
        string RemoteName,
        string PresetId,
        string Bucket,
        string AccessKeyId,
        string SecretAccessKey,
        string? Endpoint = null,
        string? Region = null,
        bool? ForcePathStyle = null,
        bool ReadOnlyScope = false,
        long? QuotaBytes = null);

    private readonly RcloneConfigService _config;
    private readonly ILogger _log;

    public S3Connector(RcloneConfigService config, ILogger<S3Connector> log)
    {
        _config = config;
        _log = log;
    }

    /// <summary>Validates inputs and returns the normalized bucket name plus rclone S3 parameters.</summary>
    public static (string Bucket, Dictionary<string, string> Parameters) BuildParameters(Request req)
    {
        if (!Regex.IsMatch(req.RemoteName, "^[A-Za-z0-9_\\-]{1,40}$"))
            throw new ArgumentException("Account name may only contain letters, digits, '-' and '_'.");

        var bucket = (req.Bucket ?? "").Trim().Trim('/');
        if (string.IsNullOrWhiteSpace(bucket) || bucket.Contains("..") || bucket.Any(char.IsWhiteSpace))
            throw new ArgumentException("Enter a valid S3 bucket name (for example 'my-cloud-bucket').");

        if (string.IsNullOrWhiteSpace(req.AccessKeyId))
            throw new ArgumentException("Access Key ID is required.");
        if (string.IsNullOrWhiteSpace(req.SecretAccessKey))
            throw new ArgumentException("Secret Access Key is required.");

        var preset = FindPreset(req.PresetId);
        var endpoint = TryNormalizeEndpoint(req.Endpoint);
        if (preset.Id != "AWS S3" && string.IsNullOrWhiteSpace(endpoint))
            throw new ArgumentException($"An S3 endpoint URL is required for {preset.Id} (e.g. {preset.EndpointHint}).");

        var region = string.IsNullOrWhiteSpace(req.Region) ? preset.DefaultRegion : req.Region.Trim();
        bool forcePath = req.ForcePathStyle ?? preset.ForcePathStyle;

        var parameters = new Dictionary<string, string>
        {
            ["provider"] = preset.RcloneProvider,
            ["env_auth"] = "false",
            ["access_key_id"] = req.AccessKeyId.Trim(),
            ["secret_access_key"] = req.SecretAccessKey.Trim(),
            ["region"] = region,
            ["force_path_style"] = forcePath ? "true" : "false",
            ["acl"] = "private"
        };
        if (!string.IsNullOrWhiteSpace(endpoint))
            parameters["endpoint"] = endpoint;

        return (bucket, parameters);
    }

    public static string? TryNormalizeEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return null;
        var trimmed = endpoint.Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Endpoint URL must start with https:// or http://.");
        }
        return trimmed;
    }

    public async Task ConnectAsync(RcloneInfo rclone, Request req, IProgress<string>? progress, CancellationToken ct)
    {
        var (bucket, parameters) = BuildParameters(req);

        var port = RcClient.FindFreeLoopbackPort();
        var user = SecretStore.RandomToken(12);
        var pass = SecretStore.RandomToken(24);
        var env = new Dictionary<string, string?>(_config.BaseEnvironment())
        {
            ["RCLONE_RC_USER"] = user,
            ["RCLONE_RC_PASS"] = pass
        };

        var runner = new RcloneRunner(rclone.Path, env);
        var psi = runner.CreateStartInfo(["rcd", "--rc-addr", $"127.0.0.1:{port}"]);
        using var proc = Process.Start(psi)!;
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        using var rc = new RcClient(port, user, pass, TimeSpan.FromMinutes(2));

        try
        {
            for (int i = 0; i < 50 && !await rc.PingAsync(ct); i++)
                await Task.Delay(100, ct);

            progress?.Report($"Saving {req.PresetId} bucket configuration…");
            await rc.CallAsync("config/create", new
            {
                name = req.RemoteName,
                type = "s3",
                parameters,
                opt = new { nonInteractive = true, obscure = true }
            }, ct);

            progress?.Report($"Verifying access to bucket '{bucket}'…");
            try
            {
                await rc.CallAsync("operations/list", new { fs = $"{req.RemoteName}:{bucket}", remote = "" }, ct, TimeSpan.FromSeconds(45));
            }
            catch (Exception ex)
            {
                _log.LogWarning("S3 verification failed for {Remote}:{Bucket}: {Error}", req.RemoteName, bucket, Redactor.Redact(ex.Message));
                try { await rc.CallAsync("config/delete", new { name = req.RemoteName }, CancellationToken.None); } catch { }
                throw new InvalidOperationException("Could not reach the S3 bucket. Check Endpoint URL, Bucket name, Region, and Access Keys. Detail: " + Redactor.Redact(ex.Message));
            }

            progress?.Report($"{req.PresetId} bucket '{bucket}' verified and connected.");
        }
        finally
        {
            try { await rc.CallAsync("core/quit", null, CancellationToken.None, TimeSpan.FromSeconds(3)); } catch { }
            if (!proc.WaitForExit(3000)) try { proc.Kill(true); } catch { }
        }
    }
}
