# CLAUDE.md — Claude Code Work Log & Action Registry

> **Purpose:** Anthropic Claude Code agent dwara Cloud-SSD project mein kiye gaye sabhi kaam (features, bug fixes, edits, audits, scans aur maintenance) ka central work history log.  
> **App Name:** Cloud-SSD (Virtual Drive: Cloud Drive)  
> **Lead Agent:** Claude Code  
> **Central Rules:** See `RULE.md`  

---

## 🛠️ Summary of Work Done by Claude

*(New tasks completed by Claude Code will be appended here according to the RULE.md schema).*

### [TASK-CLAUDE-K] Band PC ki files phone se — bina Google key (K1–K5, K7) — COMPLETE (K6 nahi bana)
- **Date & Time:** 2026-11-17 01:15 → 02:35
- **Agent & Model:** Claude Code (Claude Fable 5.2)
- **Prompt:** "%USERPROFILE%\Downloads\Cloud-Drive isko continue karo jaya se tumne stop kiya tha"
- **Files Inspected:** `docs/CHALU_KAAM.md`, `RULE.md`, `docs/archive/WHEN_OFF_BINA_KEY_PLAN.md`, `src/CloudSSD.App/LocalMobileBridgeService.{Files,QuickAccess,Security,WhenOff,Extra}.cs`,
  `src/CloudSSD.App/Mirror/DeviceMirrorService.cs`, `mobile-android/src/main/assets/{app.js,data.js,fs.js,i18n.js}`,
  `mobile-android/src/main/java/com/cloudssd/mobile/{OfflinePins,PcBackend}.java`, `tests/CloudSSD.Tests/{MobileBridgeSecurityTests,QuickAccessTests}.cs`, `tools/live-test/*`
- **Files Created / Modified:** `mobile-android/src/main/assets/{app.js,data.js,i18n-words.js}` (+ same three in `src/CloudSSD.Desktop/wwwroot/mobile`),
  `mobile-android/src/main/java/com/cloudssd/mobile/OfflinePins.java`, `src/CloudSSD.App/LocalMobileBridgeService.{QuickAccess,Security}.cs`,
  `tests/CloudSSD.Tests/QuickAccessTests.cs`, `tests/mobile-js/data.test.js`, `docs/{CHALU_KAAM.md,CURRENT_TASK.json,CLAUDE.md}`, `.work/{k-words.json,t-k3.js}`
- **Backup Folder:** `backup/2026-11-14_1544_band-pc-ki-files-phone-se` (`before/` + `complete/` + README; 1 nayi, 20 badli files)
- **Validation Result:** APPROVED (`backup.ps1 validate`, 02:28) — build 0 warning / 0 error, C# 518/518, JS 48/48. Asli PC par build chalu
  (features `pc-main-folders` / `fs-disk-roots`, bina key 401). **Asli phone (vivo I2221, 02:04–02:25):** "Choose…" ki list sizes ke saath, Documents rakha,
  PC tak raasta kaat kar Offline files → Documents khula aur file phone ki copy se padhi, PC par badli file khud aayi, mitayi file hat gayi.
  **Nahi jaancha:** PC ko sach mein power off karna (raasta `adb reverse --remove` se kaata), ghar ke Wi-Fi se seedha judna (Windows Firewall rokta hai:
  Wi-Fi "Private", ijazat sirf "Public" ki; rule jodne ki ijazat is session ko nahi mili → user ke haath), Phase 3 ka 3.7 (Google key), K6.
- **Aakhri sudhaar jo installed build mein nahi:** `LocalMobileBridgeService.Files.cs` `DiskRoots()` cloud drive ko `IsReady` poochhne se pehle chhodta hai.
- **Raaste mein theek kiya:** `tools/live-test/pc-close.ps1` (X dabane wala hissa PS 5.1 par compile nahi hota tha; minimized window).
- **Summary of Changes:** K1 (PC disk `disk-c:` sirf-padhne wali jad) pehle se bana tha, tick lagaya. K2: phone page PC disk ke folder ko "Keep offline" kar sakta hai aur PC band hone par
  copy se kholta hai. K3: Permissions mein "Keep the PC's main folders on this phone" (size pehle dikhta hai), PC `/api/pc/home` mein `main`. K4 (aadha): andar ka na-padha-ja-sakne wala folder poore pin ko fail nahi karta.
  K7 (sirf jaanch): yeh PC Wi-Fi par hai aur Wi-Fi card "wake" ke liye armed nahi; sirf Ethernet card armed hai par cable nahi lagi → abhi phone se "Wake PC" nahi chalega.
- **Next Steps / Remaining Work:** user: firewall rule ("Cloud-SSD direct links"). Phir kahe to: naya PC release install + release APK, K6 (mirror paused hai), Phase 3 ka 3.7 (Google key ke baad), commit / push.

### [TASK-CLAUDE-CLI-TUI] CMD ka naya look: Claude Code / Codex jaisa terminal shell — COMPLETE
- **Date & Time:** 2026-11-17 01:53 → 02:30
- **Agent & Model:** Claude Code (Claude Opus 5.5; shuru Fable 5.2 se)
- **Prompt:** "%USERPROFILE%\Downloads\Cloud-Drive ye wale me isko baanane ka try kiya cmd wala but wo dik se banana nahi usko ui banao kayse banna tha wo bhi deko or usko wayse hi banao antigrvity me hoga uska prompt"
- **Files Inspected:** `docs/CHALU_KAAM.md` (14 Nov ka CMD kaam + uska prompt), `backup/2026-11-14_1618_cmd-claude-codex-cli/complete/README.md`,
  `src/CloudSSD.Cli/Program.cs` (purana), `src/CloudSSD.Core/Settings.cs`, `src/CloudSSD.Mount/RcloneConfigService.cs` (`secret emit-config-pass`),
  `installer/build-release.ps1` (`cpx deps` smoke test), `src/CloudSSD.Desktop/Themes/Dark.xaml` (rang), `%USERPROFILE%\.gemini\antigravity\brain\*` (Antigravity ki baatcheet: Cloud-SSD wali nahi mili)
- **Files Created / Modified:** naye `src/CloudSSD.Cli/{Ansi,Commands,Views,Shell}.cs`; badle `src/CloudSSD.Cli/{Program.cs,CloudSSD.Cli.csproj}`,
  `tests/CloudSSD.Tests/CloudSSD.Tests.csproj`; naya `tests/CloudSSD.Tests/CliTuiTests.cs`; README ka CLI hissa (3 copy); `docs/{CHALU_KAAM.md,CLAUDE.md}`;
  `.work/cli-tui/{shot.ps1,readme-cli.md,readme-apply.js}`
- **Backup Folder:** `backup/2026-11-17_0153_cli-tui-claude-codex-look` (before + complete + README, APPROVED)
- **Validation Result:** build 0 warning / 0 error · C# 518/518 · `backup.ps1 validate` **APPROVED** (02:27) · CLI tests 39/39 · asli `conhost` window mein 9 photo
  (`%USERPROFILE%\Downloads\Cloud-Drive\cli-tui-photos\`, git ke bahar) · `secret` output purane cpx jaisa (same hash) · pipe output ASCII.
- **Summary of Changes:** `cloudssd`/`cpx` ab: gol kone ka swagat box (app/drives/phone live), framed input `> `, `/` par command list
  (filter, ↑↓, Tab, Enter), `● Heading` + `└` jawab, spinner (Esc se rukna), history (↑↓, `cli-history.txt` mein), Ctrl+C/Ctrl+L, "did you mean".
  Purane shabd (`mounts`, `remotes`…) aur one-shot `cloudssd status` chalte hain. PowerShell pipe BOM bug theek. `--home` ab kahin bhi.
- **Installed:** naya `cpx.*` `%LOCALAPPDATA%\Programs\Cloud-SSD` mein (Release, self-contained, R2R); purana `.work/cli-tui/old-cpx/`.
  `accounts` ab AppHost nahi chalata (pehle phone bridge 8090 ERR + Z:/Y: re-attach + 180 s+ atakna) → 0.8 s, app log mein koi line nahi.
- **Next Steps / Remaining Work:** koi nahi. Push nahi hua (user ne nahi kaha).

### [TASK-CLAUDE-CLI-TUI-2] CMD shell aur behtar: Hinglish samajhna, Yes/No sawaal, drive chunna, logo — COMPLETE
- **Date & Time:** 2026-11-17 02:35 → 03:00
- **Agent & Model:** Claude Code (Claude Opus 5.5)
- **Prompt:** "isko improve karo"
- **Files Inspected:** `src/CloudSSD.Cli/*`, `src/CloudSSD.App/TempCleanup.cs` (7 din wala niyam, sawaal ke text ke liye), `docs/CHALU_KAAM.md`
- **Files Created / Modified:** naya `src/CloudSSD.Cli/Logo.cs`; badle `src/CloudSSD.Cli/{Commands,Shell,Views,Program,Ansi}.cs`, `tests/CloudSSD.Tests/CliTuiTests.cs`,
  README ka CLI hissa (3 copy), `docs/{CHALU_KAAM.md,CLAUDE.md}`, `.work/cli-tui/readme-cli.md`
- **Backup Folder:** `backup/2026-11-17_0235_cli-tui-improve-hinglish-picker-logo`
- **Validation Result:** build 0 warning / 0 error · C# 547/547 · installed `cloudssd` live (conhost) · `secret` same hash · app PID same before/after the `/stop` question
- **Summary of Changes:** Hinglish/saade vaakya → command (`CommandCatalog.Understand`, bina AI); `/stop` `/clean` se pehle Claude jaisa Yes/No box
  ("No" pehle se chuna); `/open ` ke baad drive list, letter na ho to sawaal; gradient CLOUD-SSD logo; 1 s+ jawab par samay; cache mein "30 days";
  command line se band/delete wale vaakya kabhi nahi chalte.
- **Next Steps / Remaining Work:** koi nahi. Push nahi hua.

### [TASK-CLAUDE-PERMANENT] Storage permanent rahe jab tak app laga hai
- **Date & Time:** 2026-11-17 02:45 - 03:00
- **Agent & Model:** Claude Code (Claude Fable 5.2)
- **Prompt:** "file aata hai mujhe wo permant chahiye jab tak app hai tab tak mujhe storage mile"
- **Files Inspected:** `src/CloudSSD.Desktop/App.xaml.cs` (sirf padha), `src/CloudSSD.Core/Settings.cs`, `src/CloudSSD.Mount/RcloneConfigService.cs`, `src/CloudSSD.App/AppHost.cs`, app logs (13 Nov ka 0-byte `rclone.conf.old…`), `settings.json`
- **Files Created / Modified:** `src/CloudSSD.Core/Settings.cs`, `src/CloudSSD.Mount/RcloneConfigService.cs`, `src/CloudSSD.App/AppHost.cs`, `tests/CloudSSD.Tests/ConfigGuardTests.cs` (nayi), `docs/{CHALU_KAAM,CLAUDE}.md` (sirf aakhir me joda), `.work/speed/app-close.ps1`; runtime: `%LOCALAPPDATA%\Cloud-SSD\settings.json` (`KeepMountsAfterExit = true`)
- **Backup Folder:** `backup/2026-11-17_0247_claude-drive-permanent`
- **Validation Result:** APPROVED (build 0 errors / 0 warnings, 553 tests passed). Asli PC par: khaali ki gayi accounts file 1.4 s me wapas aayi; app band (Yes) par drives judi rahi. Asli restart / power off nahi kiya.
- **Summary of Changes:** Close-sawaal ka pehle se chuna jawab ab "Yes" (drives rahein). App accounts file ki aakhri sahi copy (`rclone.conf.good`) rakhta hai aur file gayab / khaali / na-padhne-layak ho to wapas rakhta hai; khud disconnect karne par copy hat jati hai.
- **Next Steps / Remaining Work:** user ki apni Google key (shared key 2026 me band hogi); asli restart ki jaanch.
### [TASK-CLAUDE-CLI-TUI-3] CMD shell: /key, /problem, /live, /ls /find /copy, /connect /disconnect /send — CODE DONE, APP INSTALL PENDING (user)
- **Date & Time:** 2026-11-17 02:57 → 03:45
- **Agent & Model:** Claude Code (Claude Opus 5.5 → Claude Fable 5.2)
- **Prompt:** "or kya kar skte hai isme" → user ne chaaron chune: /key, /problem, drive chalu/band + /live, files /ls /find /copy /send
- **Files Created / Modified:** naye `src/CloudSSD.Cli/{Files,Live,Problems,Key,AppLink}.cs`, `src/CloudSSD.App/LocalMobileBridgeService.Cli.cs`,
  `tests/CloudSSD.Tests/CliBridgeTests.cs`; badle `src/CloudSSD.Cli/{Commands,Shell,Views,Program,Ansi}.cs`, `src/CloudSSD.App/LocalMobileBridgeService.cs` (3 jagah),
  `tests/CloudSSD.Tests/CliTuiTests.cs`, `tools/live-test/pc-close.ps1` (minimized window), README ka CLI hissa (3 copy), `docs/{CHALU_KAAM,CLAUDE}.md`
- **Backup Folder:** `backup/2026-11-17_0257_cli-key-problem-live-files` (sirf `before/`: asli jaanch adhoori, isliye `complete` nahi)
- **Validation Result:** PARTIALLY_VALIDATED — build 0/0, C# 612/612, JS 48/48, release bana. Naya `cpx` installed + asli conhost mein jaancha
  (/problem, /live, /key, /ls, /find, /copy 800 MB, Yes/No). **App install nahi hua** → `/connect`, `/disconnect`, `/send` asli app par nahi jaanche (sirf test bridge par).
- **Why not installed:** app band karna Claude ke permission system ne roka. User ka kadam: `.work\cli-tui\update-app.ps1`.
- **Next Steps:** `docs/CHALU_KAAM.md` ke aakhri section ka "Agla kadam".

### [TASK-CLAUDE-FASTSTART] Laptop chalu hote hi drives Files mein — APPLIED ON THIS PC, app part pending install
- **Date & Time:** 2026-11-17 09:15 → 09:50
- **Agent & Model:** Claude Code (Claude Fable 5.2)
- **Prompt:** "power off/on ke baad Files mein storage show nahi hota, app launch hone par hota hai … poora automatic chahiye"
- **Files Inspected:** `%LOCALAPPDATA%\Cloud-SSD\logs\{cloudssd-20261117,rclone-cloudssd}.log` (sirf samay aur ginti), Run key, `src/CloudSSD.Mount/{RcloneConfigService,MountService}.cs`, `src/CloudSSD.App/AppHost.cs`
- **Files Created / Modified:** `src/CloudSSD.Mount/RcloneConfigService.cs`, `src/CloudSSD.App/AppHost.cs`, `src/CloudSSD.Cli/{Commands,Program,Views,Problems}.cs`,
  naya `tests/CloudSSD.Tests/FastStartTests.cs`, `docs/{CHALU_KAAM,CLAUDE}.md`, `.work/cli-tui/start-time.ps1`; is PC ki `rclone.conf` (3 account mein `root_folder_id`)
- **Backup Folder:** `backup/2026-11-17_0919_drives-right-after-boot-root-folder-id` (sirf `before/`)
- **Validation Result:** PARTIALLY_VALIDATED — build 0/0, C# 622/622; asli test mount 1.9 s (pehle boot par 84 s / 41 s). Asli restart nahi jaancha; AppHost wala hissa installed nahi.
- **Summary of Changes:** boot par der ki jad: rclone har start par har Google account ka root folder ID poochta tha aur shared key ka rate limit use rokta tha.
  ID ek baar config mein save → mount Google se poochhe bina lagta hai. `/faststart`, `/problem` mein ishara, naye account ke liye app mein apne aap.
- **Next Steps:** user `update-app.ps1` chalaye; phir asli restart ka samay log se dekhna aur dono khule backup band karna.

### [TASK-CLAUDE-INSTALL-SPEED + TASK-CLAUDE-HYBRID] Install kitna dheema → apni Google key → Fast drive (Hybrid Z:) — COMPLETE (restart wali jaanch baaki)
- **Date & Time:** 2026-11-17 09:40 → 14:00
- **Agent & Model:** Claude Code (Claude Fable 5.2), session roshan-48
- **Prompts:** "abhi me minimax name ka app install kar raha hu cloud ssd me slow kitna hai wo issko install karke check karo … isko parmnent kyu fix nahi kar dete" →
  "tum sab kar sakte ho or aapa eak bar aapa install karke check karo ki kitna time lag raha hai" → "file jayse speed xhahiye" → (sawaal) "Haan, Hybrid Z: banao"; restart: "abhi laptop restart nahi kar sakta".
- **Files Inspected:** `src/CloudSSD.Mount/{MountPlanning,MountService,RcloneConfigService,RcClient}.cs`, `src/CloudSSD.App/AppHost.cs`, `src/CloudSSD.Cli/{Key,Live}.cs`,
  `src/CloudSSD.Desktop/ViewModels/CloudDrivesViewModel.cs`, `Views/CloudDrivesView.xaml`, `src/CloudSSD.Core/Settings.cs`, app + rclone logs (sirf ginti / samay)
- **Files Created / Modified:** `src/CloudSSD.Core/Settings.cs`, `src/CloudSSD.App/AppHost.cs`, naye `src/CloudSSD.App/Hybrid/{DosDevice,HybridLayout,HybridDriveService}.cs`,
  `src/CloudSSD.Desktop/ViewModels/CloudDrivesViewModel.cs`, `src/CloudSSD.Desktop/Views/CloudDrivesView.xaml`, naya `tests/CloudSSD.Tests/HybridDriveTests.cs`,
  `docs/{CHALU_KAAM,CLAUDE}.md`; scripts `.work/speed/*` (install-watch, call-times, last-ops, hold-uploads, install-sim, stage-test, hybrid-check, link-check, fast-live-test, install-over-stuck, …), `.work/key/{page,dlg,ui,dosdev}.ps1`
- **Backup Folder:** `backup/2026-11-17_1203_hybrid-z-local-first-drive` (before + complete + Hinglish README, APPROVED)
- **Validation Result:** APPROVED — build 0/0, C# 631/631. Asli app (naya build 13:50 installed): Fast drive ON → 11 link; 853 files 5.1 s; 55-file folder ka upload 65 s, cloud par 55/55.
- **Summary of Changes:**
  1. Naapa: user ka MiniMax install `Z:` par **42 min** (shared key, 1,290+ × 403, ek `Mkdir` EIO → installer dobara).
  2. User ke project "Gemini Project 2" ki purani key "Cloud-SSD Desktop" par nayi secret → JSON → app ka "Switch to my own Google key": **teeno account apni key par** (403 = 0; wahi kaam 13 min).
  3. "Files jaisi speed": rclone drive ki seema 71 s nikli → **Fast drive (Hybrid)** banaya: letter = laptop ka folder, cloud ke folder link, naya sab laptop par + peeche upload. 5.1 s.
- **Gadbad jo hui (dobara na ho):** key switch ke waqt user ne MiniMax Z: se chala diya → unmount par MiniMax + purana rclone Windows mein atak gaye (kill nahi hote), Z: ka naam mara hua, "All Accounts" G: par.
  Baad mein purana app bhi band hote waqt atak gaya; naya build "atki files ka naam badal kar" lagaya (`.work/speed/install-over-stuck.ps1`; `*.old-11171350` files install folder mein bachi hain).
- **Next Steps / Remaining Work:** **PC restart (user ki haan par)** → Z: = Fast drive, cloud drive X:; log mein "re-pointed" dekhna; asli MiniMax installer se naap; "Switch off" aur `MoveCloudDriveAsync` ki jaanch;
  Phase 2 ("sirf cloud" banana); Hinglish text; TASK-CLAUDE-CLI-TUI-3 / FASTSTART ke bache kadam (app ab installed hai). Push nahi hua.

### [TASK-CLAUDE-WARMUP] "Kholne mein der": folder khulte hi uski files taiyaar — COMPLETE
- **Date & Time:** 2026-11-17 14:05 → 14:35
- **Agent & Model:** Claude Code (Claude Fable 5.2), session roshan-48
- **Prompt:** "abhi bhi time le raha hai kam se kam 4-5 second or usse jada bhi oska kuch karo me tumhe ye kabse bol raha hu install speed restart ka problem"
- **Files Created / Modified:** `src/CloudSSD.App/ArchiveWarmer.cs`, naya `src/CloudSSD.App/ExplorerFolderWatcher.cs`, `src/CloudSSD.App/AppHost.cs`, `src/CloudSSD.App/Hybrid/HybridDriveService.cs`,
  `src/CloudSSD.Core/Settings.cs`, `tests/CloudSSD.Tests/ArchiveWarmerTests.cs`, `docs/{CHALU_KAAM,CLAUDE}.md`, `.work/speed/{open-times,first-open,who-reads,warm-live-test,install-over-stuck}.ps1`
- **Backup Folder:** `backup/2026-11-17_1419_open-speed-folder-warmup` (before + complete + Hinglish README, APPROVED)
- **Validation Result:** APPROVED — build 0/0, C# 634/634. Asli app (build 14:29 installed): Explorer mein folder khola → "Folder ready to open: 19 file(s), 6.8 MiB … 14.5 s" → files 26 ms mein khuli; doosra folder 13/13 files 19-220 ms.
- **Summary of Changes:** naapa ki der file ke pehle "open" mein hai (Defender ka scan + Google ka 1.5 s pehla byte; 1.7-15 s), folder / drive nahi. Ab khule folder ki files peeche se cache mein aati hain
  (File Explorer se pata chalta hai, log se nahi). Saath mein: Fast drive app dobara chalu hone par naya letter le leta tha (W: ke baad V:) → ab purana hi leta hai.
- **Next Steps / Remaining Work:** restart ke baad dobara jaanch; program ke "Open file" box wale folder (log wala raasta, restart ke baad chalega); Defender exclusion sirf user ki haan par (security ka faisla).

### [TASK-CLAUDE-SPEEDLOCK] Speed check + Speed Lock — COMPLETE
- **Date & Time:** 2026-11-17 14:35 → 14:50
- **Agent & Model:** Claude Code (Claude Fable 5.2), session roshan-48
- **Prompt:** "abhi kayse pata ke open ho raha hai isko lock ya kuch kar sakte hai baad me aapa leat open honasusru kar dega ye"
- **Files Created / Modified:** naya `src/CloudSSD.App/SpeedGuard.cs`, `src/CloudSSD.App/{AppHost,ArchiveWarmer}.cs`, `src/CloudSSD.App/Hybrid/HybridLayout.cs`,
  `src/CloudSSD.Desktop/ViewModels/CloudDrivesViewModel.cs`, `src/CloudSSD.Desktop/Views/CloudDrivesView.xaml`, naya `tests/CloudSSD.Tests/SpeedGuardTests.cs`, `RULE.md` (dono copy: hissa 10 "Speed Lock"), `docs/{CHALU_KAAM,CLAUDE}.md`
- **Backup Folder:** `backup/2026-11-17_1435_speed-check-and-lock` (before + complete + Hinglish README, APPROVED)
- **Validation Result:** APPROVED — build 0/0, C# 640/640 (ek purana test `RemotePcsPageTests.Keep_offline…` ek baar fail hua, akele 3/3 aur poore suite mein 2 baar pass: kabhi-kabhi wala).
  Asli app (build 14:41 installed): "Check the speed now" → 8 line: key ok, cloud drive ok, Fast drive 200 files 0.1 s, opening a ready file 0.05 s, preparing folders ok, 3 "!" (Z: mara hua, log atka: restart tak).
- **Summary of Changes:** app khud naapta hai (start + har 3 ghante + button) ki jo cheezein drive ko tez rakhti hain woh lagi hain aur asli samay theek hai; bigde to note + ghanti. Agents ke liye `RULE.md` hissa 10.
- **Next Steps / Remaining Work:** restart ke baad check dobara (teeno "!" jaane chahiye); note wala raasta kabhi asli mein dekhna; CLI mein `/speed` (nahi bana).

### [TASK-CLAUDE-APPS] "Apps" page: laptop ke apps apne aap list, ek click se chalu, laptop ⇄ cloud bhejna — Charan 1 + 2 COMPLETE (Charan 3 nahi bana)
- **Date & Time:** 2026-11-25 18:46 → 19:50
- **Agent & Model:** Claude Code (Claude Fable 5.2)
- **Prompt:** "koi bhi app me direct aapana cloud ssd se louach kar saku … abhi game ke liye file location dalna padta hai … jo bhi app hai wo laptop se lekar aapan app se use kar saku"; phir jawab: "game ka file or data cloudssd me rahe … jab chahiye app ko laptop se cloud or cloud se laptop me dal du … storage or ram kam use ho". Plan pehle dikhaya, user ne manzoor kiya.
- **Files Inspected:** `RULE.md`, `docs/{CHALU_KAAM,CLAUDE}.md`, `src/CloudSSD.App/{AppHost,InstalledPrograms,ShellShortcut,SmartStorageOffloaderService,GameMode}.cs`, `src/CloudSSD.Games/{GameModels,GameLauncher,GameLibrary}.cs`,
  `src/CloudSSD.Desktop/{MainWindow.xaml,MobileThumbnailer.cs,LocalizationManager.Devices.cs}`, `ViewModels/{MainViewModel,GameLibraryViewModel,Common}.cs`, `Views/{GameLibraryView.xaml,GameSettingsWindow.xaml.cs,MemoryView.xaml}`, `tools/live-test/pc-shot.ps1`
- **Files Created / Modified:** naye `src/CloudSSD.App/{AppCatalog,AppMover}.cs`, `src/CloudSSD.Desktop/{AppIcons.cs,LocalizationManager.Apps.cs}`, `src/CloudSSD.Desktop/ViewModels/AppsViewModel.cs`,
  `src/CloudSSD.Desktop/Views/AppsView.xaml(.cs)`, `tests/CloudSSD.Tests/{AppCatalogTests,AppMoverTests}.cs`; badle `src/CloudSSD.App/AppHost.cs` (`AppMover`, `LaunchAppAsync`, `GameFor`),
  `src/CloudSSD.Desktop/ViewModels/{MainViewModel,GameLibraryViewModel}.cs`, `src/CloudSSD.Desktop/MainWindow.xaml`, `src/CloudSSD.Desktop/Views/GameSettingsWindow.xaml.cs`,
  `src/CloudSSD.Desktop/LocalizationManager.Devices.cs` (2 Merge line), `docs/{CHALU_KAAM,CLAUDE}.md`. `App.xaml.cs` nahi chhua. Mount ke flag / cache / Fast drive nahi chhue (Speed Lock).
- **Backup Folder:** `backup/2026-11-25_1846_apps-page-list-launch-move` (before + complete + README)
- **Validation Result:** APPROVED (`backup.ps1 validate`, 19:45) — build 0 warning / 0 error, C# 692/692 (31 naye).
  **Asli PC (build 19:36 installed):** Apps page par 11 program apne aap (icon, size, "On this PC / On the cloud drive"), search, "Open" se Inno Setup khula (log: "Started … from the Apps page").
  **Asli move (300 KB test app, asli Google Drive):** Move to cloud → rclone `sync/copy` → `operations/size` se ginti mili → Windows ka UAC "Yes" (user ne dabaya) → folder ki jagah symlink `%USERPROFILE%\CloudSSD-TestApp → Z:\Apps\CloudSSD-TestApp`,
  purane Start menu shortcut se khula → Bring back (cloud copy na rakhna) → asli folder wapas, teeno files, record khali. Test app aur uske cloud folder baad mein hata diye.
  **Nahi jaancha:** "Play as game" asli app par (game mode user ke chalte apps RAM se hatata / band karta hai; sirf unit test `Play_as_game_makes_one_library_entry…`), bada (GB) move, `Program Files` wala app (app admin nahi tha: "Windows protects this folder" aata hai), move ke beech bijli jana (sirf unit test), Hinglish / Hindi mein page (app English par tha).
- **Summary of Changes:**
  1. **Apps page** (sidebar, Games ke neeche): Start menu + Desktop ke shortcut (`WScript.Shell`), "Installed apps" se size / folder, cloud drive ka `Apps\*`. Uninstaller / readme / Windows ke tools chhante jaate hain. "Open" = Start menu jaisa; "Play as game" = `PlayAsync` (game mode, RAM, upload dheema) ek FullLocal library entry ke saath.
  2. **Move to cloud / Bring back to this PC** (`AppMover`): pehle copy (rclone se seedha cloud, cache ke raaste nahi) → ginti + size milaan → folder `…​.cloudssd-old` → symlink → exe link se padha → tabhi purana delete. Har charan `apps-moved.json` mein; adhoora move agle start par wapas hota hai.
     Wapas: `….cloudssd-new` mein copy → milaan → link hata kar asli folder; poochhta hai cloud ki copy rakhein ya nahi.
  3. Library mein laptop wali entry (`MountId = ""`, FullLocal) ab "missing drive" nahi dikhati; Prepare / Re-analyze saaf mana karte hain; Game settings mein exe ki list `LocalRoot` se.
- **Raaste mein mila:**
  - Is PC par Developer Mode band hai aur junction cloud drive tak nahi banta ("Local volumes are required"), isliye link ke liye app ek baar UAC wala `mklink /D` chalata hai.
  - `operations/purge` ke baad Z: par folder dikhta raha (drive 72 ghante folder list yaad rakhta hai) → ab `vfs/forget` + `vfs/refresh` upar wale folder par.
  - Isi session mein pehle (code nahi badla): bade upload isliye fail the ki teeno account phir shared Google key par hain (403), 10 GB ki 867 files upload line mein atki thin (ab `%USERPROFILE%\Cloud-SSD-atki-files` mein rakhi hain), aur hotspot ka upload ~0.4 Mbps tha. Key ki file cloud se nikaal kar Downloads mein rakhi hai.
- **Next Steps / Remaining Work:** user: Cloud Drives → "Switch to my own Google key" (abhi tak nahi hua). Charan 3 (Steam / Epic ke games list mein) nahi bana: is PC par dono nahi hain, jaanch nahi ho sakti thi.
  Baad mein: `Program Files` ke app ke liye rename bhi UAC se, mover ke sandesh Hinglish / Hindi mein (abhi English), phone aur CLI se apps list. Commit / push nahi hua (user ne nahi kaha).

### [TASK-CLAUDE-APPS-2] Cloud wala program "Open" karne par app ki window atakti thi — FIX BANA, INSTALL BAAKI (PC restart ke baad)
- **Date & Time:** 2026-11-25 20:00 → 20:30
- **Agent & Model:** Claude Code (Claude Fable 5.2)
- **Prompt:** "eak bar antigraviyt ya minimax ka test karo deko work karta hai ki nahi wo"
- **Files Created / Modified:** `src/CloudSSD.Desktop/ViewModels/AppsViewModel.cs` (Open / Play as game ab `Task.Run` mein + "cloud se laya ja raha hai" sandesh), `src/CloudSSD.Desktop/LocalizationManager.Apps.cs` (1 naya shabd, dono bhasha), `docs/{CLAUDE,CHALU_KAAM}.md`
- **Backup Folder:** `backup/2026-11-25_2012_apps-open-from-cloud-froze-window` (sirf `before/`: asli jaanch baaki, isliye `complete` nahi)
- **Validation Result:** PARTIALLY_VALIDATED — build 0 warning / 0 error, C# 692/692, release bana (`dist\Cloud-SSD-0.9.0-win-x64`, setup SHA256 `a8033b77…a55e0af`). **Install nahi hua.**
- **Asli jaanch (19:36 wale build par):**
  - Antigravity (laptop par, chal raha tha): Apps → Open → "Antigravity is starting." + log "Started Antigravity from the Apps page" (ek hi instance wala app, naya process nahi bana). Move to cloud → "Antigravity is running from it. Close it first.", folder chhua nahi gaya. **Theek.**
  - MiniMax Code (`Z:\MiniMax Code\MiniMax Code.exe`, 224.5 MB, cloud par): Apps → Open → **Cloud-SSD ki window atak gayi**. Wajah: Windows program chalane se pehle poori exe padhta hai; internet 0.4 Mbps tha (6 min mein ~34 MB, kul 52.5 MB aaya), aur `AppCatalog.Start` UI thread par chal raha tha. MiniMax khula nahi.
- **Ab ki haalat (zaroori):** ataka hua `Cloud-SSD.exe` (PID 20292) `Stop-Process` / `taskkill /F` se nahi jata ("could not be terminated"): 1 thread Windows ke andar Z: ki read par atka hai (17 Nov wali wahi dikkat). Wo single-instance mutex aur install folder pakde hai, isliye naya app "already running" bol kar band ho jata hai aur installer mana karta hai. Z: / Y: drives File Explorer mein chal rahi hain (rclone alag process hai).
- **Next Steps:** user ki haan par **PC restart** → `dist\Cloud-SSD-0.9.0-win-x64\Install-CloudSSD.ps1 -Quiet -DesktopShortcut` → Apps → MiniMax → Open: window chalti rahe, upar "is being fetched from the cloud drive…" dikhe → phir `backup.ps1 validate` + `complete`. Tez internet par MiniMax ka asli khulna bhi dekhna.

### [TASK-CLAUDE-OFFLINE-XFER] Phone ↔ PC transfer bina internet, badi file wahin se aage — CODE DONE, asli phone jaanch baaki
- **Date & Time:** 2026-11-25 19:19 → 2026-11-26 08:05
- **Agent & Model:** Claude Code (Claude Fable 5.2)
- **Prompt:** "cloud par file upload ke liye internet lage par laptop se phone or phone se laptop ke bich jab transfer ke liye internet na lage wo offline ho" (pehle: "badi file send karta hu to fail kar raha hai")
- **Files Inspected:** `src/CloudSSD.App/LocalMobileBridgeService.{Upload,Files,Share,Peer,Backup}.cs`, `LocalMobileBridgeService.cs`, `mobile-android/.../{TransferHub,Uploader,PcLink,LinkScanner,TransferService,MainActivity,Backends}.java`, `tests/CloudSSD.Tests/MobileBridgeResumeTests.cs`, app + rclone logs
- **Files Created / Modified:** `src/CloudSSD.App/LocalMobileBridgeService.Upload.cs`, `.Files.cs`, `.Share.cs`, `LocalMobileBridgeService.cs` (purana /api/upload: sirf read call), `mobile-android/src/main/java/com/cloudssd/mobile/{TransferHub,PcLink,LinkScanner,Uploader,TransferService}.java`, `mobile-android/src/main/AndroidManifest.xml`, `tests/CloudSSD.Tests/MobileBridgeResumeTests.cs`, `docs/{CHALU_KAAM,CLAUDE}.md`
- **Backup Folder:** `backup/2026-11-25_1919_phone-pc-transfer-bina-internet` (sirf `before/`; `complete` asli jaanch ke baad)
- **Validation Result:** PARTIALLY_VALIDATED — build 0 warning / 0 error, C# 691/691 (2 naye test), APK compile + sign hua (wahi signer, versionCode 7). PC build installed aur chal raha hai (26 Nov 07:57). **Nahi jaancha:** naya APK phone par, asli badi file (2 GB) dono taraf, hotspot IP badalne par khud dhoondhna, screen band. JS tests is baar nahi chale (JS badla nahi).
- **Summary of Changes:** PC: usi upload id ki nayi request purani chup request se kaam le leti hai, 409 mein asli `offset`, 60 s tak data na aaye to request chhoot jati hai (`UploadIdleTimeout`), upload / send ki log lines (bina file naam). Phone: PC ke liye bheji file ab Google Drive par nahi jaati (`forCloudFolder`), PC ka naya address link par khud dhoondhta hai (`PcLink.findOnLinks` + `LinkScanner.listening`, 60 s mein ek baar, PC ko apni pehchaan saabit karni hoti hai), 409 bina offset = PC se poochho, tooti connection par wahin se aage (3 baar), transfer ke waqt WakeLock + WifiLock.
- **Plan se alag:** `MainActivity.runDiscovery` nahi badla (naya scan alag likha); `held` transfer ke waqt service zinda rakhna nahi kiya (Android ki 6 ghante ki seema khatam ho jati).
- **Raaste mein mila:** (1) `cpx stop` ke baad app Windows mein atak gaya (kill nahi hota; ghanton baad khud hata). (2) Mirror ka `rclone copy C:\ …` app band hone par lawaris reh jata hai, har restart par ek aur (3 ek saath mile) — bug, theek nahi kiya. (3) Is PC par teeno Google account shared key par hain; key file `Downloads` mein rakh di, sign-in user ka. (4) 10 GB atki upload line `%USERPROFILE%\Cloud-SSD-atki-files` mein rakhi.
- **Next Steps / Remaining Work:** phone par APK install (offer bheja: `Downloads\Cloud-SSD-Mobile-naya.apk`), plan ki asli jaanch, phir `backup.ps1 complete`. Android tools: `%USERPROFILE%\Android-tools` (`build-apk.ps1 -Sdk ...\Sdk -Jdk ...\jdk-17.0.21.1+2`). Push nahi hua.

### [TASK-CLAUDE-GEMINI-AUDIT] Antigravity ke Gemini Chat ki jaanch: kya asli, kya adhoora — theek kiya + behtar kiya — CODE + ASLI GOOGLE JAANCH POORI, INSTALL BAAKI (user ki haan par)
- **Date & Time:** 2026-12-06 17:40 → 2026-12-07 10:45
- **Agent & Model:** Claude Code (Claude Fable 5.2)
- **Prompt:** "abhi mene antigravity se kam karaya tha jo bhi use ne banaya hai uskodeko kya kya working hai kya kya demoy usko fix karo or improve karo" (saath me GitHub token aur Gemini key chat me di; dono kisi file me nahi likhe gaye)
- **Files Inspected:** `RULE.md`, `docs/{antigravity,CLAUDE,CHALU_KAAM}.md`, `docs/CURRENT_TASK.json`, `src/CloudSSD.App/Gemini/*`, `src/CloudSSD.App/{AppHost,LocalMobileBridgeService.Gemini}.cs`, `src/CloudSSD.Core/Settings.cs`, `src/CloudSSD.Desktop/{ViewModels/GeminiChatViewModel,ViewModels/ConfigViewModels,Views/GeminiChatView.xaml(.cs),Views/GeminiInsightsWindow,Services/VoiceAndCameraService,Themes/Theme.xaml}`, `tests/CloudSSD.Tests/GeminiChatWorkspaceTests.cs`, `tools/backup/backup.ps1`
- **Files Created / Modified:**
  - naye: `src/CloudSSD.Desktop/Controls/MarkdownText.cs`, `tests/CloudSSD.Tests/GeminiChatAuditTests.cs` (34 naye test)
  - badle: `src/CloudSSD.App/Gemini/{GeminiChatService,GeminiService,GeminiChatStore,CloudControlTools}.cs`, `src/CloudSSD.App/{AppHost,LocalMobileBridgeService.Gemini}.cs`, `src/CloudSSD.Core/Settings.cs`, `src/CloudSSD.Desktop/ViewModels/{GeminiChatViewModel,ConfigViewModels}.cs`, `src/CloudSSD.Desktop/Views/{GeminiChatView.xaml,GeminiChatView.xaml.cs,GeminiInsightsWindow.cs}`, `src/CloudSSD.Desktop/Services/VoiceAndCameraService.cs`, `src/CloudSSD.Desktop/Themes/Theme.xaml` (1 line), `tests/CloudSSD.Tests/GeminiChatWorkspaceTests.cs`, `docs/{CLAUDE,CHALU_KAAM}.md`
  - nahi chhua: `App.xaml.cs`, `GeminiSchedulerService.cs`, mount / cache / speed ka koi hissa
- **Backup Folder:** `backup/2026-12-06_1740_gemini-chat-audit-fix`
- **Validation Result:** APPROVED — build 0 warning / 0 error, C# unit 762/762 (pehle 728). Integration 28/29: `GameFlowTests.Demo_game_launches_…` fail, sandesh "run the demo game install step first" (demo game is PC par laga nahi; is kaam se sambandh nahi). **Release nahi bana, install nahi hua** (chalta hua app purana build hai).
- **Jaanch me kya asli nikla:** baat-cheet (history ke saath), Google se asli model list, Cloud Control ke 6 tool, notes, Gems, scheduled tasks, library, canvas, SQLite me bachat.
- **Kya adhoora / galat tha (ab theek):**
  1. Backup model ki list code me likhi thi (`gemini-3.8-flash`, `gemini-flash-latest`, `gemini-3.5-flash`) aur user ki key par teeno request lekar chup ho jaate hain → har failover atakta tha. Ab koi naam code me nahi: chuna hua → pichhli baar jisne jawab diya → baaki (`BackupRank`), jo abhi fail hua wo kuch der ke liye peeche (`CoolOff`).
  2. Chat ki list me image / tts / transcribe / robotics / computer-use model bhi aate the. Ab sirf chat wale (`ClassifyModelCategory`).
  3. Jawab ek saath aata tha, apna sawaal jawab aane tak dikhta nahi tha, rokne ka button nahi tha, fail hone par likha hua ud jaata tha aur fail sawaal history me reh jaata tha. Ab: jawab likhte-likhte dikhta hai (stream), sawaal turant dikhta hai, Stop button, fail / stop par sandesh box me wapas, fail sawaal history se hatta hai.
  4. Jawab ki lambai 2,048 thi jo sochne me hi kharch ho jaati thi → khaali jawab. Ab kam se kam 8,192 (model ki seema tak); khaali jawab par wajah likhi aati hai.
  5. API key pate (URL) me jaati thi aur `settings.json` me khuli likhi thi. Ab header me jaati hai, DPAPI se band rakhi jaati hai (`ApiKeyProtected`), purani khuli key pehli baar chalne par badal jaati hai.
  6. "Test connection" model vyast hone par "API key check karo" kehta tha. Ab key ki jaanch = model list aana.
  7. File search poore cloud drive me bina seema ke ghoomti thi → ab 8 s / 3000 folder ki seema, saaf batati hai ki poora dekha ya nahi.
  8. Share link PC ki kisi bhi file ka ban jaata tha (AI ke kehne par) → ab sirf drives aur user ke apne folder; app ke data folder ka kabhi nahi.
  9. Canvas chat me bhi dobara chhapta tha aur haath se kiya badlav model tak nahi jaata tha → dono theek.
  10. Har sandesh ke saath saari purani attachments dobara upload hoti thi; 12 MB se badi file chupchaap chhoot jaati thi → ab sirf nayi 2 jaati hain, baaki naam se, badi file bata di jaati hai.
  11. Mic 11 kHz 8-bit → 16 kHz 16-bit mono. Camera sirf Camera app kholta tha → ab li gayi photo apne aap jud jaati hai. Padhkar sunana beech me kat jaata tha aur `**` jaise nishaan padhta tha → theek.
  12. Jawab me `**`, `#` kachche dikhte the, sources click nahi hote the, copy nahi tha → formatting, click hone wale sources, Copy.
  13. Video: 90 s me haar maan leta tha, download link nahi samajhta tha → 8 min tak intezaar, link se download.
  14. Personal Intelligence sirf ek text box tha → ab chat me "yaad rakhna…" kehne par khud judta hai (`remember_about_user`).
  15. Model ki drop-down me band dabbe par "GeminiModelInfo { Id = …" dikhta tha: `Theme.xaml` ke ComboBox me `ContentTemplateSelector` nahi tha (poore app ki har `DisplayMemberPath` wali list par asar). 1 line se theek.
- **Asli Google jaanch (user ki key, alag khaali data folder, asli app aur drives ko chhue bina; key sirf env variable me):** key sahi/galat ki pehchaan ✔ · 22 chat / 8 image / 3 video / 3 music model ✔ · stream jawab (pehla akshar ~8 s, `gemini-4-hydrogen`) ✔ · history ✔ · chup model se 45 s me aage badhna + note ✔ · tool: status + note bana ✔ · yaad rakhna ✔ · canvas alag ✔ · attached file padhi ✔ · file summary ✔ · awaaz → likhai sahi ✔ · mic 16000 Hz / 16 bit / mono ✔ · page ki tasveer (jawab ke beech, baad me, Stop, Tasks, Personal) aur WPF binding galti 0 ✔.
- **Asli jaanch me mili 4 nayi kamiyaan (theek ki):** (a) web search is key par har model par 429 → Deep Research poora fail hota tha; ab bina search jawab + saaf note, model ko dosh nahi. (b) internet atke to "An error occurred while sending the request" → ab saaf sandesh, 2 koshish ke baad rukna, model peeche nahi kiya jaata. (c) English sawaal ka jawab Hindi me → nirdesh saaf kiya. (d) **badi baat:** jab drives peeche upload kar rahe hote hain (us waqt ~235 KB/s) to 170 KB ka sandesh (awaaz / attachment) Google tak pahunchne me 30–170 s leta hai; app 25 s par kaat kar model ko 5 min ke liye hata deta tha (awaaz ki likhai 140 s). Ab bade sandesh ko bhejne ka samay milta hai (`UploadAllowance`, 4 KB/s tak) aur dheemi line ka dosh model par nahi aata.
- **Jo ab bhi kaam nahi karta / jaancha nahi ja saka (sach):** image / video / music — Google ne is key (free plan) par quota 0 rakha hai, isliye asli file kabhi nahi bani; sirf nakli jawab wale test hain. `omni` = video Antigravity ka anumaan hai, pakka nahi. Web search is key par band. "Cloud OAuth login" ka koi sign-in button nahi (mara hua raasta, waise hi chhoda). Usage page sirf app ki apni ginti dikhata hai. Deep Research ek hi sawaal-jawab hai, kai kadam wali khoj nahi. Gemini page Hindi me nahi hai. Phone se key set karne wala raasta (1 line badli) phone par nahi jaancha.
- **Next Steps / Remaining Work:** user ki haan par release banana + install (app abhi drives ke saath chal raha hai, isliye bina poochhe nahi kiya) → asli app me ek baar chat + awaaz dekhna. Commit / push nahi hua (user ne nahi kaha). User ko salah: chat me di gayi GitHub token aur Gemini key badal lein (chat me likhi ja chuki hain).

### [TASK-CLAUDE-GEMINI-2] Gemini Chat: apni web search (Deep Research ab chalta hai) + page Hinglish / Hindi me — CODE + ASLI JAANCH POORI, INSTALL BAAKI
- **Date & Time:** 2026-12-07 11:33 → 15:10
- **Agent & Model:** Claude Code (Claude Fable 5.2); do hisse alag sahayak chats ko diye gaye (web tool ki file + test; anuvaad ki file)
- **Prompt:** "pahe jo chije work nahi kar raha hai usko fix karo or kam ko aalagachat me devid kar lo ki kam jaldi or kosis karna ki kam token use ho"
- **Files Inspected:** `src/CloudSSD.App/Gemini/{GeminiChatService,CloudControlTools}.cs`, `src/CloudSSD.Desktop/LocalizationManager{,.Apps,.Devices}.cs`, `src/CloudSSD.Desktop/Views/GeminiChatView.xaml`, `tests/CloudSSD.Tests/GeminiChatAuditTests.cs`
- **Files Created / Modified:** naye: `src/CloudSSD.App/Gemini/WebResearchTools.cs`, `src/CloudSSD.Desktop/LocalizationManager.Gemini.cs`, `tests/CloudSSD.Tests/{WebResearchToolsTests,GeminiWebResearchChatTests}.cs`; badle: `src/CloudSSD.App/Gemini/GeminiChatService.cs`, `src/CloudSSD.Desktop/LocalizationManager.Devices.cs` (2 line), `docs/{CLAUDE,CHALU_KAAM}.md`
- **Backup Folder:** `backup/2026-12-07_1133_gemini-web-search-and-hindi`
- **Validation Result:** APPROVED — build 0 warning / 0 error, C# unit 812/812 (pehle 762). Release nahi bana, install nahi hua.
- **Summary of Changes:**
  1. **Web search:** Google is key par apni search nahi deta (429). Ab Deep Research me model ko app ke apne do tool milte hain: `web_search` (DuckDuckGo ka HTML page; band ho to Wikipedia) aur `read_web_page`. Pehle Google ki search aazmayi jaati hai; mana ho to usi model se apne tool ke saath dobara, aur 30 min tak Google se dobara nahi poochha jaata. Research me 12 chakkar tak (aam chat me 6).
  2. **Suraksha:** page padhne wala tool sirf public internet ke pate kholta hai (localhost / ghar ke network / 169.254 / 100.64 wale mana), redirect khud nahi maanta, jodte waqt bhi pata dobara jaancha jaata hai (`CreateWebHttp` ka `ConnectCallback`), 1.5 MB / 15 s ki seema. Web tool sirf Deep Research me milte hain, jahan drive wale tool nahi hote: koi web page drive ke kaam nahi chalwa sakta.
  3. **Bhasha:** Gemini page ke 72 fixed text ab app ki bhasha ke saath badalte hain (`GeminiTextsHinglish` / `GeminiTextsHindi`). Model ke jawab, status line aur error sandesh English me hi hain.
- **Asli jaanch (user ki key, asli internet, alag khaali folder):** "rclone ka naya version?" → 3 search, jawab v1.76.0 (6 Nov 2026) sources ke saath, 38 s. "Aaj Delhi ka mausam?" → 1 search, Hinglish me sahi jawab, 10 s. Page ki bhasha tasveer se nahi dekhi (user ke app ki bhasha "English" hai aur use badalna nahi tha); test se dekhi.
- **Next Steps / Remaining Work:** install (user ki haan par). Image / video / music: Google ne is key par band rakha hai — billing ya koi doosri muft seva jodna user ka faisla. Google sign-in button, Usage ki asli ginti: nahi bane. Commit / push nahi hua.

### [TASK-CLAUDE-GEMINI-3] Gemini Chat: laptop par install + asli app me jaanch, usme mili 4 kamiyaan theek — POORA (install ho chuka)
- **Date & Time:** 2026-12-07 14:15 → 2026-12-08 10:30
- **Agent & Model:** Claude Code (Claude Fable 5.2)
- **Prompt:** "laptop pe install karke test karo"
- **Files Inspected:** `src/CloudSSD.App/Gemini/{GeminiChatService,GeminiService}.cs`, `src/CloudSSD.App/{LocalMobileBridgeService.Gemini,BackgroundEngineHost}.cs`, `src/CloudSSD.Agent/Program.cs`, `src/CloudSSD.Desktop/ViewModels/{ConfigViewModels,GeminiChatViewModel}.cs`, `installer/Install-CloudSSD.ps1`, `tools/live-test/pc-close.ps1`
- **Files Created / Modified:** `src/CloudSSD.App/Gemini/GeminiChatService.cs`, `src/CloudSSD.App/Gemini/GeminiService.cs`, `src/CloudSSD.App/LocalMobileBridgeService.Gemini.cs`, `src/CloudSSD.Desktop/ViewModels/ConfigViewModels.cs`, `src/CloudSSD.Desktop/ViewModels/GeminiChatViewModel.cs`, `tests/CloudSSD.Tests/GeminiWebResearchChatTests.cs`, `docs/CLAUDE.md`, `docs/CHALU_KAAM.md`. Release script ne `dist/`, `releases/*.sha256`, `update-manifest.json` badle.
- **Backup Folder:** `backup/2026-12-08_0905_gemini-real-app-fixes`
- **Validation Result:** APPROVED — build 0 warning / 0 error, C# unit 813/813. Release bana (`installer\build-release.ps1 -SkipTests`), `Install-CloudSSD.ps1 -Quiet` se install hua, install hui `CloudSSD.App.dll` aur `Cloud-SSD.dll` `dist` wali se byte-byte same.
- **Pehla install (7 Dec build) — asli app me kya mila:**
  1. Settings → Gemini me key daal kar Connect: model list aayi, "Gemini Chat" tab dikha ✔. Chat mode: "mere drives ka haal?" → asli tool chala, sahi jawab (16 s) ✔. Deep Research: "Mumbai ka mausam" → app ki apni web search se jawab + sources (19 s) ✔.
  2. ✘ Student mode me drives ka sawal → model ne haal **gadh diya** (us mode me drive tool nahi the).
  3. ✘ Default model `gemini-4-neon` tha jiska is key ke plan me quota 0 hai → har sawal par pehle fail, phir backup.
  4. ✘ Save ki hui Gemini key 7 Dec 14:50 aur 8 Dec 06:59 ke beech settings se gayab ho gayi. Karan pakka nahi mila (ho sakta hai user ne khud hataya ho); do raaste mile jo khaali key se saved key mita dete the.
- **Summary of Changes:**
  1. `HasDriveTools(mode)`: drive tool ab Chat, Canvas **aur Student** me. Deep Research me jaan-boojh kar nahi (web page model ko drive tool chalane ke liye na bahka sake); wahan model ko saaf hidayat: drives ka haal kabhi mat batao / andaza mat lagao, Chat mode ka naam lo.
  2. "limit: 0" wala 429 = plan me us model ka hissa hi nahi → 12 ghante tak dobara nahi aazmaya jaata (pehle 30 min). Agar wahi default model tha to jo model jawab de wahi default ban jaata hai aur save hota hai; jawab ke neeche note "… is now the default model." Chat page ki list bhi usi par aa jaati hai.
  3. `GeminiChatService.SuggestChatModel()`: model chuna na ho to Google ki list ka pehla nahi, jo sabse zyada chalne layak hai. Settings ka Connect, `GeminiService.Model` aur chat page teeno isi ko poochhte hain.
  4. Key ki hifazat: Settings ka "Save Settings" khaali dabbe par key nahi mitata (mitane ke liye "Clear Key" hi hai); phone wala `/api/gemini/config` khaali key ko "badla nahi" maanta hai.
- **Doosra install (8 Dec build) — asli app me dobara jaanch:** key restart ke baad bachi rahi ✔ · tab dikha ✔ · Student mode: "Mere drives ka abhi kya haal hai?" → `Cloud Control: get_cloud_status` chala, jawab "G: (All Accounts) aur Y: (Each Account) jude hain", 37 s ✔ · usi jawab ke neeche "gemini-4-neon did not answer (no quota on this plan), so gemini-flash-lite-latest answered. gemini-flash-lite-latest is now the default model." ✔ · agla sawal Chat mode me 20 s, koi note nahi (naya default seedha chala) ✔. Tasveer: `.work\shots\gemini3-final.png`.
- **Install ke baare me seekh (agle session ke liye):**
  1. App band karte waqt "Close Cloud Drive" ka dabba main window ke **andar** khulta hai aur uske Yes / No / Cancel UI Automation me `Pane` dikhte hain, `Button` nahi. `tools\live-test\pc-close.ps1` ise nahi pakadta. Maine "Yes" (drives jude rahein) uske window handle par BM_CLICK bhej kar dabaya.
  2. "Yes" ke baad `Cloud-SSD-Storage.exe` (background helper) chalu ho jaata hai aur installer use chalta dekh kar ruk jaata hai. Use maarna nahi: event `Local\CloudSSD.StorageEngine.Yield` set karo → helper drives jude chhod kar khud nikal jaata hai (`ShutdownAndExitAsync(keepMounts: true)`). Phir install chalta hai. Poore samay C, G, Y, Z jude rahe.
- **Galti jo hui (sach):** 7 Dec ko jaanch ke beech user app chala rahe the aur page Settings par badal gaya; mera likha text "LOCAL GAMES FOLDER" ke dabbe me chala gaya aur "Open Data Folder" dab gaya (ek Explorer window khuli). Kuch save nahi hua; dabba agle din wapas `%LOCALAPPDATA%\Cloud-SSD\local-games` kar diya. Ab sawal bhejne wali script pehle dekhti hai ki Gemini page hi khula hai.
- **Dhyan:** user ki Gemini key ab **asli app** ki settings me hai (DPAPI se band, `ApiKeyProtected`; khuli kahin nahi). Hatani ho: Settings → Gemini → Clear Key. Project ki kisi file me key / token nahi hai (jaancha).
- **Jo ab bhi kaam nahi karta / jaancha nahi gaya:** image / video / music (Google ne is free key par quota 0 rakha hai). Asli app me mic, camera, Canvas, Hindi / Hinglish page haath se nahi dekhe (alag jaanch-program me dekhe the). Dekha par theek nahi kiya: log me rclone ki "Failed to save config after 10 tries" chetavni, 6 Dec se atka ek `rclone listremotes` process, Gemini tab judne se side ki patti thodi bahar jaati hai, integration test `GameFlowTests.Demo_game_launches…` (is kaam se alag).
- **Next Steps / Remaining Work:** commit / push nahi hua (user ne nahi kaha). `pc-close.ps1` ko naye dabbe + helper ke hisaab se theek karna. User ko salah: chat me chipkaya GitHub token aur Gemini key badal lein.

### [TASK-CLAUDE-README-SHORT] Root README chhota kiya — COMPLETE (commit + push main aur feature/multi-device)
- **Date & Time:** 2026-12-12 09:51 (shuru, adhoora chhoota) -> 22:50 (poora)
- **Agent & Model:** Claude Code (Claude Opus 5.5)
- **Prompt:** "Cloud-Drive jo iska readme file hai uska detail kam karna hai ... short point me explain karna hai ki ye app kya chij hai or iska use kya hai or jo image hai eak jayse wale use karo or usme youtube video wala section na ho"
- **Files Inspected:** `README.md` (root), `RULE.md`, `screenshots/*`, `docs/CURRENT_TASK.json`, `tools/backup/backup.ps1`
- **Files Created / Modified:** `../../../README.md` (929 -> 104 line), `docs/{CLAUDE,CHALU_KAAM}.md`, `docs/CURRENT_TASK.json`
- **Backup Folder:** `backup/2026-12-12_0951_readme-short` (`root-before/README.md` = purana README; `complete/`)
- **Validation Result:** sirf docs badla, build/test ki zaroorat nahi; saare local link/photo maujood.
- **Summary of Changes:** README ab: app kya hai, kis kaam aata hai, shuru kaise karein, ek jaise design ki 3 phone + 4 PC photo, zaroori baatein, detail docs ke link. Video wali photo nahi.
- **Next Steps / Remaining Work:** GitHub par 10 Dec ki google-site-verification meta line README me rakhi. Project ka apna `README.md` aur `docs/README.md` abhi lambe hi hain.
