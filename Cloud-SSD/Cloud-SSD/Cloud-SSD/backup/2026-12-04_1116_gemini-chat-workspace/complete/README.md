# Conditional Gemini App-Style Chat Workspace

## 1. Yeh kya hai?
- **Conditional Gemini Chat Tab:** Sidebar me **Gemini Chat** tab sirf tabhi show hota hai jab Settings me valid Gemini API key / Cloud OAuth configured ho (`Host.Gemini.IsConfigured`). Key hatane par tab wapas hide ho jata hai.
- **Live `/v1beta/models` Model Selector:** Hardcoded models nahi hain — Google ke `/v1beta/models` endpoint se wahi Chat/Image/Video/Music models load hote hain jo aapki API key par enabled hain.
- **Gemini App Jaisa Full Workspace:**
  - **Left Menu Drawer (`☰`):** New Chat, My Stuff / Library, Scheduled Tasks, More (Custom Video, Student, New Note), Chat History, aur Settings & Tools (Usage & Limits, Personal Intelligence, Avatar, Task Settings, Gem Manager, Voice & Mic, **Cloud Control**).
  - **Bottom Composer:** `+` menu (Photos, Camera, Avatar/Gem, File, Cloud Drive `Z:`/`Y:`, Notebook, Map/Location), mode chips (`Create Image`, `Create Video`, `Create Music`, `Canvas`, `Deep Research`, `Personal Intelligence`, `Student`), aur Windows Microphone (`🎤`) voice transcription.
  - **Cloud Control (Device Control ki jagah):** 6 real function tools (`get_cloud_status`, `list_cloud_folder`, `search_cloud_files`, `get_storage_and_cache_stats`, `create_share_link`, `create_cloud_note`).

## 2. Andar se kaise chalta hai?
```text
[Settings -> API Key Save / Connect] -> Host.NotifyStateChanged()
       │
       ├──▶ MainViewModel.SyncGeminiTabVisibility() -> Sidebar shows "Gemini Chat"
       └──▶ GeminiChatService.FetchAvailableModelsAsync() -> GET /v1beta/models
                │
                ▼
         [Chat / Tools / Media / Canvas / Deep Research]
                ├──▶ CloudControlTools -> Real Z:/Y: drives, ShareStore, GeminiChatStore
                ├──▶ GeminiChatStore (cloudssd.db) -> threads, gems, notes, library, tasks
                └──▶ GeminiSchedulerService -> Runs due tasks every 60s -> Bell Alert
```

## 3. Badli aur nayi files
- `src/CloudSSD.Core/Settings.cs`
- `src/CloudSSD.App/Gemini/GeminiChatStore.cs`, `CloudControlTools.cs`, `GeminiChatService.cs`, `GeminiSchedulerService.cs`, `GeminiService.cs`
- `src/CloudSSD.App/AppHost.cs`
- `src/CloudSSD.Desktop/Services/VoiceAndCameraService.cs`, `ViewModels/GeminiChatViewModel.cs`, `Views/GeminiChatView.xaml(.cs)`
- `src/CloudSSD.Desktop/MainWindow.xaml`, `ViewModels/MainViewModel.cs`, `ViewModels/ConfigViewModels.cs`, `Views/SettingsView.xaml`
- `tests/CloudSSD.Tests/GeminiChatWorkspaceTests.cs`

## 4. Jaanch (Verification)
- `dotnet build CloudSSD.slnx` (Debug & Release): **0 warnings, 0 errors**
- `dotnet test tests\CloudSSD.Tests`: **728/728 passed** (0 failed, 0 skipped)
- `installer\build-release.ps1`: `Cloud-SSD-0.9.0-win-x64.zip` (95.8 MB) & `Cloud-SSD-0.9.0-setup.exe` (71.5 MB) built aur `releases\` me sync.

## 5. Wapas kaise jaayein (Rollback)
```powershell
powershell -ExecutionPolicy Bypass -File tools\backup\backup.ps1 restore -Folder "2026-12-04_1116_gemini-chat-workspace"
```
