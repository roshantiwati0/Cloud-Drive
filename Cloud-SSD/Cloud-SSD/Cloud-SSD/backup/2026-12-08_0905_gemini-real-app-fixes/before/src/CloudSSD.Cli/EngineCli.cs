using CloudSSD.App;
using CloudSSD.Core;

namespace CloudSSD.Cli;

/// <summary>CLI commands for the silent background storage engine and system tray icon visibility.</summary>
public static class EngineCli
{
    public static int Run(string[] args, AppPaths paths, TextWriter o, TextWriter err)
    {
        var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
        var store = new JsonSettingsStore(paths.SettingsFile);
        var settings = store.Load();

        switch (sub)
        {
            case "status":
            {
                var engineRunning = BackgroundEngineHost.IsEngineRunning();
                var uiRunning = BackgroundEngineHost.IsDesktopRunning();
                var exe = BackgroundEngineHost.FindEngineExe();
                o.WriteLine($"Background mode:  {(settings.BackgroundStorageEnabled ? "enabled" : "disabled")}");
                o.WriteLine($"Tray icon:        {(settings.ShowBackgroundTrayIcon ? "visible" : "hidden (invisible)")}");
                o.WriteLine($"Storage engine:   {(engineRunning ? "running in background" : uiRunning ? "handled by open Desktop UI" : "stopped")}");
                o.WriteLine($"Engine binary:    {exe ?? "not found next to cpx.exe"}");
                return 0;
            }

            case "start":
            {
                if (BackgroundEngineHost.IsDesktopRunning())
                {
                    o.WriteLine("Cloud-SSD Desktop UI is currently open (it automatically hands off to the background engine when closed).");
                    return 0;
                }
                if (BackgroundEngineHost.IsEngineRunning())
                {
                    o.WriteLine("Background storage engine is already running.");
                    return 0;
                }
                if (BackgroundEngineHost.LaunchDetached())
                {
                    o.WriteLine(Ansi.Green(Ansi.Tick) + " Background storage engine started silently.");
                    return 0;
                }
                err.WriteLine(Ansi.Red(Ansi.Cross) + " Cloud-SSD-Storage.exe was not found next to cpx.exe.");
                return 1;
            }

            case "stop":
            {
                if (!BackgroundEngineHost.IsEngineRunning())
                {
                    o.WriteLine("Background storage engine is not running.");
                    return 0;
                }
                if (BackgroundEngineHost.RequestEngineYield())
                {
                    o.WriteLine(Ansi.Green(Ansi.Tick) + " Signaled background storage engine to pause and exit cleanly.");
                    return 0;
                }
                err.WriteLine(Ansi.Yellow("Could not signal background storage engine."));
                return 1;
            }

            case "tray":
            {
                if (args.Length < 3 || args[2].ToLowerInvariant() is not ("show" or "hide"))
                {
                    err.WriteLine(Ansi.Yellow("Usage: cloudssd engine tray <show|hide>"));
                    return 64;
                }
                var show = args[2].Equals("show", StringComparison.OrdinalIgnoreCase);
                settings.ShowBackgroundTrayIcon = show;
                store.Save(settings);
                BackgroundEngineHost.NotifyTraySettingChanged();
                o.WriteLine(Ansi.Green(Ansi.Tick) + $" Background tray icon set to {(show ? "VISIBLE" : "HIDDEN (invisible)")}.");
                return 0;
            }

            default:
                err.WriteLine(Ansi.Yellow("Usage: cloudssd engine <status|start|stop|tray <show|hide>>"));
                return 64;
        }
    }
}
