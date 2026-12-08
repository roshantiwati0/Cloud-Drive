using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CloudSSD.Core;
using CloudSSD.Diagnostics;
using Microsoft.Win32;

namespace CloudSSD.App;

/// <summary>What installing WinFsp came to. Outcome: installed, already, no-installer, not-genuine, declined, failed.</summary>
public sealed record WinFspInstallResult(bool Installed, string Outcome, int ExitCode = 0);

/// <summary>
/// WinFsp is the small Windows driver that makes a cloud drive show up as Z: or Y:. Its official installer comes with
/// Cloud-SSD (tools\winfsp), so the app can put it on the PC itself when it is missing: the person only says Yes once
/// to Windows' own question. Only the genuine installer is ever run: it must carry a valid signature of its maker.
/// Installed silently with ARPSYSTEMCOMPONENT=1 so it stays hidden inside Cloud-SSD instead of appearing as a separate app.
/// </summary>
public static class WinFspSetup
{
    /// <summary>The maker of WinFsp, as its installer's signature names it.</summary>
    public const string Publisher = "NAVIMATICS LLC";

    public static bool Installed => WinFspDetector.Detect().Installed;

    /// <summary>Builds silent msiexec arguments that hide the dependency from Windows Installed Apps.</summary>
    public static string BuildSilentMsiArgs(string msiPath) => $"/i \"{msiPath}\" /qn /norestart ARPSYSTEMCOMPONENT=1";

    /// <summary>The installer that came with the app (the newest "winfsp*.msi" in tools\winfsp, or cached in dataRoot\bin), or null.</summary>
    public static string? BundledInstaller(string? appDirectory = null, string? dataRoot = null)
    {
        var dirs = new List<string> { Path.Combine(appDirectory ?? AppPaths.AppDirectory, "tools", "winfsp") };
        if (!string.IsNullOrWhiteSpace(dataRoot)) dirs.Add(Path.Combine(dataRoot, "bin"));
        foreach (var dir in dirs)
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                var hit = Directory.EnumerateFiles(dir, "winfsp*.msi").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).LastOrDefault();
                if (hit != null) return hit;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>Is this file signed, the signature valid, and the signer WinFsp's maker?</summary>
    public static bool IsGenuine(string file) => IsSignedByPublisher(file, Publisher);

    /// <summary>Verifies Windows Authenticode signature and matches the signer's subject against <paramref name="publisher"/>.</summary>
    public static bool IsSignedByPublisher(string file, string publisher)
    {
        try
        {
            if (!SignatureIsValid(file)) return false;
#pragma warning disable SYSLIB0057 // the signer of a signed file: there is no newer call for it
            using var cert = X509Certificate.CreateFromSignedFile(file);
#pragma warning restore SYSLIB0057
            return cert.Subject.Contains(publisher, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Marks any matching Windows Uninstall entry as SystemComponent=1 so it is hidden from Installed Apps.</summary>
    public static void HideFromInstalledApps(string displayNamePrefix)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var uninstall = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", writable: false);
                if (uninstall == null) continue;
                foreach (var subName in uninstall.GetSubKeyNames())
                {
                    using var sub = uninstall.OpenSubKey(subName, writable: false);
                    var disp = sub?.GetValue("DisplayName") as string;
                    if (string.IsNullOrEmpty(disp) || !disp.StartsWith(displayNamePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    using var rw = uninstall.OpenSubKey(subName, writable: true);
                    rw?.SetValue("SystemComponent", 1, RegistryValueKind.DWord);
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                // Non-admin process cannot modify HKLM; ARPSYSTEMCOMPONENT=1 on elevated msiexec handles it during install.
            }
        }
    }

    /// <summary>
    /// Installs WinFsp silently from the installer that came with the app (or an explicit path). Windows asks for
    /// permission once (the driver installer needs administrator rights); saying No there is "declined".
    /// </summary>
    public static async Task<WinFspInstallResult> InstallAsync(string? appDirectory = null, CancellationToken ct = default, string? explicitMsiPath = null)
    {
        if (Installed)
        {
            HideFromInstalledApps("WinFsp");
            return new WinFspInstallResult(true, "already");
        }
        var msi = explicitMsiPath ?? BundledInstaller(appDirectory);
        if (msi is null || !File.Exists(msi)) return new WinFspInstallResult(false, "no-installer");
        if (!IsGenuine(msi)) return new WinFspInstallResult(false, "not-genuine");
        int code;
        try
        {
            var psi = new ProcessStartInfo("msiexec.exe", BuildSilentMsiArgs(msi))
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var p = Process.Start(psi);
            if (p == null) return new WinFspInstallResult(false, "failed");
            await p.WaitForExitAsync(ct);
            code = p.ExitCode;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)   // the person said No to Windows' question
        {
            return new WinFspInstallResult(false, "declined");
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return new WinFspInstallResult(false, "failed");
        }
        // 3010 = installed, Windows wants a restart some time; 1602 = cancelled inside the installer.
        if (Installed)
        {
            HideFromInstalledApps("WinFsp");
            return new WinFspInstallResult(true, "installed", code);
        }
        return new WinFspInstallResult(false, code == 1602 ? "declined" : "failed", code);
    }

    // ---- Windows' own check of a file's signature (WinVerifyTrust) -------------------------------------------------

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint Size;
        public IntPtr FilePath, File, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint Size;
        public IntPtr PolicyCallbackData, SipClientData;
        public uint UiChoice, RevocationChecks, UnionChoice;
        public IntPtr FileInfo;
        public uint StateAction;
        public IntPtr StateData, UrlReference;
        public uint ProvFlags, UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref WinTrustData data);

    private static bool SignatureIsValid(string file)
    {
        const uint NoUi = 2, NoRevocation = 0, ChoiceFile = 1, Verify = 1, Close = 2, CacheOnly = 0x1000;
        var path = Marshal.StringToHGlobalUni(file);
        var info = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(new WinTrustFileInfo { Size = (uint)Marshal.SizeOf<WinTrustFileInfo>(), FilePath = path }, info, false);
            var data = new WinTrustData
            {
                Size = (uint)Marshal.SizeOf<WinTrustData>(), UiChoice = NoUi, RevocationChecks = NoRevocation, UnionChoice = ChoiceFile,
                FileInfo = info, StateAction = Verify, ProvFlags = CacheOnly
            };
            var action = GenericVerifyV2;
            int result = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            data.StateAction = Close;
            WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            return result == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(info);
            Marshal.FreeHGlobal(path);
        }
    }
}
