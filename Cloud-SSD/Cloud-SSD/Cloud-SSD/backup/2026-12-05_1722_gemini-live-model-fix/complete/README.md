# Live Gemini API Verification & HTTP/1.1 Tooling Fix

## Yeh kya hai aur kya kaam hua
User dwara di gayi live Gemini API key (`AQ...` Express key) par real end-to-end API testing ki gayi, aur testing ke dauran mile 3 asli bugs fix kiye gaye:

1. **HTTP/1.1 Enforcement + Tool Schema Fix (`GeminiChatService.cs`, `GeminiService.cs`, `CloudControlTools.cs`):**
   - `.NET SocketsHttpHandler` ke default HTTP/2 par `ResponseEnded` / stall aur zero-argument Cloud Control tools (`get_cloud_status`, `get_storage_and_cache_stats`) ke empty `properties: {}` se multi-hop timeout ho raha tha.
   - `HttpVersion.Version11` enforce kiya gaya, zero-arg tools me empty `parameters` hatai gayi, aur `functionCall.id` ko `functionResponse.id` me preserve kiya gaya.
2. **Model Classification & WebSocket Filtering:**
   - `/v1beta/models` se keval REST generative endpoints (`generateContent` / `predict` / `predictLongRunning`) rakhe gaye (`bidiGenerateContent`-only Live WebSocket models dropdown se hataye gaye).
   - `gemini-omni-*` ko `video` aur `*-tts` ko `tts` category me rakha gaya.
3. **Automatic Flash Failover & Honest Free-Tier 429 Quota Handling:**
   - Agar primary chat model `404`/`429`/`503` de ya 22s me respond na kare to live discovered Flash models (`gemini-3.8-flash`, `gemini-flash-latest`, `gemini-3.5-flash`) par automatic failover hota hai.
   - Image / Music / Video generation par Google Free Tier `429 (limit: 0)` aane par crash ki jagah clear Hinglish/English message dikhta hai.

## Flow
```
API Key -> TestConnectionAsync (HTTP/1.1 GET /v1beta/models + OK check)
        -> FetchAvailableModelsAsync (49 REST models filtered & categorized)
        -> SendChatTurnAsync (gemini-4-hydrogen / Flash failover + Cloud Control SQLite tools)
        -> Media endpoints (429 Free-Tier quota handled gracefully without crash)
```

## Badli Gayi Files
- [CloudControlTools.cs](file:///c:/Users/rosha/Downloads/All%20Project/Cloud-Drive/Cloud-SSD/Cloud-SSD/Cloud-SSD/src/CloudSSD.App/Gemini/CloudControlTools.cs)
- [GeminiChatService.cs](file:///c:/Users/rosha/Downloads/All%20Project/Cloud-Drive/Cloud-SSD/Cloud-SSD/Cloud-SSD/src/CloudSSD.App/Gemini/GeminiChatService.cs)
- [GeminiService.cs](file:///c:/Users/rosha/Downloads/All%20Project/Cloud-Drive/Cloud-SSD/Cloud-SSD/Cloud-SSD/src/CloudSSD.App/Gemini/GeminiService.cs)
- [GeminiChatWorkspaceTests.cs](file:///c:/Users/rosha/Downloads/All%20Project/Cloud-Drive/Cloud-SSD/Cloud-SSD/Cloud-SSD/tests/CloudSSD.Tests/GeminiChatWorkspaceTests.cs)
- [antigravity.md](file:///c:/Users/rosha/Downloads/All%20Project/Cloud-Drive/Cloud-SSD/Cloud-SSD/Cloud-SSD/docs/antigravity.md)
- [CHALU_KAAM.md](file:///c:/Users/rosha/Downloads/All%20Project/Cloud-Drive/Cloud-SSD/Cloud-SSD/Cloud-SSD/docs/CHALU_KAAM.md)

## Jaanch
- Live Gemini API key test (`LiveGeminiHarness`):
  - `TestConnectionAsync`: `Connected: True`
  - `/v1beta/models`: `49` models (`30 chat`, `8 image`, `5 tts`, `3 video`, `3 music`)
  - Live Chat + Cloud Control tools (`gemini-4-hydrogen`): `get_cloud_status` + `create_cloud_note(Live Test)` pass, SQLite me 1 note save.
  - Media (`gemini-2.5-flash-image`, `lyria-3-clip-preview`): Live `429 limit: 0` quota cleanly caught and explained.
- `dotnet test tests\CloudSSD.Tests`: **728/728 passed**
- `backup.ps1 validate`: **APPROVED** (0 warnings, 0 errors, 728/728 tests passed)
- Release build: `Cloud-SSD-0.9.0-win-x64.zip` (`95.9 MB`) + `Cloud-SSD-0.9.0-setup.exe` (`71.5 MB`) in `dist\` and `releases\`.

## Wapas Kaise Jaayein
`powershell -ExecutionPolicy Bypass -File tools\backup\backup.ps1 restore -Folder "2026-12-05_1722_gemini-live-model-fix"`
