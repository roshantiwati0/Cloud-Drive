using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using CloudSSD.Core;
using CloudSSD.Diagnostics;
using Microsoft.Extensions.Logging;

namespace CloudSSD.App;

public enum UpdateCheckState { UpToDate, UpdateAvailable, Locked, Error }

public sealed record GitHubPluginStatus(bool Connected, string? Username, bool RepoAccessible, bool RepoIsPrivate, string Message);

public sealed record GitHubDeviceCode(string DeviceCode, string UserCode, string VerificationUri, int ExpiresIn, int IntervalSeconds);

public sealed record UpdateAssetInfo(
    string Version,
    string FileName,
    string DownloadUrl,
    bool UsesGitHubAssetApi,
    string? Sha256,
    long? SizeBytes,
    string? ReleaseNotes,
    string? Sha256AssetUrl = null,
    bool Sha256AssetUsesApi = false,
    string? ApkUrl = null,
    string? ApkVersion = null);

public sealed record UpdateCheckResult(UpdateCheckState State, string CurrentVersion, UpdateAssetInfo? Update, string Message);

public sealed record UpdateApplyResult(bool Started, string? DownloadedPath, string Message);

/// <summary>
/// Plugin/MCP-style GitHub connector and self-updater for Cloud-SSD.
/// - Supports a connection gate (<see cref="UpdateSettings.RequirePluginConnection"/>): when enabled, updates remain
///   locked until GitHub is connected and verified.
/// - Supports BOTH private repositories (via DPAPI-protected GitHub token / OAuth Device Flow) and public repositories.
/// - Verifies SHA-256 checksums and magic headers before shutting down mounts safely and applying updates silently.
/// </summary>
public sealed class GitHubUpdateService
{
    private readonly AppHost _host;
    private readonly ILogger _log;
    private readonly Func<HttpClient> _httpFactory;
    private readonly string _currentVersion;

    public GitHubUpdateService(AppHost host, ILogger<GitHubUpdateService> log, Func<HttpClient>? httpFactory = null, string? currentVersionOverride = null)
    {
        _host = host;
        _log = log;
        _httpFactory = httpFactory ?? CreateDefaultHttp;
        _currentVersion = currentVersionOverride ?? ReadAssemblyVersion();
    }

    public string CurrentVersion => _currentVersion;

    private static string ReadAssemblyVersion()
    {
        var v = typeof(GitHubUpdateService).Assembly.GetName().Version;
        return v is null ? "0.9.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    private static HttpClient CreateDefaultHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Cloud-SSD-Updater/1.0");
        return client;
    }

    public string? ResolveToken()
    {
        var protectedTok = _host.Settings.Updates.GitHubTokenProtected;
        if (!string.IsNullOrWhiteSpace(protectedTok))
        {
            var plain = SecretStore.Unprotect(protectedTok);
            if (!string.IsNullOrWhiteSpace(plain)) return plain.Trim();
        }
        var env = Environment.GetEnvironmentVariable("CLOUDSSD_GITHUB_TOKEN");
        return string.IsNullOrWhiteSpace(env) ? null : env.Trim();
    }

    public bool IsPluginUnlocked()
    {
        var u = _host.Settings.Updates;
        if (!u.RequirePluginConnection) return true;
        return u.GitHubConnected && !string.IsNullOrWhiteSpace(ResolveToken());
    }

    /// <summary>
    /// Verifies a GitHub access token against /user and /repos/{owner}/{repo}, saves it DPAPI-encrypted,
    /// and unlocks updates (including for private repositories).
    /// </summary>
    public async Task<GitHubPluginStatus> ConnectWithTokenAsync(string token, CancellationToken ct = default)
    {
        token = (token ?? "").Trim();
        if (string.IsNullOrEmpty(token))
            return new GitHubPluginStatus(false, null, false, false, "Enter a GitHub token first.");

        var u = _host.Settings.Updates;
        using var http = _httpFactory();
        try
        {
            using var userReq = BuildGitHubRequest(HttpMethod.Get, "https://api.github.com/user", token);
            using var userResp = await http.SendAsync(userReq, ct);
            if (userResp.StatusCode == HttpStatusCode.Unauthorized)
                return new GitHubPluginStatus(false, null, false, false, "GitHub rejected this token (401 Unauthorized).");
            userResp.EnsureSuccessStatusCode();

            using var userDoc = JsonDocument.Parse(await userResp.Content.ReadAsStringAsync(ct));
            var login = userDoc.RootElement.TryGetProperty("login", out var l) ? l.GetString() : "github-user";

            var repoUrl = $"https://api.github.com/repos/{u.RepoOwner}/{u.RepoName}";
            using var repoReq = BuildGitHubRequest(HttpMethod.Get, repoUrl, token);
            using var repoResp = await http.SendAsync(repoReq, ct);
            if (repoResp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                return new GitHubPluginStatus(false, login, false, false,
                    $"Signed in as @{login}, but token cannot read {u.RepoOwner}/{u.RepoName}. Grant 'repo' / Contents read access.");
            repoResp.EnsureSuccessStatusCode();

            using var repoDoc = JsonDocument.Parse(await repoResp.Content.ReadAsStringAsync(ct));
            var isPrivate = repoDoc.RootElement.TryGetProperty("private", out var p) && p.ValueKind == JsonValueKind.True;

            u.GitHubTokenProtected = SecretStore.Protect(token);
            u.GitHubConnected = true;
            u.GitHubUsername = login;
            _host.SaveSettings();
            _host.NotifyStateChanged();

            var vis = isPrivate ? "private repo unlocked" : "public repo";
            return new GitHubPluginStatus(true, login, true, isPrivate, $"Connected as @{login} ({vis}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _log.LogWarning(ex, "GitHub plugin connection check failed");
            return new GitHubPluginStatus(false, null, false, false, "GitHub connection failed: " + ex.Message);
        }
    }

    public void DisconnectPlugin()
    {
        var u = _host.Settings.Updates;
        u.GitHubConnected = false;
        u.GitHubUsername = null;
        u.GitHubTokenProtected = null;
        u.LastAvailableVersion = null;
        u.LastCheckMessage = "Disconnected. Connect GitHub plugin to check updates.";
        _host.SaveSettings();
        _host.NotifyStateChanged();
    }

    /// <summary>Starts OAuth Device Flow (like GitHub CLI / MCP plugin login) when an OAuth Client ID is configured.</summary>
    public async Task<GitHubDeviceCode?> StartDeviceFlowAsync(CancellationToken ct = default)
    {
        var clientId = _host.Settings.Updates.GitHubOAuthClientId?.Trim();
        if (string.IsNullOrEmpty(clientId)) return null;

        using var http = _httpFactory();
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/device/code")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["scope"] = "repo"
            })
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        return new GitHubDeviceCode(
            root.GetProperty("device_code").GetString() ?? "",
            root.GetProperty("user_code").GetString() ?? "",
            root.GetProperty("verification_uri").GetString() ?? "https://github.com/login/device",
            root.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 900,
            root.TryGetProperty("interval", out var iv) ? Math.Max(5, iv.GetInt32()) : 5);
    }

    public async Task<GitHubPluginStatus> PollDeviceFlowAsync(GitHubDeviceCode code, CancellationToken ct = default)
    {
        var clientId = _host.Settings.Updates.GitHubOAuthClientId?.Trim();
        if (string.IsNullOrEmpty(clientId))
            return new GitHubPluginStatus(false, null, false, false, "GitHub OAuth Client ID is not configured.");

        var interval = TimeSpan.FromSeconds(Math.Max(5, code.IntervalSeconds));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, code.ExpiresIn));
        using var http = _httpFactory();

        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            await Task.Delay(interval, ct);
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/oauth/access_token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = clientId,
                    ["device_code"] = code.DeviceCode,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code"
                })
            };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) continue;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (root.TryGetProperty("access_token", out var tokEl) && tokEl.GetString() is { Length: > 0 } accessToken)
                return await ConnectWithTokenAsync(accessToken, ct);

            var err = root.TryGetProperty("error", out var errEl) ? errEl.GetString() : null;
            if (err == "slow_down") interval += TimeSpan.FromSeconds(5);
            else if (err is "expired_token" or "access_denied")
                return new GitHubPluginStatus(false, null, false, false, $"GitHub sign-in {err.Replace('_', ' ')}.");
        }
        return new GitHubPluginStatus(false, null, false, false, "GitHub sign-in timed out.");
    }

    /// <summary>
    /// Checks GitHub Releases first, then falls back to update-manifest.json in the repository.
    /// Enforces the plugin gate when <see cref="UpdateSettings.RequirePluginConnection"/> is true.
    /// </summary>
    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var u = _host.Settings.Updates;
        if (!u.Enabled)
            return SaveCheckResult(new UpdateCheckResult(UpdateCheckState.UpToDate, _currentVersion, null, "Auto-updates are disabled."));

        if (!IsPluginUnlocked())
        {
            return SaveCheckResult(new UpdateCheckResult(
                UpdateCheckState.Locked,
                _currentVersion,
                null,
                "GitHub Plugin is disconnected. Connect GitHub in Settings to unlock updates."));
        }

        var token = ResolveToken();
        using var http = _httpFactory();
        try
        {
            // 1. Primary: GitHub Releases (/releases/latest)
            var releaseAsset = await TryFetchLatestReleaseAsync(http, u, token, ct);

            // 2. Fallback: update-manifest.json inside the repo (works for both private repos with token and public repos without Releases!)
            var asset = releaseAsset.Asset ?? await TryFetchRepoManifestAsync(http, u, token, ct);
            if (asset == null && releaseAsset.NotFoundPrivateHint)
            {
                return SaveCheckResult(new UpdateCheckResult(
                    UpdateCheckState.Locked,
                    _currentVersion,
                    null,
                    $"Repository {u.RepoOwner}/{u.RepoName} returned 404/401. If it is private, connect GitHub Plugin with repo read access."));
            }
            if (asset == null)
            {
                return SaveCheckResult(new UpdateCheckResult(
                    UpdateCheckState.UpToDate,
                    _currentVersion,
                    null,
                    $"No newer release package found on {u.RepoOwner}/{u.RepoName} (current v{_currentVersion})."));
            }

            if (IsNewerVersion(asset.Version, _currentVersion))
            {
                return SaveCheckResult(new UpdateCheckResult(
                    UpdateCheckState.UpdateAvailable,
                    _currentVersion,
                    asset,
                    $"Update v{asset.Version} is available (current v{_currentVersion})."));
            }

            return SaveCheckResult(new UpdateCheckResult(
                UpdateCheckState.UpToDate,
                _currentVersion,
                asset,
                $"You are on the latest version (v{_currentVersion})."));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _log.LogWarning(ex, "Update check failed");
            return SaveCheckResult(new UpdateCheckResult(
                UpdateCheckState.Error,
                _currentVersion,
                null,
                "Could not check GitHub updates: " + ex.Message));
        }
    }

    /// <summary>Downloads the update file, verifies its SHA-256 checksum &amp; file signature header, and saves it ready to apply.</summary>
    public async Task<(bool Ok, string? FilePath, string Message)> DownloadUpdateAsync(
        UpdateAssetInfo asset,
        IProgress<int>? percentProgress = null,
        CancellationToken ct = default)
    {
        if (!IsPluginUnlocked())
            return (false, null, "GitHub Plugin must be connected before downloading updates.");

        var token = ResolveToken();
        var updatesDir = Path.Combine(_host.Paths.DataRoot, "updates");
        Directory.CreateDirectory(updatesDir);
        var safeName = Path.GetFileName(asset.FileName);
        var finalPath = Path.Combine(updatesDir, safeName);
        var partPath = finalPath + ".part";

        try
        {
            using var http = _httpFactory();
            var expectedSha = asset.Sha256?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(expectedSha) && !string.IsNullOrEmpty(asset.Sha256AssetUrl))
            {
                using var shaReq = BuildAssetDownloadRequest(asset.Sha256AssetUrl, asset.Sha256AssetUsesApi, token);
                using var shaResp = await http.SendAsync(shaReq, ct);
                if (shaResp.IsSuccessStatusCode)
                    expectedSha = ParseFirstSha256(await shaResp.Content.ReadAsStringAsync(ct));
            }

            using var req = BuildAssetDownloadRequest(asset.DownloadUrl, asset.UsesGitHubAssetApi, token);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                return (false, null, $"GitHub refused download ({(int)resp.StatusCode}). Reconnect GitHub Plugin with repo access.");
            resp.EnsureSuccessStatusCode();

            var total = resp.Content.Headers.ContentLength ?? asset.SizeBytes ?? -1L;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(partPath))
            {
                var buffer = new byte[65536];
                long read = 0;
                int n;
                int lastPct = -1;
                while ((n = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                    read += n;
                    if (total > 0)
                    {
                        var pct = (int)Math.Clamp(read * 100 / total, 0, 100);
                        if (pct != lastPct)
                        {
                            lastPct = pct;
                            percentProgress?.Report(pct);
                        }
                    }
                }
            }

            if (!HasValidBinaryMagic(partPath, safeName))
            {
                try { File.Delete(partPath); } catch { }
                return (false, null, "Downloaded file is not a valid Windows installer or ZIP archive.");
            }

            if (!string.IsNullOrEmpty(expectedSha))
            {
                var actualSha = DependencyRepairService.ComputeSha256Hex(partPath);
                if (!string.Equals(expectedSha, actualSha, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(partPath); } catch { }
                    return (false, null, $"SHA-256 checksum mismatch (expected {expectedSha[..12]}…, got {actualSha[..12]}…). Update aborted.");
                }
            }

            File.Move(partPath, finalPath, overwrite: true);
            percentProgress?.Report(100);
            _log.LogInformation("Downloaded verified update {File} ({Version})", finalPath, asset.Version);
            return (true, finalPath, $"Downloaded and verified v{asset.Version}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            try { File.Delete(partPath); } catch { }
            return (false, null, "Update download failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Safely shuts down mounted drives/services, launches a detached PowerShell updater script that waits for this
    /// process to exit, silently applies the update (preserving %LOCALAPPDATA%\Cloud-SSD), and relaunches Cloud-SSD.exe.
    /// </summary>
    public async Task<UpdateApplyResult> ApplyDownloadedUpdateAndRelaunchAsync(string packagePath, CancellationToken ct = default)
    {
        if (!File.Exists(packagePath))
            return new UpdateApplyResult(false, packagePath, "Downloaded update file was not found.");

        await _host.PrepareForUpdateAsync(ct);

        var updatesDir = Path.Combine(_host.Paths.DataRoot, "updates");
        Directory.CreateDirectory(updatesDir);
        var scriptPath = Path.Combine(updatesDir, "apply-update.ps1");
        var appDir = AppPaths.AppDirectory.TrimEnd('\\');
        var exePath = Path.Combine(appDir, "Cloud-SSD.exe");
        var pid = Environment.ProcessId;
        var isExe = packagePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

        var script = BuildApplyScript(pid, packagePath, appDir, exePath, isExe);
        await File.WriteAllTextAsync(scriptPath, script, ct);

        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"")
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        });

        return new UpdateApplyResult(true, packagePath, "Closing Cloud-SSD safely to apply update and restart...");
    }

    internal static string BuildApplyScript(int pid, string packagePath, string installDir, string exePath, bool isSetupExe)
    {
        static string Q(string s) => s.Replace("'", "''");
        if (isSetupExe)
        {
            return $@"
$ErrorActionPreference = 'Continue'
try {{ $p = Get-Process -Id {pid} -ErrorAction SilentlyContinue; if ($p) {{ $p.WaitForExit(30000) | Out-Null }} }} catch {{ }}
Start-Sleep -Milliseconds 600
Start-Process -FilePath '{Q(packagePath)}' -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/CLOSEAPPLICATIONS' -Wait
if (Test-Path '{Q(exePath)}') {{ Start-Process -FilePath '{Q(exePath)}' }}
";
        }

        return $@"
$ErrorActionPreference = 'Continue'
try {{ $p = Get-Process -Id {pid} -ErrorAction SilentlyContinue; if ($p) {{ $p.WaitForExit(30000) | Out-Null }} }} catch {{ }}
Start-Sleep -Milliseconds 600
$stage = Join-Path $env:TEMP ('cloudssd-upd-' + [guid]::NewGuid().ToString('N'))
Expand-Archive -Path '{Q(packagePath)}' -DestinationPath $stage -Force
$inst = Join-Path $stage 'Install-CloudSSD.ps1'
if (Test-Path $inst) {{
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $inst -InstallDir '{Q(installDir)}' -Quiet -SkipWinFsp
}} else {{
    robocopy $stage '{Q(installDir)}' /E /R:3 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
}}
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
if (Test-Path '{Q(exePath)}') {{ Start-Process -FilePath '{Q(exePath)}' }}
";
    }

    private async Task<(UpdateAssetInfo? Asset, bool NotFoundPrivateHint)> TryFetchLatestReleaseAsync(
        HttpClient http, UpdateSettings u, string? token, CancellationToken ct)
    {
        var url = $"https://api.github.com/repos/{u.RepoOwner}/{u.RepoName}/releases/latest";
        using var req = BuildGitHubRequest(HttpMethod.Get, url, token);
        using var resp = await http.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound && string.IsNullOrEmpty(token))
            return (null, true);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return (null, false);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
            return (null, true);
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        var version = NormalizeVersion(tag);
        if (string.IsNullOrEmpty(version)) return (null, false);
        var body = root.TryGetProperty("body", out var b) ? b.GetString() : null;

        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return (null, false);

        JsonElement? chosen = null;
        JsonElement? shaAsset = null;
        JsonElement? apkAsset = null;
        foreach (var a in assets.EnumerateArray())
        {
            var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            if (name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase) && chosen is null) chosen = a;
            else if (name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase) && chosen is null) chosen = a;
            else if (name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)) apkAsset = a;
        }
        if (chosen is not { } pkg) return (null, false);

        var pkgName = pkg.GetProperty("name").GetString()!;
        foreach (var a in assets.EnumerateArray())
        {
            var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            if (name.Equals(pkgName + ".sha256", StringComparison.OrdinalIgnoreCase))
            {
                shaAsset = a;
                break;
            }
        }

        var useApi = !string.IsNullOrEmpty(token);
        var dlUrl = useApi && pkg.TryGetProperty("url", out var apiUrl)
            ? apiUrl.GetString()!
            : pkg.GetProperty("browser_download_url").GetString()!;
        var shaUrl = shaAsset is { } sa
            ? (useApi && sa.TryGetProperty("url", out var sApi) ? sApi.GetString() : sa.GetProperty("browser_download_url").GetString())
            : null;
        var size = pkg.TryGetProperty("size", out var sz) ? sz.GetInt64() : (long?)null;
        var shaInline = ExtractSha256ForFile(body, pkgName);
        var apkUrl = apkAsset is { } aa
            ? (useApi && aa.TryGetProperty("url", out var aApi) ? aApi.GetString() : aa.GetProperty("browser_download_url").GetString())
            : null;

        return (new UpdateAssetInfo(version, pkgName, dlUrl, useApi, shaInline, size, body, shaUrl, useApi, apkUrl, version), false);
    }

    private async Task<UpdateAssetInfo?> TryFetchRepoManifestAsync(HttpClient http, UpdateSettings u, string? token, CancellationToken ct)
    {
        var path = u.ManifestPath.TrimStart('/');
        var url = $"https://api.github.com/repos/{u.RepoOwner}/{u.RepoName}/contents/{path}?ref={Uri.EscapeDataString(u.Branch)}";
        using var req = BuildGitHubRequest(HttpMethod.Get, url, token);
        req.Headers.Accept.Clear();
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github.raw+json"));

        using var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;

        var raw = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        var ver = NormalizeVersion(root.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "");
        var fileName = root.TryGetProperty("fileName", out var fn) ? fn.GetString() ?? "" : "";
        var dl = root.TryGetProperty("downloadUrl", out var d) ? d.GetString() ?? "" : "";
        var repoRel = root.TryGetProperty("repoFilePath", out var rf) ? rf.GetString() : null;
        if (string.IsNullOrEmpty(ver) || string.IsNullOrEmpty(fileName)) return null;

        var useApi = false;
        if (!string.IsNullOrEmpty(token) && !string.IsNullOrWhiteSpace(repoRel))
        {
            // Private repo fallback: download binary straight from GitHub Contents API raw stream!
            dl = $"https://api.github.com/repos/{u.RepoOwner}/{u.RepoName}/contents/{repoRel.TrimStart('/')}?ref={Uri.EscapeDataString(u.Branch)}";
            useApi = true;
        }
        else if (string.IsNullOrEmpty(dl) && !string.IsNullOrWhiteSpace(repoRel))
        {
            dl = $"https://raw.githubusercontent.com/{u.RepoOwner}/{u.RepoName}/{u.Branch}/{repoRel.TrimStart('/')}";
        }
        if (string.IsNullOrEmpty(dl)) return null;

        var sha = root.TryGetProperty("sha256", out var sh) ? sh.GetString() : null;
        var size = root.TryGetProperty("sizeBytes", out var sb) && sb.ValueKind == JsonValueKind.Number ? sb.GetInt64() : (long?)null;
        var notes = root.TryGetProperty("releaseNotes", out var rn) ? rn.GetString() : null;
        var apkUrl = root.TryGetProperty("apkUrl", out var au) ? au.GetString() : null;
        var apkVer = root.TryGetProperty("apkVersion", out var av) ? av.GetString() : null;

        return new UpdateAssetInfo(ver, fileName, dl, useApi, sha, size, notes, null, false, apkUrl, apkVer);
    }

    private static HttpRequestMessage BuildGitHubRequest(HttpMethod method, string url, string? token)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrEmpty(token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return req;
    }

    private static HttpRequestMessage BuildAssetDownloadRequest(string url, bool usesGitHubApi, string? token)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (usesGitHubApi)
        {
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        }
        if (!string.IsNullOrEmpty(token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return req;
    }

    private UpdateCheckResult SaveCheckResult(UpdateCheckResult result)
    {
        var u = _host.Settings.Updates;
        u.LastCheckedAt = DateTimeOffset.UtcNow;
        u.LastAvailableVersion = result.Update?.Version;
        u.LastCheckMessage = result.Message;
        _host.SaveSettings();
        return result;
    }

    public static string NormalizeVersion(string raw)
    {
        var s = (raw ?? "").Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
        var dash = s.IndexOf('-');
        if (dash > 0) s = s[..dash];
        return Version.TryParse(s, out _) ? s : "";
    }

    public static bool IsNewerVersion(string candidateRaw, string currentRaw)
    {
        var cNorm = NormalizeVersion(candidateRaw);
        var curNorm = NormalizeVersion(currentRaw);
        if (!Version.TryParse(cNorm, out var cVer) || !Version.TryParse(curNorm, out var curVer))
            return false;
        return NormalizeFourPart(cVer) > NormalizeFourPart(curVer);
    }

    private static Version NormalizeFourPart(Version v) =>
        new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    internal static string? ParseFirstSha256(string content)
    {
        foreach (var tok in content.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (tok.Length == 64 && tok.All(Uri.IsHexDigit)) return tok.ToLowerInvariant();
        }
        return null;
    }

    internal static string? ExtractSha256ForFile(string? body, string fileName)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        foreach (var line in body.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.Contains(fileName, StringComparison.OrdinalIgnoreCase)) continue;
            var hit = ParseFirstSha256(line);
            if (hit != null) return hit;
        }
        return null;
    }

    internal static bool HasValidBinaryMagic(string path, string fileName)
    {
        Span<byte> head = stackalloc byte[2];
        using var fs = File.OpenRead(path);
        if (fs.Read(head) < 2) return false;
        if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return head[0] == (byte)'M' && head[1] == (byte)'Z';
        if (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return head[0] == (byte)'P' && head[1] == (byte)'K';
        return true;
    }
}
