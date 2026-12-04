# 9Drive Feature Suite — Cloud-SSD v0.9.0 Complete Summary

## 1. Yeh kya hai (Simple Hinglish Summary)
Humne **zenhosta/9drive** repo ke sabse behtareen features ko Cloud-SSD ke **WinFsp + rclone** virtual drive engine, Desktop WPF UI, Mobile/Web PWA app, aur `cpx` CLI mein natively integrate kiya hai.

## 2. Kya-kya naya bana hai (5 Modules)
1. **Upload Routing Policy & Visual Quota Tracker (`mfs`, `lus`, `ff`, `rand`)**:
   - Ab aap decide kar sakte hain ki `Z:` (All Accounts) mein nayi upload kis cloud account mein jaye:
     - `mfs`: Sabse zyada khali space wale account mein (Default)
     - `lus`: Sabse kam bhare hue account mein
     - `ff`: Aapki custom priority list ke hisaab se (▲ / ▼ buttons se upar-neeche set karein)
     - `rand`: Sabhi writable accounts mein barabar distribute karein
   - Har account ke saamne green (<70%), amber (70–90%), ya red (>=90%) quota bar + total summary bar dikhta hai Desktop aur Phone (`Cloud SSD` sheet) dono par.
2. **Native S3 / Cloudflare R2 / Backblaze B2 / MinIO / Wasabi Provider**:
   - `Connect Cloud Account` window mein naya **"S3 / R2 Bucket"** tab joda gaya hai.
   - Cloudflare R2 (10 GB free preset), AWS S3, Backblaze B2, MinIO, Wasabi aur custom S3 buckets ab `rclone rcd` loop se DPAPI-encrypted config ke saath direct `Z:` / `Y:` drives mein mount hote hain.
3. **Public Share Links Manager + Built-in Web Viewer (`/v/<id>` & `/v/<id>/embed`)**:
   - `SsdFilesView` mein **"🔗 Share Link"** button + right-click menu aur Mobile Files sheet mein **"Share link"** option.
   - Kisi bhi file ka Web Viewer URL (`/v/<id>`) dark preview UI kholta hai (images, HTTP range streaming `<video>`, `<audio>`, PDF iframe, syntax-safe code/text preview, Copy Link, Embed `<iframe>` snippet, aur Download `/s/<id>?dl=1`), bina one-time quota kharch kiye inline preview ke dauraan.
4. **Desktop File Manager Upgrade + Multi-Select ZIP + Search/Activity/Trash APIs**:
   - `SsdFilesView` mein live Search bar + Deep subfolder search, File Type dropdown, **New Folder**, **Rename**, **Move**, **Delete**, **Download ZIP**, aur selected File Details bar joda gaya hai.
   - Bridge endpoints: `/api/fs/batch-zip` (Desktop + Mobile ZIP button se multiple files/folders ko ek `.zip` mein download), extended `/api/fs/search` (`kind`, `minSize`, `maxSize`), `/api/activity/logs`, `/api/trash/list`, `/api/trash/restore`, `/api/trash/empty`.
5. **Developer Upload API (`POST /api/v1/uploads` + `cssd_live_` API Keys), Config Backup/Restore (.zip) & CLI**:
   - `Settings -> General` mein SHA-256 hashed scoped API keys (`cssd_live_...`, ek baar display) aur zero-RAM-buffering streaming upload endpoint `POST /api/v1/uploads` (raw octet-stream + `multipart/form-data` direct to `.cssd-part`).
   - 1-click **Export Config (.zip)** aur **Restore Config (.zip)** (restore se pehle safety backup banta hai).
   - Naye `cpx` CLI commands: `cpx quota`, `cpx routing [mfs|lus|ff|rand]`, `cpx share <file|list|revoke>`, `cpx apikeys <list|create|revoke>`.

## 3. Andar se kaise kaam karta hai (Architecture Flow)
```
[Desktop WPF / Mobile PWA / cpx CLI / curl]
   │
   ├── Routing (mfs/lus/ff/rand) ──▶ AppHost.SyncStandardDrivesAsync ──▶ rclone union (create_policy) ──▶ Z:
   ├── Connect S3 Bucket ──────────▶ S3Connector (rclone rcd + DPAPI) ──▶ AppSettings.S3Accounts + Z:/Y:
   ├── Share Links & Web Viewer ───▶ ShareStore ──▶ /api/links/* + /v/{id} Viewer + /s/{id}?inline=1 / ?dl=1
   ├── File Manager & ZIP/Trash ───▶ SsdFilesView / /api/fs/batch-zip / AccessLog / DeleteLog / RecycleBin
   └── External Upload API ────────▶ Bearer cssd_live_ (ApiKeyStore SHA-256) ──▶ /api/v1/uploads (.cssd-part -> file)
```

## 4. Jaanch (Verification Results — After Final Edit)
- **Mobile JS & i18n Tests:** `node --test tests/mobile-js/data.test.js tests/mobile-js/i18n.test.js` → **48/48 Passed, 0 Failed**
- **Asset Parity (Android assets vs Desktop wwwroot):** `index.html`, `app.js`, `fs.js`, `i18n-words.js` SHA-256 match = **True**
- **Solution Build & Full C# Suite:** `tools\backup\backup.ps1 validate` → **0 Warnings, 0 Errors; 708/708 Tests Passed** (`Result: APPROVED`)
- **Virtual Phone E2E (390×844 Headless Edge CDP + live TestPc bridge 8092 + `cpx` CLI):**
  - Real UI 6-digit pairing (`Virtual Pixel 9` -> `LAPTOP-FH4BP0RF`) ✓
  - Cloud SSD sheet 4 routing chips + live switch to `ff` mode ✓
  - `POST /api/v1/uploads` with `Bearer cssd_live_...` minted by `cpx apikeys create` ✓
  - Interactive UI `From phone` -> `More` -> `Share link` -> `Create 24-hour link` -> rendered `/v/<id>` Web Viewer in 390×844 mobile viewport ✓
  - Batch ZIP (`PK` signature), filtered docs search, `/api/activity/logs`, `/api/trash/list` ✓
- **Release Build & Install:** `installer\build-release.ps1` → `Cloud-SSD-0.9.0-win-x64.zip` (96 MB) & `Cloud-SSD-0.9.0-setup.exe` (70.8 MB), installed to `%LOCALAPPDATA%\Programs\Cloud-SSD\` and verified running live.

## 5. Files
- **New (14):** `src/CloudSSD.Core/StorageRoutingModels.cs`, `src/CloudSSD.Mount/S3Connector.cs`, `src/CloudSSD.App/ApiKeyStore.cs`, `src/CloudSSD.App/ConfigBackupService.cs`, `src/CloudSSD.App/LocalMobileBridgeService.{Storage,Links,ActivityTrash,PublicApi}.cs`, `src/CloudSSD.Desktop/Views/ShareLinkWindow.cs`, `src/CloudSSD.Cli/DriveExtrasCli.cs`, `tests/CloudSSD.Tests/{QuotaRoutingTests,S3ConnectorTests,FilesAndActivityTests,PublicApiAndBackupTests}.cs`
- **Changed (30):** See `CHANGED-FILES.txt` in this folder.

## 6. Wapas kaise jaayein (Revert)
```powershell
powershell -ExecutionPolicy Bypass -File tools\backup\backup.ps1 restore -Folder "2026-12-03_1448_9drive-features-suite"
```
