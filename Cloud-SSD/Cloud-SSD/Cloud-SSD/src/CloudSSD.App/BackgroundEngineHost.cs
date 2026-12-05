using System.Diagnostics;
using CloudSSD.Core;

namespace CloudSSD.App;

/// <summary>
/// Coordinates seamless lock handover and lifecycle between the silent always-on background storage engine
/// (<c>Cloud-SSD-Storage.exe</c>) and the on-demand Desktop UI (<c>Cloud-SSD.exe</c>).
/// </summary>
public static class BackgroundEngineHost
{
    public const string EngineExeName = "Cloud-SSD-Storage.exe";
    public const string DesktopExeName = "Cloud-SSD.exe";
    public const string EngineMutexName = @"Local\CloudSSD.StorageEngine.Running";
    public const string DesktopMutexName = @"Local\CloudSSD.Desktop.SingleInstance";
    public const string YieldEventName = @"Local\CloudSSD.StorageEngine.Yield";
    public const string TraySyncEventName = @"Local\CloudSSD.StorageEngine.TraySync";

    public static string? FindEngineExe(string? appDir = null)
    {
        var baseDir = appDir ?? AppPaths.AppDirectory;
        var direct = Path.Combine(baseDir, EngineExeName);
        return File.Exists(direct) ? direct : null;
    }

    public static string? FindDesktopExe(string? appDir = null)
    {
        var baseDir = appDir ?? AppPaths.AppDirectory;
        var direct = Path.Combine(baseDir, DesktopExeName);
        return File.Exists(direct) ? direct : null;
    }

    public static bool IsEngineProcess()
    {
        var file = Path.GetFileName(Environment.ProcessPath);
        return string.Equals(file, EngineExeName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsDesktopProcess()
    {
        var file = Path.GetFileName(Environment.ProcessPath);
        return string.Equals(file, DesktopExeName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(file, "CloudPlayX.exe", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsEngineRunning()
    {
        try
        {
            if (Mutex.TryOpenExisting(EngineMutexName, out var m))
            {
                m.Dispose();
                return true;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException) { }
        return false;
    }

    public static bool IsDesktopRunning()
    {
        try
        {
            if (Mutex.TryOpenExisting(DesktopMutexName, out var m))
            {
                m.Dispose();
                return true;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException) { }
        return false;
    }

    /// <summary>Signals the background storage engine to detach mounts cleanly, release instance.lock, and exit.</summary>
    public static bool RequestEngineYield()
    {
        try
        {
            using var ev = new EventWaitHandle(false, EventResetMode.AutoReset, YieldEventName);
            return ev.Set();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }

    /// <summary>Asks a running background engine (if any) to reload ShowBackgroundTrayIcon from settings.json.</summary>
    public static void NotifyTraySettingChanged()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(TraySyncEventName, out var ev))
            {
                using (ev) ev.Set();
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
    }

    /// <summary>Starts Cloud-SSD-Storage.exe silently in the background with zero visible window.</summary>
    public static bool LaunchDetached(string? appDir = null, string extraArgs = "")
    {
        var exe = FindEngineExe(appDir);
        if (exe == null) return false;
        try
        {
            Process.Start(new ProcessStartInfo(exe, extraArgs)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? AppPaths.AppDirectory,
            });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Starts Cloud-SSD.exe UI when the user clicks "Open Cloud-SSD" from the tray icon.</summary>
    public static bool LaunchDesktopUi(string? appDir = null)
    {
        var exe = FindDesktopExe(appDir);
        if (exe == null) return false;
        try
        {
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? AppPaths.AppDirectory,
            });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
