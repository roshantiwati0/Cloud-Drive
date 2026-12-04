using System.Windows;
using CloudSSD.App;

namespace CloudSSD.Desktop;

/// <summary>
/// "Cloud drives need WinFsp, and it is not on this PC": the app offers to install it from the installer it carries
/// (<see cref="WinFspSetup"/>), then connects the drives. Asked once when the app starts (not again after a No, until
/// the person connects a drive themselves) and whenever a drive is to be connected while WinFsp is missing.
/// </summary>
public static class WinFspOffer
{
    private static bool _asking;

    private static string T(string s) => LocalizationManager.T(s);

    /// <summary>
    /// True when WinFsp is there (now, or after installing it). <paramref name="evenAfterNo"/>: the person asked for a
    /// drive, so the earlier "not now" does not count.
    /// </summary>
    public static async Task<bool> EnsureAsync(AppHost host, bool evenAfterNo)
    {
        if (WinFspSetup.Installed)
        {
            WinFspSetup.HideFromInstalledApps("WinFsp");
            return true;
        }
        if (_asking) return false;
        var owner = Application.Current?.MainWindow;
        var hasBundled = WinFspSetup.BundledInstaller(null, host.Paths.DataRoot) != null;
        if (!evenAfterNo && host.Settings.WinFspOfferDeclined) return false;
        _asking = true;
        try
        {
            var prompt = hasBundled
                ? T("Cloud drives (Z:, Y:) need Cloud-SSD's internal virtual drive driver, which is missing on this PC.\n\nRepair it silently now? Windows asks for your permission once.")
                : T("Cloud drives (Z:, Y:) need Cloud-SSD's internal virtual drive driver, which is missing.\n\nDownload and configure it silently inside Cloud-SSD now? Windows asks for your permission once.");
            var answer = owner != null
                ? MessageBox.Show(owner, prompt, "Cloud-SSD", MessageBoxButton.YesNo, MessageBoxImage.Question)
                : MessageBoxResult.No;
            if (answer != MessageBoxResult.Yes)
            {
                host.Settings.WinFspOfferDeclined = true;
                host.SaveSettings();
                return false;
            }
            var (ok, msg) = await host.Repair.RepairWinFspAsync();
            if (ok)
            {
                host.Settings.WinFspOfferDeclined = false;
                host.SaveSettings();
                host.RefreshDependencies();
                return true;
            }
            if (owner != null)
                MessageBox.Show(owner, msg, "Cloud-SSD", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally { _asking = false; }
    }

    /// <summary>At the app's start: offer it when it is missing and, once it is there, connect the drives that connect by themselves.</summary>
    public static async Task AtStartAsync(AppHost host)
    {
        if (WinFspSetup.Installed) return;
        if (await EnsureAsync(host, evenAfterNo: false)) await host.RestoreMountsAsync();
    }
}
