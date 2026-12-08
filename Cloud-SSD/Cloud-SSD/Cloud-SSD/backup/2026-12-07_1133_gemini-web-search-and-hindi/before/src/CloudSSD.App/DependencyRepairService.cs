using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using CloudSSD.Core;
using CloudSSD.Diagnostics;
using CloudSSD.Mount;
using Microsoft.Extensions.Logging;

namespace CloudSSD.App;

public sealed record DependencyRepairReport(bool AllOk, IReadOnlyList<string> Actions, IReadOnlyList<string> Errors);

/// <summary>
/// Self-healing manager for Cloud-SSD's internal engine components (rclone, WinFsp driver, VC++ runtime).
/// Keeps components inside Cloud-SSD (dataRoot\bin + ARPSYSTEMCOMPONENT=1) and repairs them automatically if
/// deleted or missing, so users never need to hunt down separate packages.
/// </summary>
public sealed class DependencyRepairService
{
    public const string PinnedRcloneVersion = "v1.75.2";
    public const string WinFspMsiUrl = "https://github.com/winfsp/winfsp/releases/download/v2.1/winfsp-2.1.25156.msi";
    public const string VcRedistX64Url = "https://aka.ms/vs/17/release/vc_redist.x64.exe";

    private readonly AppPaths _paths;
    private readonly ILogger _log;
    private readonly Func<HttpClient> _httpFactory;

    public DependencyRepairService(AppPaths paths, ILogger<DependencyRepairService> log, Func<HttpClient>? httpFactory = null)
    {
        _paths = paths;
        _log = log;
        _httpFactory = httpFactory ?? CreateDefaultHttp;
    }

    private static HttpClient CreateDefaultHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Cloud-SSD/1.0");
        return c;
    }

    /// <summary>
    /// Ensures rclone.exe is available (either bundled in tools\rclone or restored into %LOCALAPPDATA%\Cloud-SSD\bin).
    /// Downloads pinned rclone + official SHA256SUMS and verifies the hash before placing it.
    /// </summary>
    public async Task<(bool Ok, RcloneInfo? Info, string Message)> RepairRcloneAsync(string? overridePath = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var existing = await RcloneLocator.LocateAsync(overridePath, _paths.DataRoot, ct);
        if (existing != null)
            return (true, existing, $"rclone {existing.Version} ready at {existing.Path}");

        progress?.Report("Restoring internal cloud engine (rclone)...");
        var binDir = Path.Combine(_paths.DataRoot, "bin");
        Directory.CreateDirectory(binDir);
        var tmpDir = Path.Combine(Path.GetTempPath(), $"cloudssd-rclone-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            using var http = _httpFactory();
            var zipName = $"rclone-{PinnedRcloneVersion}-windows-amd64.zip";
            var sumsUrl = $"https://downloads.rclone.org/{PinnedRcloneVersion}/SHA256SUMS";
            var zipUrl = $"https://downloads.rclone.org/{PinnedRcloneVersion}/{zipName}";

            var sumsText = await http.GetStringAsync(sumsUrl, ct);
            var expectedHash = ParseSha256SumsLine(sumsText, zipName);
            if (string.IsNullOrEmpty(expectedHash))
                return (false, null, $"Could not find {zipName} checksum in official SHA256SUMS.");

            var zipPath = Path.Combine(tmpDir, zipName);
            await DownloadToFileAsync(http, zipUrl, zipPath, ct);

            var actualHash = ComputeSha256Hex(zipPath);
            if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                return (false, null, "Downloaded rclone archive failed SHA-256 verification.");

            var extractDir = Path.Combine(tmpDir, "x");
            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);
            var exe = Directory.EnumerateFiles(extractDir, "rclone.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (exe == null)
                return (false, null, "rclone.exe was not found inside the verified archive.");

            var destExe = Path.Combine(binDir, "rclone.exe");
            File.Copy(exe, destExe, overwrite: true);
            var info = await RcloneLocator.InspectAsync(destExe, ct);
            if (info == null)
                return (false, null, "Restored rclone.exe did not respond to version check.");

            _log.LogInformation("Restored rclone {Version} into {Path}", info.Version, destExe);
            return (true, info, $"Restored internal engine rclone {info.Version}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException)
        {
            _log.LogWarning(ex, "Automatic rclone repair failed");
            return (false, null, "Could not restore rclone: " + ex.Message);
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Ensures WinFsp is installed silently and hidden from Windows Installed Apps (ARPSYSTEMCOMPONENT=1).
    /// Uses the bundled MSI first, and downloads the official signed MSI into dataRoot\bin if the bundled copy was deleted.
    /// </summary>
    public async Task<(bool Ok, string Message)> RepairWinFspAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (WinFspSetup.Installed)
        {
            WinFspSetup.HideFromInstalledApps("WinFsp");
            return (true, "Internal virtual drive driver is active and hidden.");
        }

        var msi = WinFspSetup.BundledInstaller(null, _paths.DataRoot);
        if (msi == null)
        {
            progress?.Report("Downloading official signed virtual drive driver...");
            var binDir = Path.Combine(_paths.DataRoot, "bin");
            Directory.CreateDirectory(binDir);
            msi = Path.Combine(binDir, "winfsp-2.1.25156.msi");
            try
            {
                using var http = _httpFactory();
                await DownloadToFileAsync(http, WinFspMsiUrl, msi, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                return (false, "Could not download virtual drive driver: " + ex.Message);
            }
        }

        if (!WinFspSetup.IsGenuine(msi))
        {
            try { File.Delete(msi); } catch { }
            return (false, "Virtual drive driver signature check failed.");
        }

        progress?.Report("Installing virtual drive driver silently (approve Windows prompt once)...");
        var res = await WinFspSetup.InstallAsync(null, ct, msi);
        return res.Installed
            ? (true, "Internal virtual drive driver configured (hidden inside Cloud-SSD).")
            : (false, $"Virtual drive driver setup {res.Outcome}.");
    }

    /// <summary>Ensures VC++ 2015-2022 x64 runtime is present, installing silently if missing.</summary>
    public async Task<(bool Ok, string Message)> RepairVcRedistAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (DependencyChecker.IsVcRedistInstalled(true))
            return (true, "VC++ 2015-2022 x64 already installed.");

        progress?.Report("Downloading official Microsoft VC++ x64 runtime...");
        var tmpExe = Path.Combine(Path.GetTempPath(), $"cloudssd-vcredist-{Guid.NewGuid():N}.exe");
        try
        {
            using var http = _httpFactory();
            await DownloadToFileAsync(http, VcRedistX64Url, tmpExe, ct);
            if (!WinFspSetup.IsSignedByPublisher(tmpExe, "Microsoft Corporation"))
                return (false, "VC++ runtime signature check failed.");

            progress?.Report("Installing VC++ x64 runtime silently...");
            var psi = new ProcessStartInfo(tmpExe, "/install /quiet /norestart")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var p = Process.Start(psi);
            if (p != null) await p.WaitForExitAsync(ct);

            var ok = DependencyChecker.IsVcRedistInstalled(true);
            if (ok) WinFspSetup.HideFromInstalledApps("Microsoft Visual C++");
            return ok
                ? (true, "VC++ 2015-2022 x64 installed silently.")
                : (false, "VC++ x64 installation did not complete (UAC declined or reboot needed).");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "VC++ installation cancelled at Windows permission prompt.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or Win32Exception)
        {
            return (false, "Could not install VC++ runtime: " + ex.Message);
        }
        finally
        {
            try { File.Delete(tmpExe); } catch { }
        }
    }

    /// <summary>Repairs all missing internal components (rclone, WinFsp, VC++ x64) in one call.</summary>
    public async Task<DependencyRepairReport> RepairAllMissingAsync(AppHost host, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var actions = new List<string>();
        var errors = new List<string>();

        var (rOk, rInfo, rMsg) = await RepairRcloneAsync(host.Settings.RclonePathOverride, progress, ct);
        if (rOk)
        {
            actions.Add(rMsg);
            if (rInfo != null) host.ApplyRepairedRclone(rInfo);
        }
        else errors.Add(rMsg);

        var (wOk, wMsg) = await RepairWinFspAsync(progress, ct);
        if (wOk) actions.Add(wMsg);
        else errors.Add(wMsg);

        var (vOk, vMsg) = await RepairVcRedistAsync(progress, ct);
        if (vOk) actions.Add(vMsg);
        else errors.Add(vMsg);

        host.RefreshDependencies();
        return new DependencyRepairReport(errors.Count == 0, actions, errors);
    }

    internal static string? ParseSha256SumsLine(string sumsContent, string fileName)
    {
        foreach (var raw in sumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = raw.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[1].TrimStart('*').Equals(fileName, StringComparison.OrdinalIgnoreCase))
                return parts[0].Trim().ToLowerInvariant();
        }
        return null;
    }

    internal static string ComputeSha256Hex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static async Task DownloadToFileAsync(HttpClient http, string url, string destPath, CancellationToken ct)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(destPath);
        await src.CopyToAsync(dst, ct);
    }
}
