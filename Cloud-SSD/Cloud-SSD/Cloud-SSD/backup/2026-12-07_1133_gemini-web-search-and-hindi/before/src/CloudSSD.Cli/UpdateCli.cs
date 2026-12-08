using CloudSSD.App;
using CloudSSD.Core;

namespace CloudSSD.Cli;

/// <summary>CLI commands for GitHub plugin connection, update checking, and self-updating.</summary>
public static class UpdateCli
{
    public static async Task<int> RunAsync(string[] args, AppPaths paths, TextWriter o, TextWriter err, CancellationToken ct)
    {
        var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
        await using var host = AppHost.Create(paths);

        switch (sub)
        {
            case "status":
            {
                var u = host.Settings.Updates;
                o.WriteLine($"Version:      v{host.Updater.CurrentVersion}");
                o.WriteLine($"Repository:   {u.RepoOwner}/{u.RepoName} ({u.Branch})");
                o.WriteLine($"Plugin gate:  {(u.RequirePluginConnection ? "required (locked until connected)" : "off (public repo allowed)")}");
                o.WriteLine($"GitHub auth:  {(u.GitHubConnected ? $"connected as @{u.GitHubUsername}" : "disconnected")}");
                o.WriteLine($"Unlocked:     {(host.Updater.IsPluginUnlocked() ? "yes" : "no")}");
                if (!string.IsNullOrWhiteSpace(u.LastCheckMessage))
                    o.WriteLine($"Last check:   {u.LastCheckMessage}");
                return 0;
            }

            case "connect":
            {
                if (args.Length < 3 || string.IsNullOrWhiteSpace(args[2]))
                {
                    err.WriteLine(Ansi.Yellow("Usage: cloudssd update connect <github-token>"));
                    return 64;
                }
                var st = await host.Updater.ConnectWithTokenAsync(args[2], ct);
                if (st.Connected) o.WriteLine(Ansi.Green(Ansi.Tick) + " " + st.Message);
                else err.WriteLine(Ansi.Red(Ansi.Cross) + " " + st.Message);
                return st.Connected ? 0 : 1;
            }

            case "disconnect":
            {
                host.Updater.DisconnectPlugin();
                o.WriteLine("GitHub plugin disconnected. Updates are locked while the plugin gate is active.");
                return 0;
            }

            case "gate":
            {
                if (args.Length < 3 || args[2].ToLowerInvariant() is not ("on" or "off"))
                {
                    err.WriteLine(Ansi.Yellow("Usage: cloudssd update gate <on|off>"));
                    return 64;
                }
                host.Settings.Updates.RequirePluginConnection = args[2].Equals("on", StringComparison.OrdinalIgnoreCase);
                host.SaveSettings();
                o.WriteLine($"GitHub plugin gate set to {(host.Settings.Updates.RequirePluginConnection ? "ON" : "OFF")}.");
                return 0;
            }

            case "check":
            {
                var res = await host.Updater.CheckForUpdatesAsync(ct);
                var line = res.State switch
                {
                    UpdateCheckState.UpdateAvailable => Ansi.Green(res.Message),
                    UpdateCheckState.Locked => Ansi.Yellow(res.Message),
                    UpdateCheckState.Error => Ansi.Red(res.Message),
                    _ => res.Message
                };
                o.WriteLine(line);
                if (res.Update != null)
                    o.WriteLine(Ansi.Gray($"  Package: {res.Update.FileName}"));
                return res.State == UpdateCheckState.Error ? 1 : 0;
            }

            case "apply":
            {
                var res = await host.Updater.CheckForUpdatesAsync(ct);
                if (res.State == UpdateCheckState.Locked)
                {
                    err.WriteLine(Ansi.Yellow(res.Message));
                    return 1;
                }
                if (res.State != UpdateCheckState.UpdateAvailable || res.Update == null)
                {
                    o.WriteLine(res.Message);
                    return res.State == UpdateCheckState.Error ? 1 : 0;
                }
                var (ok, path, dlMsg) = await host.Updater.DownloadUpdateAsync(res.Update, null, ct);
                if (!ok || path == null)
                {
                    err.WriteLine(Ansi.Red(Ansi.Cross) + " " + dlMsg);
                    return 1;
                }
                o.WriteLine(Ansi.Green(Ansi.Tick) + " " + dlMsg);
                var apply = await host.Updater.ApplyDownloadedUpdateAndRelaunchAsync(path, ct);
                o.WriteLine(apply.Message);
                return apply.Started ? 0 : 1;
            }

            default:
                err.WriteLine(Ansi.Yellow("Usage: cloudssd update <status|check|connect <token>|disconnect|gate <on|off>|apply>"));
                return 64;
        }
    }
}
