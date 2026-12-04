# Hidden Internal Dependencies + Self-Repair + GitHub Plugin-Gated Auto-Updater

## 1. Yeh kya hai?
- **Sab dependencies app ke andar aur hidden:** WinFsp, rclone, VC++ x64 aur Tailscale ab alag Windows apps ban kar user ko pareshan nahi karte. Installer aur app ke andar se hi silently configure hote hain (`ARPSYSTEMCOMPONENT=1` + `SystemComponent=1`) taaki Windows "Installed Apps" me alag app na dikhe aur galti se koi delete na kar sake.
- **Self-Repair (Khud theek hone wala engine):** Agar `rclone.exe`, `WinFsp` ya `VC++ x64` delete ya missing ho jaye, to Cloud-SSD startup par ya Diagnostics -> "Repair Missing Components" / `cpx deps --repair` se SHA-256 aur Authenticode signature check karke khud restore kar deta hai.
- **GitHub Plugin-Gated Auto-Updater:** Settings -> General -> **GitHub Plugin & Auto-Updates** me bilkul plugin/MCP jaisa connection gate hai:
  - Jab `Require GitHub plugin connection` ON ho, to jab tak aap GitHub connect nahi karte updates **Locked** rehte hain.
  - Connect karne par **Private GitHub Repo** (`allproject121/Cloud-Drive`) se bhi Releases aur `update-manifest.json` download ho jate hain (token Windows DPAPI se encrypted rehta hai, plaintext save nahi hota).
  - Gate OFF karne par normal public repo mode me bhi bina login ke check aur download hota hai.

## 2. Andar se kaise chalta hai?
```text
[App Start / Settings -> Check for Updates]
       │
       ▼
{RequirePluginConnection == true && !GitHubConnected?}
   ├── YES ──▶ [LOCKED: Connect GitHub first]
   └── NO  ──▶ [GET /repos/allproject121/Cloud-Drive/releases/latest]
                   │ (404 / no release -> fallback to update-manifest.json)
                   ▼
             [Newer Version Found] ──▶ [Download + SHA-256 & MZ/PK verify]
                   │
                   ▼
             [Safe Drive Unmount (PrepareForUpdateAsync)]
                   │
                   ▼
             [apply-update.ps1 -> Silent setup.exe /VERYSILENT -> Auto-Relaunch]
```

## 3. Badli aur nayi files
- `installer/CloudSSD.iss`, `installer/Install-CloudSSD.ps1`, `installer/build-release.ps1`
- `update-manifest.json`
- `src/CloudSSD.Core/Settings.cs` (`UpdateSettings`)
- `src/CloudSSD.App/WinFspSetup.cs`, `TailscaleSetup.cs`, `DependencyRepairService.cs`, `GitHubUpdateService.cs`, `AppHost.cs`
- `src/CloudSSD.Desktop/WinFspOffer.cs`, `MainWindow.xaml.cs`, `ViewModels/ConfigViewModels.cs`, `Views/SettingsView.xaml`, `Views/DiagnosticsView.xaml`
- `src/CloudSSD.Cli/UpdateCli.cs`, `Commands.cs`, `Program.cs`, `Views.cs`
- `tests/CloudSSD.Tests/GitHubUpdateAndDepsTests.cs`

## 4. Jaanch (Verification)
- `dotnet build CloudSSD.slnx` (Debug & Release): **0 warnings, 0 errors**
- `dotnet test tests\CloudSSD.Tests`: **714/714 passed** (0 failed, 0 skipped)
- `installer\build-release.ps1 -SkipTests`: `Cloud-SSD-0.9.0-win-x64.zip` (96.1 MB) & `Cloud-SSD-0.9.0-setup.exe` (70.9 MB) built aur `releases\` me sync kiye gaye; `cpx deps` aur `cpx update status` verified.

## 5. Wapas kaise jaayein (Rollback)
```powershell
powershell -ExecutionPolicy Bypass -File tools\backup\backup.ps1 restore -Folder "2026-12-04_0219_hidden-deps-and-github-updater"
```
