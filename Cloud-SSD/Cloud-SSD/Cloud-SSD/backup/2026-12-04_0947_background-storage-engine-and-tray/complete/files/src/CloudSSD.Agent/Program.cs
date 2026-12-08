using CloudSSD.App;
using CloudSSD.Core;
using Microsoft.Extensions.Logging;

namespace CloudSSD.Agent;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        using var engineMutex = new Mutex(true, BackgroundEngineHost.EngineMutexName, out var created);
        if (!created)
        {
            try
            {
                if (!engineMutex.WaitOne(TimeSpan.FromMilliseconds(300), false))
                    return 0;
            }
            catch (AbandonedMutexException) { }
        }

        // Wait briefly if the Desktop UI is still in the middle of handing off instance.lock.
        var host = AppHost.Create();
        var deadline = DateTime.UtcNow.AddSeconds(6);
        bool locked = false;
        while (DateTime.UtcNow < deadline)
        {
            if (BackgroundEngineHost.IsDesktopRunning())
            {
                Thread.Sleep(150);
                continue;
            }
            if (host.TryAcquireInstanceLock(allowEngineYield: false))
            {
                locked = true;
                break;
            }
            Thread.Sleep(100);
        }

        if (!locked)
        {
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return 0;
        }

        try
        {
            using var runner = new StorageEngineRunner(host);
            runner.Run();
            return 0;
        }
        finally
        {
            try { engineMutex.ReleaseMutex(); } catch { }
        }
    }
}

internal sealed class StorageEngineRunner : IDisposable
{
    private readonly AppHost _host;
    private readonly Win32TrayHost _tray;
    private readonly CancellationTokenSource _stopCts = new();
    private readonly EventWaitHandle _yieldEvent;
    private readonly EventWaitHandle _traySyncEvent;
    private int _exiting;

    public StorageEngineRunner(AppHost host)
    {
        _host = host;
        _yieldEvent = new EventWaitHandle(false, EventResetMode.AutoReset, BackgroundEngineHost.YieldEventName);
        _traySyncEvent = new EventWaitHandle(false, EventResetMode.AutoReset, BackgroundEngineHost.TraySyncEventName);

        _tray = new Win32TrayHost(
            initialVisible: _host.Settings.ShowBackgroundTrayIcon,
            getStatusText: BuildStatusText,
            onOpenUi: () => BackgroundEngineHost.LaunchDesktopUi(),
            onHideTray: HideTrayIconPermanently,
            onStopAll: () => _ = ShutdownAndExitAsync(keepMounts: false),
            onTraySync: SyncTrayVisibilityFromDisk,
            onYieldExit: () => _ = ShutdownAndExitAsync(keepMounts: true),
            onPowerResume: () => _ = _host.Mounts.OnSystemResumeAsync());

        _host.StateChanged += () => _tray.UpdateTooltip(BuildStatusText());
    }

    public void Run()
    {
        StartSignalWatcher();
        _ = StartEngineAsync();
        _tray.RunMessageLoop();
    }

    private async Task StartEngineAsync()
    {
        try
        {
            await _host.InitializeAsync(restoreMounts: true, _stopCts.Token);
            if (_host.Remotes.Count > 0 || _host.Settings.Mounts.Count > 0)
                await _host.SyncStandardDrivesAsync(removeUnfinishedLogins: true, ct: _stopCts.Token);
            _host.Space.Start();
            _tray.UpdateTooltip(BuildStatusText());
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _host.LoggerFactory.CreateLogger("StorageEngine").LogError(ex, "Background storage startup failed");
        }
    }

    private void StartSignalWatcher()
    {
        var t = new Thread(() =>
        {
            var handles = new WaitHandle[] { _yieldEvent, _traySyncEvent, _stopCts.Token.WaitHandle };
            while (!_stopCts.IsCancellationRequested)
            {
                var idx = WaitHandle.WaitAny(handles);
                if (idx == 0)
                {
                    _tray.PostYieldExit();
                    break;
                }
                if (idx == 1)
                {
                    _tray.PostTraySync();
                }
                else
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "CloudSSD.EngineSignals"
        };
        t.Start();
    }

    private void SyncTrayVisibilityFromDisk()
    {
        try
        {
            var fresh = _host.SettingsStore.Load();
            _host.Settings.ShowBackgroundTrayIcon = fresh.ShowBackgroundTrayIcon;
            _tray.SetVisible(fresh.ShowBackgroundTrayIcon);
        }
        catch { }
    }

    private void HideTrayIconPermanently()
    {
        try
        {
            _host.Settings.ShowBackgroundTrayIcon = false;
            _host.SaveSettings();
        }
        catch { }
        _tray.SetVisible(false);
    }

    private string BuildStatusText()
    {
        try
        {
            var letters = _host.Mounts.Sessions
                .Where(s => s.State == MountState.Mounted)
                .Select(s => s.DriveLetter + ":")
                .ToList();
            return letters.Count > 0
                ? $"Drives Active: {string.Join(", ", letters)}"
                : "Storage Engine: Ready (no drives mounted)";
        }
        catch { return "Cloud-SSD Storage (Running in background)"; }
    }

    private async Task ShutdownAndExitAsync(bool keepMounts)
    {
        if (Interlocked.Exchange(ref _exiting, 1) == 1) return;
        _stopCts.Cancel();
        _tray.SetVisible(false);
        try
        {
            await _host.ShutdownAsync(keepMounts, respawnBackgroundEngine: false);
            await _host.DisposeAsync();
        }
        catch { }
        _tray.PostQuit();
    }

    public void Dispose()
    {
        _tray.Dispose();
        _yieldEvent.Dispose();
        _traySyncEvent.Dispose();
        _stopCts.Dispose();
    }
}
