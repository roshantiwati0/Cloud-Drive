using CloudSSD.App;
using CloudSSD.Cli;
using CloudSSD.Core;
using Xunit;

namespace CloudSSD.Tests;

public sealed class BackgroundEngineTests
{
    [Fact]
    public void Settings_persist_background_storage_and_tray_visibility()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_bg_set_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var store = new JsonSettingsStore(Path.Combine(temp, "settings.json"));
            var s = store.Load();
            Assert.True(s.BackgroundStorageEnabled);
            Assert.True(s.ShowBackgroundTrayIcon);

            s.ShowBackgroundTrayIcon = false;
            s.BackgroundStorageEnabled = false;
            store.Save(s);

            var reloaded = store.Load();
            Assert.False(reloaded.ShowBackgroundTrayIcon);
            Assert.False(reloaded.BackgroundStorageEnabled);
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    [Fact]
    public void StartWithWindows_prefers_silent_storage_engine_over_minimized_ui()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_run_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var desktop = Path.Combine(temp, BackgroundEngineHost.DesktopExeName);
            var engine = Path.Combine(temp, BackgroundEngineHost.EngineExeName);
            File.WriteAllText(desktop, "");

            // Without engine binary: falls back to Cloud-SSD.exe --minimized
            var fallback = StartWithWindows.BuildRunCommand(temp, preferBackgroundEngine: true);
            Assert.Equal($"\"{desktop}\" --minimized", fallback);

            // With Cloud-SSD-Storage.exe present: points directly to silent engine without --minimized
            File.WriteAllText(engine, "");
            var silent = StartWithWindows.BuildRunCommand(temp, preferBackgroundEngine: true);
            Assert.Equal($"\"{engine}\"", silent);

            // When disabled: still uses desktop minimized fallback
            var optOut = StartWithWindows.BuildRunCommand(temp, preferBackgroundEngine: false);
            Assert.Equal($"\"{desktop}\" --minimized", optOut);
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    [Fact]
    public async Task AppHost_TryAcquireInstanceLock_handover_signals_yield_and_acquires_lock()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_yield_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var lockPath = Path.Combine(temp, "instance.lock");
            using var engineMutex = new Mutex(true, BackgroundEngineHost.EngineMutexName, out _);
            using var yieldEv = new EventWaitHandle(false, EventResetMode.AutoReset, BackgroundEngineHost.YieldEventName);
            var engineLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

            // Simulate background engine releasing lock as soon as YieldEvent is signaled
            var releaser = Task.Run(() =>
            {
                if (yieldEv.WaitOne(TimeSpan.FromSeconds(5)))
                    engineLock.Dispose();
            });

            await using var uiHost = AppHost.Create(new AppPaths(temp));
            Assert.True(uiHost.TryAcquireInstanceLock(allowEngineYield: true));
            await releaser;
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    [Fact]
    public void EngineCli_toggles_tray_visibility_between_show_and_hide()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_cli_tray_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var paths = new AppPaths(temp);
            var outW = new StringWriter();
            var errW = new StringWriter();

            Assert.Equal(0, EngineCli.Run(["engine", "tray", "hide"], paths, outW, errW));
            Assert.False(new JsonSettingsStore(paths.SettingsFile).Load().ShowBackgroundTrayIcon);

            Assert.Equal(0, EngineCli.Run(["engine", "tray", "show"], paths, outW, errW));
            Assert.True(new JsonSettingsStore(paths.SettingsFile).Load().ShowBackgroundTrayIcon);
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }
}
