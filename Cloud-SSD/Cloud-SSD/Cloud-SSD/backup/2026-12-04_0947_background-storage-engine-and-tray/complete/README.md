# Always-On Silent Background Storage Engine + Toggleable Tray Icon

## 1. Yeh kya hai?
- **Laptop start hote hi UI app nahi khulega:** Windows startup ab seedhe `Cloud-SSD-Storage.exe` chalata hai, jo bina kisi window ya taskbar popup ke `Z:` / `Y:` drives, Hybrid fast drive, Mobile Bridge aur Mirror ko background me chalata hai.
- **Alag se jab chaho tab main app kholo (`Cloud-SSD.exe`):** Desktop/Start Menu se `Cloud-SSD.exe` kholte hi background engine drives ko bina disconnect kiye `instance.lock` handover kar deta hai. App band karte hi background engine wapas silently storage sambhal leta hai.
- **Chhota System Tray Icon (Show / Hide option ke saath):** Background storage chalte waqt clock ke paas ek chhota icon dikhta hai (Open Cloud-SSD, Hide Tray Icon, Stop Storage & Drives). Settings -> General me `Show small system tray icon while running in background` (ya CLI `cpx engine tray hide|show`) se isko hamesha ke liye invisible ya visible kar sakte hain.

## 2. Andar se kaise chalta hai?
```text
[Windows Login] -> [Cloud-SSD-Storage.exe (silent WinExe, Win32 Shell_NotifyIconW)]
                        │  (Z:, Y:, Hybrid, Mirror, MobileBridge :8090 active)
                        ├──▶ User opens Cloud-SSD.exe
                        │       AppHost.TryAcquireInstanceLock() -> YieldEvent ->
                        │       Engine detaches drives & exits -> UI adopts live drives (0s downtime)
                        └──▶ User closes Cloud-SSD.exe (Keep drives = Yes)
                                AppHost.DisposeAsync() -> launches Cloud-SSD-Storage.exe silently
```

## 3. Badli aur nayi files
- `CloudSSD.slnx`
- `src/CloudSSD.Agent/CloudSSD.Agent.csproj`, `Program.cs`, `TrayIconHost.cs`
- `src/CloudSSD.Core/Settings.cs` (`BackgroundStorageEnabled`, `ShowBackgroundTrayIcon`)
- `src/CloudSSD.App/BackgroundEngineHost.cs`, `StartWithWindows.cs`, `AppHost.cs`
- `src/CloudSSD.Desktop/ViewModels/ConfigViewModels.cs`, `Views/SettingsView.xaml`
- `src/CloudSSD.Cli/EngineCli.cs`, `Commands.cs`, `Program.cs`
- `installer/build-release.ps1`, `CloudSSD.iss`, `Install-CloudSSD.ps1`, `Uninstall-CloudSSD.ps1`
- `tests/CloudSSD.Tests/BackgroundEngineTests.cs`

## 4. Jaanch (Verification)
- `dotnet build CloudSSD.slnx` (Debug & Release): **0 warnings, 0 errors**
- `dotnet test tests\CloudSSD.Tests`: **723/723 passed** (0 failed, 0 skipped)
- `installer\build-release.ps1`: `Cloud-SSD-0.9.0-win-x64.zip` (92.3 MB) & `Cloud-SSD-0.9.0-setup.exe` (68.9 MB) built aur `releases\` me sync; `cpx engine status` verified (`Background mode: enabled`, `Tray icon: visible`, `Cloud-SSD-Storage.exe` found).

## 5. Wapas kaise jaayein (Rollback)
```powershell
powershell -ExecutionPolicy Bypass -File tools\backup\backup.ps1 restore -Folder "2026-12-04_0947_background-storage-engine-and-tray"
```
