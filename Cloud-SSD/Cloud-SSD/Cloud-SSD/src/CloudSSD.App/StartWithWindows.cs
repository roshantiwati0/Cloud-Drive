using Microsoft.Win32;

namespace CloudSSD.App;

/// <summary>
/// "Start Cloud-SSD with Windows": registers the silent background storage engine (<c>Cloud-SSD-Storage.exe</c>)
/// under Windows' Run key so drives &amp; cloud services run in the background on boot without opening the UI window.
/// Falls back to <c>Cloud-SSD.exe --minimized</c> when the background engine binary is not present.
/// </summary>
public static class StartWithWindows
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "Cloud-SSD";
    /// <summary>Legacy argument when launching the main UI minimized.</summary>
    public const string MinimizedArgument = "--minimized";

    /// <summary>The app's own program file, or null when it runs inside another one (dotnet.exe, a test runner).</summary>
    public static string? AppPath =>
        Environment.ProcessPath is { } p && Path.GetFileName(p).StartsWith("Cloud-SSD", StringComparison.OrdinalIgnoreCase) ? p : null;

    /// <summary>Builds the Windows Run command: prefers silent Cloud-SSD-Storage.exe so the UI never pops up on boot.</summary>
    internal static string? BuildRunCommand(string? appDirectory = null, bool preferBackgroundEngine = true)
    {
        if (preferBackgroundEngine && BackgroundEngineHost.FindEngineExe(appDirectory) is { } engine)
            return $"\"{engine}\"";
        var desktop = appDirectory != null
            ? BackgroundEngineHost.FindDesktopExe(appDirectory)
            : (AppPath is { } p && BackgroundEngineHost.IsDesktopProcess() ? p : BackgroundEngineHost.FindDesktopExe());
        return desktop != null ? $"\"{desktop}\" {MinimizedArgument}" : null;
    }

    public static bool IsOn()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Name) is string s && s.Length > 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    /// <summary>Adds or removes the entry. False when it could not be written, or the target binary is not known.</summary>
    public static bool Set(bool on, bool preferBackgroundEngine = true)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (!on) { key.DeleteValue(Name, false); return true; }
            if (BuildRunCommand(null, preferBackgroundEngine) is not { } cmd) return false;
            key.SetValue(Name, cmd);
            return true;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    /// <summary>Upgrades a legacy "Cloud-SSD.exe --minimized" startup entry to silent Cloud-SSD-Storage.exe when enabled.</summary>
    public static void MigrateLegacyRunEntry(bool backgroundStorageEnabled)
    {
        if (!backgroundStorageEnabled) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            var current = key?.GetValue(Name) as string;
            if (string.IsNullOrWhiteSpace(current)) return;
            if (current.Contains(MinimizedArgument, StringComparison.OrdinalIgnoreCase)
                && BackgroundEngineHost.FindEngineExe() is { } engine)
            {
                using var rw = Registry.CurrentUser.CreateSubKey(RunKey);
                rw.SetValue(Name, $"\"{engine}\"");
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }
}
