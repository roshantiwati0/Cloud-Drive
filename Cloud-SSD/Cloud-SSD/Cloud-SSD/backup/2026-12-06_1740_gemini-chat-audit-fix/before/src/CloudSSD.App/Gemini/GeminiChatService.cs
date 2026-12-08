using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CloudSSD.Core;
using Microsoft.Extensions.Logging;

namespace CloudSSD.App.Gemini;

public enum GeminiChatMode { Normal, CreateImage, CreateVideo, CreateMusic, Canvas, DeepResearch, Student }

public sealed record GeminiModelInfo(
    string Id,
    string DisplayName,
    string Description,
    IReadOnlyList<string> SupportedMethods,
    string Category) // chat | image | video | music
{
    public string Label => string.IsNullOrWhiteSpace(DisplayName) ? Id : $"{DisplayName} ({Id})";
}

/// <summary>
/// Full-featured Gemini Chat API engine:
/// - Live /v1beta/models discovery (only shows models actually enabled on the user's API key).
/// - Multi-turn conversation + multimodal attachments (files, photos, camera, Cloud-SSD drives, notes).
/// - Cloud Control function-calling tools.
/// - Deep Research (Google Search grounding + citations), Canvas, Student mode, Personal Intelligence.
/// - Real Media Generation (Image / Video / Music) strictly gated by models returned in /v1beta/models.
/// - Audio WAV transcription for Windows Mic input.
/// </summary>
public sealed class GeminiChatService
{
    private readonly AppHost _host;
    private readonly ILogger _log;
    private readonly Func<HttpClient> _httpFactory;

    public GeminiChatService(AppHost host, ILogger<GeminiChatService> log, Func<HttpClient>? httpFactory = null)
    {
        _host = host;
        _log = log;
        _httpFactory = httpFactory ?? CreateDefaultHttp;
    }

    public IReadOnlyList<GeminiModelInfo> AvailableModels { get; private set; } = Array.Empty<GeminiModelInfo>();
    public string LibraryDirectory => Path.Combine(_host.Paths.DataRoot, "gemini-library");

    private static readonly string[] PreferredFlashOrder =
    [
        "gemini-3.8-flash",
        "gemini-flash-latest",
        "gemini-3.5-flash",
        "gemini-3.7-flash",
        "gemini-3.6-flash",
        "gemini-3-flash-preview",
        "gemini-2.5-flash"
    ];

    private static HttpClient CreateDefaultHttp() =>
        new(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(15)
        })
        {
            Timeout = TimeSpan.FromSeconds(90)
        };

    /// <summary>
    /// Queries GET /v1beta/models live so ONLY models actually supported by the user's API key/token are listed.
    /// Never invents or hardcodes models.
    /// </summary>
    public async Task<IReadOnlyList<GeminiModelInfo>> FetchAvailableModelsAsync(CancellationToken ct = default)
    {
        var auth = _host.Gemini.GetAuthHeaderOrKey();
        if (auth == null)
        {
            AvailableModels = Array.Empty<GeminiModelInfo>();
            return AvailableModels;
        }

        var list = new List<GeminiModelInfo>();
        string? pageToken = null;
        using var http = _httpFactory();

        do
        {
            var url = "https://generativelanguage.googleapis.com/v1beta/models?pageSize=200" +
                      (pageToken != null ? $"&pageToken={Uri.EscapeDataString(pageToken)}" : "");
            using var req = BuildAuthedRequest(HttpMethod.Get, url, auth.Value);
            using var resp = await http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"Could not load models ({(int)resp.StatusCode}): {ExtractError(body)}");

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in arr.EnumerateArray())
                {
                    var fullName = m.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var id = fullName.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? fullName[7..] : fullName;
                    if (string.IsNullOrWhiteSpace(id)) continue;

                    var methods = new List<string>();
                    if (m.TryGetProperty("supportedGenerationMethods", out var sm) && sm.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in sm.EnumerateArray())
                            if (item.GetString() is { Length: > 0 } s) methods.Add(s);
                    }

                    // Keep only REST-callable generative models (chat, image, video, music) — skip embedding/aqa and WebSocket-only models.
                    var supportsGen = methods.Any(x => x is "generateContent" or "predict" or "predictLongRunning");
                    if (!supportsGen) continue;

                    var disp = m.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? id : id;
                    var desc = m.TryGetProperty("description", out var ds) ? ds.GetString() ?? "" : "";
                    var cat = ClassifyModelCategory(id, desc, methods);
                    list.Add(new GeminiModelInfo(id, disp, desc, methods, cat));
                }
            }
            pageToken = doc.RootElement.TryGetProperty("nextPageToken", out var pt) ? pt.GetString() : null;
        }
        while (!string.IsNullOrWhiteSpace(pageToken));

        AvailableModels = list;
        if (list.Count > 0 && !list.Any(m => m.Id.Equals(_host.Settings.Gemini.Model, StringComparison.OrdinalIgnoreCase))
            && PickPreferredChatModel(list) is { } firstChat)
        {
            _host.Settings.Gemini.Model = firstChat.Id;
            _host.SaveSettings();
        }
        return AvailableModels;
    }

    public static string ClassifyModelCategory(string id, string description, IReadOnlyList<string> methods)
    {
        var lower = (id + " " + description).ToLowerInvariant();
        if (lower.Contains("lyria") || lower.Contains("music")) return "music";
        if (lower.Contains("veo") || lower.Contains("genie") || lower.Contains("omni")
            || (lower.Contains("video") && lower.Contains("generat"))
            || methods.Contains("predictLongRunning"))
            return "video";
        if (lower.Contains("-image") || lower.Contains("imagen") || lower.Contains("nano-banana"))
            return "image";
        if (id.EndsWith("-tts", StringComparison.OrdinalIgnoreCase) || id.Contains("-tts-", StringComparison.OrdinalIgnoreCase))
            return "tts";
        return "chat";
    }

    public async Task<GeminiChatMessage> SendChatTurnAsync(
        GeminiChatThread thread,
        string userPrompt,
        IReadOnlyList<ChatAttachment> attachments,
        GeminiChatMode mode,
        string? selectedModelId,
        CancellationToken ct = default)
    {
        var auth = _host.Gemini.GetAuthHeaderOrKey()
            ?? throw new InvalidOperationException("Gemini API key or Cloud OAuth login is not configured.");

        // Ensure live /v1beta/models is loaded so we never guess a model.
        if (AvailableModels.Count == 0)
        {
            try { await FetchAvailableModelsAsync(ct); }
            catch (Exception ex) { _log.LogDebug(ex, "Live model discovery before chat failed"); }
        }

        var userMsg = new GeminiChatMessage
        {
            Role = "user",
            Text = userPrompt,
            Mode = mode.ToString(),
            Attachments = attachments.ToList()
        };
        thread.Messages.Add(userMsg);
        if (thread.Title == "New Chat" && !string.IsNullOrWhiteSpace(userPrompt))
            thread.Title = userPrompt.Length > 42 ? userPrompt[..42].Trim() + "…" : userPrompt.Trim();

        GeminiChatMessage reply;
        if (mode is GeminiChatMode.CreateImage or GeminiChatMode.CreateVideo or GeminiChatMode.CreateMusic)
            reply = await RunMediaGenerationAsync(userPrompt, attachments, mode, selectedModelId, auth, ct);
        else
            reply = await RunTextAndToolsTurnAsync(thread, mode, selectedModelId, auth, ct);

        thread.Messages.Add(reply);
        if (!string.IsNullOrWhiteSpace(reply.CanvasContent))
            thread.LatestCanvas = reply.CanvasContent;
        thread.Model = reply.ModelUsed ?? selectedModelId;
        _host.GeminiStore.SaveThread(thread);
        _host.NotifyStateChanged();
        return reply;
    }

    private async Task<GeminiChatMessage> RunTextAndToolsTurnAsync(
        GeminiChatThread thread,
        GeminiChatMode mode,
        string? selectedModelId,
        (bool IsBearer, string Value) auth,
        CancellationToken ct)
    {
        var candidates = ResolveChatCandidates(selectedModelId);
        if (candidates.Count == 0)
            throw new InvalidOperationException("No chat model was returned by /v1beta/models for this API key.");

        var contents = await BuildContentsHistoryAsync(thread, ct);
        var systemText = BuildSystemInstruction(thread, mode);

        using var http = _httpFactory();
        var useSearch = mode == GeminiChatMode.DeepResearch;
        var useCloudTools = _host.Settings.Gemini.CloudControlEnabled && mode is GeminiChatMode.Normal or GeminiChatMode.Canvas;

        Exception? lastErr = null;
        for (int ci = 0; ci < candidates.Count; ci++)
        {
            var model = candidates[ci];
            var hasMoreBackups = ci < candidates.Count - 1;
            var hopContents = new List<object>(contents);
            var toolActions = new List<string>();
            var allSources = new List<string>();
            var searchForModel = useSearch;
            var switchedModel = false;

            for (int hop = 0; hop < 4; hop++)
            {
                var payload = BuildGeneratePayload(hopContents, systemText, useCloudTools, searchForModel);
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";
                using var req = BuildAuthedJsonRequest(url, payload, auth);

                // Bound hop-0 wait when fallback Flash models are available so a stalled preview model fails over fast.
                using var hopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (hop == 0 && hasMoreBackups)
                    hopCts.CancelAfter(TimeSpan.FromSeconds(22));

                HttpResponseMessage resp;
                string body;
                try
                {
                    resp = await http.SendAsync(req, hopCts.Token);
                    body = await resp.Content.ReadAsStringAsync(hopCts.Token);
                }
                catch (Exception ex) when (hop == 0 && hasMoreBackups && !ct.IsCancellationRequested &&
                                           (ex is HttpRequestException or TaskCanceledException or OperationCanceledException))
                {
                    _log.LogWarning(ex, "Gemini model {Model} stalled/errored on hop 0; trying next live Flash backup", model);
                    lastErr = ex;
                    switchedModel = true;
                    break;
                }

                using (resp)
                {
                    // Some models/keys reject google_search tool; retry gracefully without search tool if needed.
                    if (!resp.IsSuccessStatusCode && searchForModel && body.Contains("tool", StringComparison.OrdinalIgnoreCase))
                    {
                        searchForModel = false;
                        continue;
                    }

                    if (!resp.IsSuccessStatusCode)
                    {
                        var errEx = new HttpRequestException($"Gemini API ({(int)resp.StatusCode} on {model}): {ExtractError(body)}");
                        var status = (int)resp.StatusCode;
                        if (hop == 0 && hasMoreBackups && status is 404 or 429 or 500 or 503 or 504)
                        {
                            _log.LogWarning("Gemini model {Model} returned {Status}; failing over to backup chat model", model, status);
                            lastErr = errEx;
                            switchedModel = true;
                            break;
                        }
                        throw errEx;
                    }

                    using var doc = JsonDocument.Parse(body);
                    RecordUsage(doc.RootElement);
                    CollectSources(doc.RootElement, allSources);

                    if (!doc.RootElement.TryGetProperty("candidates", out var cands) || cands.GetArrayLength() == 0)
                    {
                        return new GeminiChatMessage
                        {
                            Role = "model",
                            Text = "(No response returned)",
                            Mode = mode.ToString(),
                            ModelUsed = model,
                            ToolActions = toolActions,
                            Sources = allSources.Distinct().ToList()
                        };
                    }

                    var candContent = cands[0].GetProperty("content");
                    var parts = candContent.GetProperty("parts");

                    var functionCalls = new List<(string Name, string? Id, JsonElement Args)>();
                    var textBuilder = new StringBuilder();
                    foreach (var p in parts.EnumerateArray())
                    {
                        if (p.TryGetProperty("text", out var t)) textBuilder.Append(t.GetString());
                        if (p.TryGetProperty("functionCall", out var fc))
                        {
                            var fnName = fc.GetProperty("name").GetString() ?? "";
                            var fnId = fc.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                            var fnArgs = fc.TryGetProperty("args", out var a) ? a.Clone() : JsonDocument.Parse("{}").RootElement;
                            functionCalls.Add((fnName, fnId, fnArgs));
                        }
                    }

                    if (functionCalls.Count == 0)
                    {
                        var finalText = textBuilder.ToString().Trim();
                        string? canvas = null;
                        if (mode == GeminiChatMode.Canvas)
                            canvas = ExtractCanvasOrFull(finalText);
                        return new GeminiChatMessage
                        {
                            Role = "model",
                            Text = string.IsNullOrEmpty(finalText) ? "(No text returned)" : finalText,
                            Mode = mode.ToString(),
                            ModelUsed = model,
                            ToolActions = toolActions,
                            Sources = allSources.Distinct().ToList(),
                            CanvasContent = canvas
                        };
                    }

                    // Append model's functionCall turn + real Cloud Control tool responses and continue loop
                    hopContents.Add(JsonSerializer.Deserialize<object>(candContent.GetRawText())!);
                    var responseParts = new List<object>();
                    foreach (var (fnName, fnId, fnArgs) in functionCalls)
                    {
                        var (label, resObj) = await CloudControlTools.ExecuteAsync(_host, fnName, fnArgs, ct);
                        toolActions.Add(label);
                        object fnResp = string.IsNullOrEmpty(fnId)
                            ? new { name = fnName, response = resObj }
                            : new { id = fnId, name = fnName, response = resObj };
                        responseParts.Add(new { functionResponse = fnResp });
                    }
                    hopContents.Add(new { role = "user", parts = responseParts });
                }
            }

            if (switchedModel) continue;

            return new GeminiChatMessage
            {
                Role = "model",
                Text = "Tool execution limit reached without a final response.",
                Mode = mode.ToString(),
                ModelUsed = model,
                ToolActions = toolActions,
                Sources = allSources.Distinct().ToList()
            };
        }

        throw lastErr ?? new InvalidOperationException("All candidate Gemini chat models failed.");
    }

    private async Task<GeminiChatMessage> RunMediaGenerationAsync(
        string prompt,
        IReadOnlyList<ChatAttachment> attachments,
        GeminiChatMode mode,
        string? selectedModelId,
        (bool IsBearer, string Value) auth,
        CancellationToken ct)
    {
        var wantCategory = mode switch
        {
            GeminiChatMode.CreateImage => "image",
            GeminiChatMode.CreateVideo => "video",
            GeminiChatMode.CreateMusic => "music",
            _ => "image"
        };

        var modelInfo = PickMediaModel(wantCategory, selectedModelId);
        if (modelInfo == null)
        {
            var availSummary = AvailableModels.Count == 0
                ? "none loaded yet"
                : string.Join(", ", AvailableModels.Select(m => $"{m.Id} [{m.Category}]").Take(8));
            return new GeminiChatMessage
            {
                Role = "model",
                Mode = mode.ToString(),
                Text = $"Aapki API key ke `/v1beta/models` list me koi **{wantCategory} generation** model enabled nahi mila.\n\nAvailable models on your key: {availSummary}."
            };
        }

        Directory.CreateDirectory(LibraryDirectory);
        using var http = _httpFactory();

        if (wantCategory == "image")
        {
            // Support both native Gemini image models (:generateContent with responseModalities) and Imagen (:predict)
            if (modelInfo.SupportedMethods.Contains("generateContent"))
            {
                var parts = await BuildAttachmentPartsAsync(attachments, ct);
                parts.Add(new { text = prompt });
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{modelInfo.Id}:generateContent";
                var payload = new
                {
                    contents = new[] { new { role = "user", parts } },
                    generationConfig = new { responseModalities = new[] { "TEXT", "IMAGE" } }
                };
                using var req = BuildAuthedJsonRequest(url, payload, auth);
                using var resp = await http.SendAsync(req, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                {
                    if ((int)resp.StatusCode == 429)
                        return BuildMediaQuotaMessage(mode, modelInfo.Id, body);
                    throw new HttpRequestException($"Image generation failed ({(int)resp.StatusCode}): {ExtractError(body)}");
                }

                return SaveGeneratedMediaFromGenerateContent(body, prompt, modelInfo.Id, "image", ".png");
            }
            if (modelInfo.SupportedMethods.Contains("predict"))
            {
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{modelInfo.Id}:predict";
                var payload = new { instances = new[] { new { prompt } }, parameters = new { sampleCount = 1 } };
                using var req = BuildAuthedJsonRequest(url, payload, auth);
                using var resp = await http.SendAsync(req, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                {
                    if ((int)resp.StatusCode == 429)
                        return BuildMediaQuotaMessage(mode, modelInfo.Id, body);
                    throw new HttpRequestException($"Image predict failed ({(int)resp.StatusCode}): {ExtractError(body)}");
                }
                return SaveGeneratedMediaFromPredict(body, prompt, modelInfo.Id, "image", ".png");
            }
        }

        if (wantCategory == "video")
        {
            if (modelInfo.SupportedMethods.Contains("predictLongRunning"))
            {
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{modelInfo.Id}:predictLongRunning";
                var payload = new { instances = new[] { new { prompt } } };
                using var req = BuildAuthedJsonRequest(url, payload, auth);
                using var resp = await http.SendAsync(req, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                {
                    if ((int)resp.StatusCode == 429)
                        return BuildMediaQuotaMessage(mode, modelInfo.Id, body);
                    throw new HttpRequestException($"Video generation failed ({(int)resp.StatusCode}): {ExtractError(body)}");
                }

                using var opDoc = JsonDocument.Parse(body);
                var opName = opDoc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(opName))
                    return new GeminiChatMessage { Role = "model", Mode = mode.ToString(), ModelUsed = modelInfo.Id, Text = body };

                // Poll operation up to 90s
                for (int i = 0; i < 18 && !ct.IsCancellationRequested; i++)
                {
                    await Task.Delay(5000, ct);
                    using var pollReq = BuildAuthedRequest(HttpMethod.Get, $"https://generativelanguage.googleapis.com/v1beta/{opName}", auth);
                    using var pollResp = await http.SendAsync(pollReq, ct);
                    var pollBody = await pollResp.Content.ReadAsStringAsync(ct);
                    using var pDoc = JsonDocument.Parse(pollBody);
                    if (pDoc.RootElement.TryGetProperty("done", out var d) && d.ValueKind == JsonValueKind.True)
                    {
                        var saved = TryExtractBase64Media(pollBody, prompt, modelInfo.Id, "video", ".mp4");
                        return saved ?? new GeminiChatMessage
                        {
                            Role = "model",
                            Mode = mode.ToString(),
                            ModelUsed = modelInfo.Id,
                            Text = $"Video operation completed on {modelInfo.Id}. Response:\n{pollBody}"
                        };
                    }
                }
            }
            else if (modelInfo.SupportedMethods.Contains("generateContent"))
            {
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{modelInfo.Id}:generateContent";
                var payload = new { contents = new[] { new { role = "user", parts = new[] { new { text = prompt } } } } };
                using var req = BuildAuthedJsonRequest(url, payload, auth);
                using var resp = await http.SendAsync(req, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                {
                    if ((int)resp.StatusCode == 429)
                        return BuildMediaQuotaMessage(mode, modelInfo.Id, body);
                    throw new HttpRequestException($"Video generation failed ({(int)resp.StatusCode}): {ExtractError(body)}");
                }
                return SaveGeneratedMediaFromGenerateContent(body, prompt, modelInfo.Id, "video", ".mp4");
            }
        }

        if (wantCategory == "music")
        {
            var method = modelInfo.SupportedMethods.Contains("generateContent") ? "generateContent" : "predict";
            var url = $"https://generativelanguage.googleapis.com/v1beta/models/{modelInfo.Id}:{method}";
            object payload = method == "generateContent"
                ? new { contents = new[] { new { role = "user", parts = new[] { new { text = prompt } } } } }
                : new { instances = new[] { new { prompt } } };
            using var req = BuildAuthedJsonRequest(url, payload, auth);
            using var resp = await http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                if ((int)resp.StatusCode == 429)
                    return BuildMediaQuotaMessage(mode, modelInfo.Id, body);
                throw new HttpRequestException($"Music generation failed ({(int)resp.StatusCode}): {ExtractError(body)}");
            }

            return method == "generateContent"
                ? SaveGeneratedMediaFromGenerateContent(body, prompt, modelInfo.Id, "music", ".wav")
                : SaveGeneratedMediaFromPredict(body, prompt, modelInfo.Id, "music", ".wav");
        }

        return new GeminiChatMessage
        {
            Role = "model",
            Mode = mode.ToString(),
            ModelUsed = modelInfo.Id,
            Text = $"Model {modelInfo.Id} does not expose a compatible REST generation method ({string.Join(", ", modelInfo.SupportedMethods)})."
        };
    }

    public async Task<string> TranscribeAudioAsync(string wavPath, CancellationToken ct = default)
    {
        var auth = _host.Gemini.GetAuthHeaderOrKey()
            ?? throw new InvalidOperationException("Gemini is not configured.");
        if (AvailableModels.Count == 0)
        {
            try { await FetchAvailableModelsAsync(ct); } catch { }
        }
        var model = ResolveChatModel(null);
        if (string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException("No chat model available on this API key.");

        var bytes = await File.ReadAllBytesAsync(wavPath, ct);
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";
        var payload = new
        {
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new object[]
                    {
                        new { inline_data = new { mime_type = "audio/wav", data = Convert.ToBase64String(bytes) } },
                        new { text = "Transcribe this voice recording accurately (keep English/Hinglish/Hindi words as spoken). Return ONLY the transcript text." }
                    }
                }
            }
        };
        using var http = _httpFactory();
        using var req = BuildAuthedJsonRequest(url, payload, auth);
        using var resp = await http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Voice transcription failed ({(int)resp.StatusCode}): {ExtractError(body)}");

        using var doc = JsonDocument.Parse(body);
        RecordUsage(doc.RootElement);
        return ExtractText(doc.RootElement).Trim();
    }

    private static GeminiChatMessage BuildMediaQuotaMessage(GeminiChatMode mode, string modelId, string body) =>
        new()
        {
            Role = "model",
            Mode = mode.ToString(),
            ModelUsed = modelId,
            Text = $"⚠️ Google API Quota / Free-Tier Limit (429) for `{modelId}`:\n{ExtractError(body)}\n\n" +
                   "Note: `/v1beta/models` me ye model available hai, lekin is API key ke current free tier par media generation quota `0` set hai. " +
                   "Google AI Studio me billing/higher tier enable karne par image/video/music generation directly chalega."
        };

    private GeminiModelInfo? PickMediaModel(string category, string? preferredId)
    {
        if (!string.IsNullOrWhiteSpace(preferredId))
        {
            var exact = AvailableModels.FirstOrDefault(m => m.Id.Equals(preferredId, StringComparison.OrdinalIgnoreCase) && m.Category == category);
            if (exact != null) return exact;
        }
        return AvailableModels.FirstOrDefault(m => m.Category == category);
    }

    private static GeminiModelInfo? PickPreferredChatModel(IReadOnlyList<GeminiModelInfo> list)
    {
        foreach (var pref in PreferredFlashOrder)
        {
            var found = list.FirstOrDefault(m => m.Id.Equals(pref, StringComparison.OrdinalIgnoreCase) && m.Category == "chat");
            if (found != null) return found;
        }
        return list.FirstOrDefault(m => m.Category == "chat");
    }

    private List<string> ResolveChatCandidates(string? overrideId)
    {
        var result = new List<string>();
        var primary = ResolveChatModel(overrideId);
        if (!string.IsNullOrWhiteSpace(primary))
            result.Add(primary);

        foreach (var pref in PreferredFlashOrder)
        {
            if (AvailableModels.Any(m => m.Id.Equals(pref, StringComparison.OrdinalIgnoreCase) && m.Category == "chat") &&
                !result.Contains(pref, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(pref);
            }
        }
        foreach (var m in AvailableModels)
        {
            if (m.Category == "chat" && !result.Contains(m.Id, StringComparer.OrdinalIgnoreCase))
                result.Add(m.Id);
        }
        return result.Take(4).ToList();
    }

    private string ResolveChatModel(string? overrideId)
    {
        if (!string.IsNullOrWhiteSpace(overrideId)) return overrideId.Trim();
        var configured = _host.Settings.Gemini.Model?.Trim() ?? "";
        if (AvailableModels.Count > 0)
        {
            var match = AvailableModels.FirstOrDefault(m => m.Id.Equals(configured, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match.Id;
            return AvailableModels.FirstOrDefault(m => m.Category == "chat")?.Id ?? AvailableModels[0].Id;
        }
        return configured;
    }

    private GeminiChatMessage SaveGeneratedMediaFromGenerateContent(string body, string prompt, string modelId, string kind, string defaultExt)
    {
        var saved = TryExtractBase64Media(body, prompt, modelId, kind, defaultExt);
        if (saved != null) return saved;
        using var doc = JsonDocument.Parse(body);
        RecordUsage(doc.RootElement);
        return new GeminiChatMessage
        {
            Role = "model",
            Mode = kind,
            ModelUsed = modelId,
            Text = ExtractText(doc.RootElement)
        };
    }

    private GeminiChatMessage SaveGeneratedMediaFromPredict(string body, string prompt, string modelId, string kind, string defaultExt)
    {
        var saved = TryExtractBase64Media(body, prompt, modelId, kind, defaultExt);
        return saved ?? new GeminiChatMessage
        {
            Role = "model",
            Mode = kind,
            ModelUsed = modelId,
            Text = "Model responded without inline media bytes:\n" + body
        };
    }

    private GeminiChatMessage? TryExtractBase64Media(string json, string prompt, string modelId, string kind, string defaultExt)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (FindBase64Data(doc.RootElement, out var mime, out var b64))
            {
                var bytes = Convert.FromBase64String(b64);
                var ext = mime switch
                {
                    "image/jpeg" => ".jpg",
                    "image/webp" => ".webp",
                    "image/png" => ".png",
                    "video/mp4" => ".mp4",
                    "audio/wav" => ".wav",
                    "audio/mpeg" => ".mp3",
                    _ => defaultExt
                };
                var id = Guid.NewGuid().ToString("N")[..10];
                var file = Path.Combine(LibraryDirectory, $"{kind}_{id}{ext}");
                File.WriteAllBytes(file, bytes);

                var item = new GeminiLibraryItem
                {
                    Id = id,
                    Kind = kind,
                    Title = prompt.Length > 48 ? prompt[..48] + "…" : prompt,
                    FilePath = file,
                    MimeType = mime ?? "application/octet-stream",
                    Prompt = prompt,
                    Model = modelId
                };
                _host.GeminiStore.SaveLibraryItem(item);
                _host.Settings.Gemini.TotalMediaGenerated++;
                _host.Settings.Gemini.TotalRequests++;
                _host.Settings.Gemini.LastUsedAt = DateTimeOffset.UtcNow;
                _host.SaveSettings();

                return new GeminiChatMessage
                {
                    Role = "model",
                    Mode = kind,
                    ModelUsed = modelId,
                    Text = $"Generated {kind} saved to Library: {Path.GetFileName(file)}",
                    GeneratedMediaPath = file,
                    GeneratedMediaKind = kind
                };
            }
        }
        catch { }
        return null;
    }

    private static bool FindBase64Data(JsonElement el, out string? mimeType, out string base64)
    {
        mimeType = null;
        base64 = "";
        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("inlineData", out var idata) || el.TryGetProperty("inline_data", out idata))
            {
                if (idata.TryGetProperty("data", out var d) && d.GetString() is { Length: > 32 } b)
                {
                    mimeType = idata.TryGetProperty("mimeType", out var mt) ? mt.GetString()
                        : (idata.TryGetProperty("mime_type", out var mt2) ? mt2.GetString() : null);
                    base64 = b;
                    return true;
                }
            }
            if (el.TryGetProperty("bytesBase64Encoded", out var b64El) && b64El.GetString() is { Length: > 32 } b2)
            {
                mimeType = el.TryGetProperty("mimeType", out var mt) ? mt.GetString() : null;
                base64 = b2;
                return true;
            }
            foreach (var prop in el.EnumerateObject())
                if (FindBase64Data(prop.Value, out mimeType, out base64)) return true;
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                if (FindBase64Data(item, out mimeType, out base64)) return true;
        }
        return false;
    }

    private async Task<List<object>> BuildContentsHistoryAsync(GeminiChatThread thread, CancellationToken ct)
    {
        var list = new List<object>();
        foreach (var msg in thread.Messages.TakeLast(20))
        {
            var parts = await BuildAttachmentPartsAsync(msg.Attachments, ct);
            if (!string.IsNullOrWhiteSpace(msg.Text))
                parts.Add(new { text = msg.Text });
            if (parts.Count > 0)
                list.Add(new { role = msg.Role == "model" ? "model" : "user", parts });
        }
        return list;
    }

    private static async Task<List<object>> BuildAttachmentPartsAsync(IReadOnlyList<ChatAttachment> attachments, CancellationToken ct)
    {
        var parts = new List<object>();
        foreach (var att in attachments)
        {
            if (att.Kind == "note")
            {
                parts.Add(new { text = $"[Attached Note: {att.Name}]\n{att.PathOrValue}\n" });
                continue;
            }
            if (att.Kind == "location")
            {
                parts.Add(new { text = $"[User Location Context: {att.PathOrValue}]\n" });
                continue;
            }
            if (!File.Exists(att.PathOrValue)) continue;

            var fi = new FileInfo(att.PathOrValue);
            var mime = att.MimeType ?? GeminiService.GetMimeType(att.PathOrValue);
            if (GeminiService.IsTextMimeType(mime))
            {
                const int maxText = 120 * 1024;
                using var stream = new FileStream(att.PathOrValue, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                var buf = new char[maxText];
                var read = await reader.ReadBlockAsync(buf, 0, buf.Length);
                parts.Add(new { text = $"[File: {fi.Name}]\n{new string(buf, 0, read)}\n" });
            }
            else if (fi.Length <= 12 * 1024 * 1024)
            {
                var bytes = await File.ReadAllBytesAsync(att.PathOrValue, ct);
                parts.Add(new { inline_data = new { mime_type = mime, data = Convert.ToBase64String(bytes) } });
            }
        }
        return parts;
    }

    private string BuildSystemInstruction(GeminiChatThread thread, GeminiChatMode mode)
    {
        var sb = new StringBuilder();
        var g = _host.Settings.Gemini;
        sb.AppendLine($"You are {g.ActiveAvatarName} inside Cloud-SSD.");

        var activeGem = !string.IsNullOrWhiteSpace(thread.GemId)
            ? _host.GeminiStore.ListGems().FirstOrDefault(x => x.Id == thread.GemId)
            : (!string.IsNullOrWhiteSpace(g.ActiveGemId) ? _host.GeminiStore.ListGems().FirstOrDefault(x => x.Id == g.ActiveGemId) : null);
        if (activeGem != null)
        {
            sb.AppendLine($"Active Gem '{activeGem.Name}': {activeGem.Instructions}");
            if (!string.IsNullOrWhiteSpace(activeGem.CloudFolder))
                sb.AppendLine($"Preferred Cloud Folder: {activeGem.CloudFolder}");
        }

        if (g.PersonalIntelligenceEnabled && !string.IsNullOrWhiteSpace(g.PersonalIntelligence))
            sb.AppendLine($"Personal Intelligence / Memory: {g.PersonalIntelligence}");

        if (!string.IsNullOrWhiteSpace(g.LocationContext))
            sb.AppendLine($"User Location Context: {g.LocationContext}");

        sb.AppendLine(mode switch
        {
            GeminiChatMode.Canvas => "Canvas Mode: Provide a clear explanation plus the complete document/code/HTML inside <canvas>...</canvas> tags so the user can edit it live in the Canvas pane.",
            GeminiChatMode.DeepResearch => "Deep Research Mode: Produce a thorough, structured multi-section research report with Executive Summary, Key Findings, Technical Breakdown, and Recommendations.",
            GeminiChatMode.Student => "Student / Guided Learning Mode: Teach step-by-step clearly, check understanding with short guiding questions, and give simple examples.",
            _ => "Be concise, accurate, and helpful. When asked about the user's Cloud-SSD drives, files, quota, or share links, use the provided Cloud Control tools rather than guessing."
        });
        return sb.ToString();
    }

    private object BuildGeneratePayload(List<object> contents, string systemText, bool useCloudTools, bool useSearch)
    {
        var tools = new List<object>();
        if (useCloudTools) tools.Add(new { functionDeclarations = CloudControlTools.FunctionDeclarations });
        if (useSearch) tools.Add(new { google_search = new { } });

        var genCfg = new
        {
            temperature = _host.Settings.Gemini.Temperature,
            maxOutputTokens = _host.Settings.Gemini.MaxOutputTokens
        };

        if (tools.Count > 0)
        {
            return new
            {
                systemInstruction = new { parts = new[] { new { text = systemText } } },
                contents,
                tools,
                generationConfig = genCfg
            };
        }
        return new
        {
            systemInstruction = new { parts = new[] { new { text = systemText } } },
            contents,
            generationConfig = genCfg
        };
    }

    private void RecordUsage(JsonElement root)
    {
        var g = _host.Settings.Gemini;
        g.TotalRequests++;
        g.LastUsedAt = DateTimeOffset.UtcNow;
        if (root.TryGetProperty("usageMetadata", out var u))
        {
            if (u.TryGetProperty("promptTokenCount", out var pt) && pt.ValueKind == JsonValueKind.Number)
                g.TotalPromptTokens += pt.GetInt64();
            if (u.TryGetProperty("candidatesTokenCount", out var ot) && ot.ValueKind == JsonValueKind.Number)
                g.TotalOutputTokens += ot.GetInt64();
        }
        _host.SaveSettings();
    }

    private static void CollectSources(JsonElement root, List<string> sources)
    {
        if (!root.TryGetProperty("candidates", out var cands) || cands.GetArrayLength() == 0) return;
        if (!cands[0].TryGetProperty("groundingMetadata", out var gm)) return;
        if (!gm.TryGetProperty("groundingChunks", out var chunks) || chunks.ValueKind != JsonValueKind.Array) return;
        foreach (var ch in chunks.EnumerateArray())
        {
            if (ch.TryGetProperty("web", out var web))
            {
                var title = web.TryGetProperty("title", out var t) ? t.GetString() : null;
                var uri = web.TryGetProperty("uri", out var u) ? u.GetString() : null;
                if (!string.IsNullOrWhiteSpace(uri))
                    sources.Add(string.IsNullOrWhiteSpace(title) ? uri : $"{title} — {uri}");
            }
        }
    }

    private static string ExtractCanvasOrFull(string text)
    {
        var s = text.IndexOf("<canvas>", StringComparison.OrdinalIgnoreCase);
        var e = text.IndexOf("</canvas>", StringComparison.OrdinalIgnoreCase);
        if (s >= 0 && e > s)
            return text[(s + 8)..e].Trim();
        return text;
    }

    private static HttpRequestMessage BuildAuthedRequest(HttpMethod method, string url, (bool IsBearer, string Value) auth)
    {
        if (!auth.IsBearer)
        {
            var sep = url.Contains('?') ? "&" : "?";
            url += $"{sep}key={Uri.EscapeDataString(auth.Value)}";
        }
        var req = new HttpRequestMessage(method, url)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        if (auth.IsBearer)
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.Value);
        return req;
    }

    private static HttpRequestMessage BuildAuthedJsonRequest(string url, object payload, (bool IsBearer, string Value) auth)
    {
        var req = BuildAuthedRequest(HttpMethod.Post, url, auth);
        req.Content = JsonContent.Create(payload);
        return req;
    }

    private static string ExtractText(JsonElement root)
    {
        if (root.TryGetProperty("candidates", out var cands) && cands.GetArrayLength() > 0 &&
            cands[0].TryGetProperty("content", out var content) &&
            content.TryGetProperty("parts", out var parts))
        {
            var sb = new StringBuilder();
            foreach (var p in parts.EnumerateArray())
                if (p.TryGetProperty("text", out var t)) sb.Append(t.GetString());
            return sb.ToString();
        }
        return "";
    }

    private static string ExtractError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.TryGetProperty("message", out var msg))
                return msg.GetString() ?? json;
        }
        catch { }
        return json;
    }
}
