using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CloudSSD.App;
using CloudSSD.App.Gemini;
using CloudSSD.Core;
using CloudSSD.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace CloudSSD.Desktop.ViewModels;

public sealed record ChatSourceLink(string Title, string Url);

/// <summary>One message as the chat list shows it.</summary>
public sealed class ChatMessageItem
{
    public string Id { get; init; } = "";
    public bool IsUser { get; init; }
    public string SenderLabel { get; init; } = "";
    public string Text { get; init; } = "";
    public string? Meta { get; init; }
    public string? ToolBadge { get; init; }
    /// <summary>How the reply came about when that matters: another model answered, the answer was cut off…</summary>
    public string? Note { get; init; }
    public IReadOnlyList<ChatSourceLink> Sources { get; init; } = [];
    public bool HasSources => Sources.Count > 0;
    public string? MediaPath { get; init; }
    /// <summary>The generated file when it is a picture (shown in the chat), otherwise null.</summary>
    public string? ImagePath { get; init; }
    public bool HasMediaFile { get; init; }
    public string? CanvasContent { get; init; }
    public bool HasCanvas => !string.IsNullOrWhiteSpace(CanvasContent);
}

/// <summary>
/// Gemini App-style Chat Workspace ViewModel:
/// - Conditional tab shown only when a Gemini API key or Cloud OAuth is configured.
/// - Live /v1beta/models selector (zero hardcoded models).
/// - Left drawer: New Chat, Library (My Stuff), Scheduled Tasks, More (Custom Video, Student, New Note), Chat History,
///   Settings sub-views (Usage &amp; Limits, Personal Intelligence, Avatar, Task Settings, Gem Manager, Voice, Cloud Control).
/// - Bottom composer: + menu (Photos, Camera, Avatar, File, Drive, Notebook, Map/Location), mode chips, Mic, Canvas split.
/// </summary>
public sealed partial class GeminiChatViewModel : PageViewModel
{
    private readonly VoiceAndCameraService _voice = new();
    private GeminiChatThread _activeThread = new();
    private CancellationTokenSource? _sendCts;
    private string? _sendingThreadId;

    public GeminiChatViewModel(AppHost host) : base(host, "Gemini Chat", "\uE8BD")
    {
        Host.GeminiScheduler.TaskCompleted += (_, _) =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => RefreshAllCollections());
        };
    }

    public ObservableCollection<GeminiModelInfo> Models { get; } = new();
    public ObservableCollection<ChatMessageItem> Messages { get; } = new();
    public ObservableCollection<ChatAttachment> PendingAttachments { get; } = new();
    public ObservableCollection<GeminiChatThread> Threads { get; } = new();
    public ObservableCollection<GeminiLibraryItem> LibraryItems { get; } = new();
    public ObservableCollection<GeminiScheduledTask> ScheduledTasks { get; } = new();
    public ObservableCollection<GeminiGem> Gems { get; } = new();
    public ObservableCollection<GeminiNote> Notes { get; } = new();
    public ObservableCollection<string> CloudControlToolsList { get; } = new()
    {
        "get_cloud_status — Check mounted Z:/Y: drives, accounts & background storage engine",
        "list_cloud_folder — Browse folders inside Z: / Y: Cloud Drives",
        "search_cloud_files — Search files across connected cloud drives",
        "get_storage_and_cache_stats — Inspect SSD cache budget, disk free space & routing",
        "create_share_link — Generate temporary Web Viewer & download link",
        "create_cloud_note — Save notes directly to your Gemini Notebook",
        "remember_about_user — Keep a lasting fact about you in Personal Intelligence (only while it is on)"
    };

    [ObservableProperty] private GeminiModelInfo? _selectedModel;
    [ObservableProperty] private string _modelsStatusText = "Loading models from Google API...";
    [ObservableProperty] private string _promptText = "";
    [ObservableProperty] private GeminiChatMode _activeMode = GeminiChatMode.Normal;
    [ObservableProperty] private string _activeModeLabel = "Chat";
    [ObservableProperty] private bool _isSending;
    /// <summary>The answer while it is being written, and one line about what is happening right now.</summary>
    [ObservableProperty] private string _liveText = "";
    [ObservableProperty] private string _liveStatus = "";
    /// <summary>True while an answer is on its way for the chat that is on screen.</summary>
    public bool ShowLive => IsSending && _sendingThreadId == _activeThread.Id;
    [ObservableProperty] private bool _isEmptyChat = true;
    [ObservableProperty] private bool _isDrawerOpen = true;
    [ObservableProperty] private bool _isMoreMenuOpen;
    [ObservableProperty] private bool _isPlusMenuOpen;
    [ObservableProperty] private bool _isCanvasOpen;
    [ObservableProperty] private string _canvasText = "";
    [ObservableProperty] private bool _isRecordingMic;
    [ObservableProperty] private string _greetingText = "Where should we start?";

    /// <summary>chat | library | tasks | notes | gems | usage | personal | avatar | voice | cloudcontrol</summary>
    [ObservableProperty] private string _activeSubView = "chat";

    // Settings / Sub-View fields
    [ObservableProperty] private string _personalIntelligenceInput = "";
    [ObservableProperty] private bool _personalIntelligenceEnabled = true;
    [ObservableProperty] private bool _cloudControlEnabled = true;
    [ObservableProperty] private bool _voiceReadAloud;
    [ObservableProperty] private string _avatarNameInput = "Gemini";
    [ObservableProperty] private string _avatarEmojiInput = "✨";
    [ObservableProperty] private string _locationInput = "";
    [ObservableProperty] private string _usageSummaryText = "";
    [ObservableProperty] private string _cloudDrivesLiveSummary = "";

    // New Note fields
    [ObservableProperty] private string _noteTitleInput = "";
    [ObservableProperty] private string _noteContentInput = "";

    // New Gem fields
    [ObservableProperty] private string _gemNameInput = "";
    [ObservableProperty] private string _gemEmojiInput = "💎";
    [ObservableProperty] private string _gemInstructionsInput = "";
    [ObservableProperty] private string _gemFolderInput = "";
    [ObservableProperty] private string _activeGemLabel = "Default Gemini";

    // New Scheduled Task fields
    [ObservableProperty] private string _taskTitleInput = "";
    [ObservableProperty] private string _taskPromptInput = "";
    [ObservableProperty] private string _taskIntervalMinutes = "60";

    public override void OnShown()
    {
        var g = Host.Settings.Gemini;
        PersonalIntelligenceInput = g.PersonalIntelligence ?? "";
        PersonalIntelligenceEnabled = g.PersonalIntelligenceEnabled;
        CloudControlEnabled = g.CloudControlEnabled;
        VoiceReadAloud = g.VoiceReadAloud;
        AvatarNameInput = g.ActiveAvatarName;
        AvatarEmojiInput = g.ActiveAvatarEmoji;
        LocationInput = g.LocationContext ?? "";
        GreetingText = $"Hi! {g.ActiveAvatarEmoji} Where should we start?";

        RefreshAllCollections();
        if (Threads.Count > 0 && _activeThread.Messages.Count == 0 && string.IsNullOrEmpty(PromptText))
            LoadThread(Threads[0]);
        else
            RenderActiveThread();

        if (Models.Count == 0)
            _ = RefreshModelsAsync();
    }

    private void RefreshAllCollections()
    {
        Threads.ReplaceWith(Host.GeminiStore.ListThreads());
        LibraryItems.ReplaceWith(Host.GeminiStore.ListLibrary());
        ScheduledTasks.ReplaceWith(Host.GeminiStore.ListTasks());
        Gems.ReplaceWith(Host.GeminiStore.ListGems());
        Notes.ReplaceWith(Host.GeminiStore.ListNotes());
        // The assistant can add to the memory (remember_about_user): show that, unless the user is typing in the box.
        if (ActiveSubView is not ("personal" or "avatar" or "voice"))
            PersonalIntelligenceInput = Host.Settings.Gemini.PersonalIntelligence ?? "";
        UpdateUsageAndCloudSummary();
        UpdateActiveGemLabel();
    }

    private void UpdateActiveGemLabel()
    {
        var gId = _activeThread.GemId ?? Host.Settings.Gemini.ActiveGemId;
        var gem = string.IsNullOrWhiteSpace(gId) ? null : Gems.FirstOrDefault(x => x.Id == gId);
        ActiveGemLabel = gem != null ? $"{gem.Emoji} {gem.Name}" : $"{Host.Settings.Gemini.ActiveAvatarEmoji} {Host.Settings.Gemini.ActiveAvatarName}";
    }

    private void UpdateUsageAndCloudSummary()
    {
        var g = Host.Settings.Gemini;
        var authMode = !string.IsNullOrWhiteSpace(Host.Gemini.GetEffectiveApiKey())
            ? "Google AI Studio API Key"
            : (!string.IsNullOrWhiteSpace(g.CloudOAuthEmail) ? $"Cloud OAuth ({g.CloudOAuthEmail})" : "Environment GEMINI_API_KEY");
        UsageSummaryText =
            $"Auth source: {authMode}\n" +
            $"Total requests: {g.TotalRequests}\n" +
            $"Prompt tokens: {g.TotalPromptTokens:N0}\n" +
            $"Output tokens: {g.TotalOutputTokens:N0}\n" +
            $"Media generated: {g.TotalMediaGenerated}\n" +
            $"Last used: {(g.LastUsedAt.HasValue ? g.LastUsedAt.Value.LocalDateTime.ToString("g") : "Never")}";

        var mounts = Host.Mounts.Sessions.Select(s => $"{s.DriveLetter}: ({s.State})").ToList();
        CloudDrivesLiveSummary = mounts.Count > 0
            ? "Mounted drives: " + string.Join(", ", mounts)
            : "No drives currently mounted (Cloud Control will report current status).";
    }

    partial void OnSelectedModelChanged(GeminiModelInfo? value)
    {
        if (value == null) return;
        Host.Settings.Gemini.Model = value.Id;
        Host.SaveSettings();
    }

    [RelayCommand]
    private async Task RefreshModelsAsync()
    {
        if (!Host.Gemini.IsConfigured) return;
        ModelsStatusText = "Fetching available models from Google (/v1beta/models)...";
        try
        {
            var all = await Host.GeminiChat.FetchAvailableModelsAsync();
            // Only chat models here. Picture, video, music and speech models are used by their own buttons; shown
            // in this list they could be picked for a chat, which they cannot do.
            var list = all.Where(m => m.Category == "chat").ToList();
            Models.ReplaceWith(list);
            var want = Host.Settings.Gemini.Model;
            var suggested = Host.GeminiChat.SuggestChatModel();
            SelectedModel = list.FirstOrDefault(m => m.Id.Equals(want, StringComparison.OrdinalIgnoreCase))
                ?? list.FirstOrDefault(m => m.Id.Equals(suggested, StringComparison.OrdinalIgnoreCase))
                ?? list.FirstOrDefault();
            int Count(string kind) => all.Count(m => m.Category == kind);
            ModelsStatusText = list.Count > 0
                ? $"{list.Count} chat models on your key · image {Count("image")} · video {Count("video")} · music {Count("music")}"
                : "Google listed no chat model for this API key.";
        }
        catch (Exception ex)
        {
            ModelsStatusText = ex.Message;
            Say(ex.Message, "warn");
        }
    }

    [RelayCommand]
    private void ToggleDrawer() => IsDrawerOpen = !IsDrawerOpen;

    [RelayCommand]
    private void ToggleMoreMenu() => IsMoreMenuOpen = !IsMoreMenuOpen;

    [RelayCommand]
    private void TogglePlusMenu() => IsPlusMenuOpen = !IsPlusMenuOpen;

    [RelayCommand]
    private void SwitchSubView(string view)
    {
        ActiveSubView = view;
        if (view is "usage" or "cloudcontrol") UpdateUsageAndCloudSummary();
    }

    [RelayCommand]
    private void NewChat()
    {
        _activeThread = new GeminiChatThread { GemId = Host.Settings.Gemini.ActiveGemId };
        ActiveSubView = "chat";
        PendingAttachments.Clear();
        CanvasText = "";
        IsCanvasOpen = false;
        OnPropertyChanged(nameof(ShowLive));
        RenderActiveThread();
        UpdateActiveGemLabel();
    }

    [RelayCommand]
    private void LoadThread(GeminiChatThread? thread)
    {
        if (thread == null) return;
        // The chat an answer is on its way for stays the one object the answer will be added to.
        if (thread.Id != _activeThread.Id)
            _activeThread = Host.GeminiStore.GetThread(thread.Id) ?? thread;
        OnPropertyChanged(nameof(ShowLive));
        ActiveSubView = "chat";
        if (!string.IsNullOrWhiteSpace(_activeThread.LatestCanvas))
        {
            CanvasText = _activeThread.LatestCanvas;
            IsCanvasOpen = true;
        }
        else
        {
            IsCanvasOpen = false;
        }
        RenderActiveThread();
        UpdateActiveGemLabel();
    }

    [RelayCommand]
    private void DeleteThread(GeminiChatThread? thread)
    {
        if (thread == null) return;
        Host.GeminiStore.DeleteThread(thread.Id);
        if (_activeThread.Id == thread.Id) NewChat();
        RefreshAllCollections();
    }

    [RelayCommand]
    private void SetMode(string modeName)
    {
        if (!Enum.TryParse<GeminiChatMode>(modeName, true, out var parsed)) parsed = GeminiChatMode.Normal;
        ActiveMode = parsed;
        ActiveModeLabel = parsed switch
        {
            GeminiChatMode.CreateImage => "Create Image",
            GeminiChatMode.CreateVideo => "Create Video",
            GeminiChatMode.CreateMusic => "Create Music",
            GeminiChatMode.Canvas => "Canvas",
            GeminiChatMode.DeepResearch => "Deep Research",
            GeminiChatMode.Student => "Student (Guided Learning)",
            _ => "Chat"
        };
        if (parsed == GeminiChatMode.Canvas) IsCanvasOpen = true;
        ActiveSubView = "chat";
        var kind = parsed switch
        {
            GeminiChatMode.CreateImage => "image",
            GeminiChatMode.CreateVideo => "video",
            GeminiChatMode.CreateMusic => "music",
            _ => null
        };
        var known = Host.GeminiChat.AvailableModels;
        if (kind != null && known.Count > 0 && !known.Any(m => m.Category == kind))
            Say($"Your API key lists no {kind} model, so {ActiveModeLabel} cannot work with this key.", "warn");
        else
            Say($"Mode switched to {ActiveModeLabel}.", "info");
    }

    [RelayCommand]
    private void TogglePersonalIntelligenceQuick()
    {
        PersonalIntelligenceEnabled = !PersonalIntelligenceEnabled;
        Host.Settings.Gemini.PersonalIntelligenceEnabled = PersonalIntelligenceEnabled;
        Host.SaveSettings();
        Say($"Personal Intelligence {(PersonalIntelligenceEnabled ? "enabled" : "paused")}.", "info");
    }

    [RelayCommand]
    private void ToggleCanvas() => IsCanvasOpen = !IsCanvasOpen;

    [RelayCommand]
    private void UseStarterPrompt(string text)
    {
        PromptText = text;
        ActiveSubView = "chat";
    }

    // ---- + Menu Attachments ----
    [RelayCommand]
    private void AttachPhotos()
    {
        IsPlusMenuOpen = false;
        var dlg = new OpenFileDialog
        {
            Title = "Select Photo(s) to Attach",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.webp;*.gif",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;
        foreach (var f in dlg.FileNames)
            PendingAttachments.Add(new ChatAttachment("photo", Path.GetFileName(f), f));
    }

    [RelayCommand]
    private void AttachFile()
    {
        IsPlusMenuOpen = false;
        var dlg = new OpenFileDialog { Title = "Select File to Attach", Multiselect = true };
        if (dlg.ShowDialog() != true) return;
        foreach (var f in dlg.FileNames)
            PendingAttachments.Add(new ChatAttachment("file", Path.GetFileName(f), f));
    }

    [RelayCommand]
    private void AttachFromCloudDrive()
    {
        IsPlusMenuOpen = false;
        var firstMount = Host.Mounts.Sessions.FirstOrDefault(s => s.State == MountState.Mounted && Directory.Exists(s.Root))?.Root;
        var dlg = new OpenFileDialog
        {
            Title = "Select File from Cloud-SSD Drive (Z: / Y:)",
            InitialDirectory = firstMount ?? Host.Settings.Hybrid.RootOrDefault,
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;
        foreach (var f in dlg.FileNames)
            PendingAttachments.Add(new ChatAttachment("drive", $"☁️ {Path.GetFileName(f)}", f));
    }

    [RelayCommand]
    private void AttachCamera()
    {
        IsPlusMenuOpen = false;
        var (file, msg, cameraAppOpened) = VoiceAndCameraService.TryCaptureFromCamera();
        if (file != null)
        {
            PendingAttachments.Add(new ChatAttachment("camera", Path.GetFileName(file), file, "image/jpeg"));
            Say(msg, "ok");
            return;
        }
        if (cameraAppOpened)
        {
            // The photo the Camera app saves next is attached by itself.
            var watching = _voice.WatchForNextCameraPhoto(photo => Ui(() =>
            {
                PendingAttachments.Add(new ChatAttachment("camera", Path.GetFileName(photo), photo));
                ActiveSubView = "chat";
                Say($"Photo attached: {Path.GetFileName(photo)}", "ok");
            }));
            Say(watching ? msg : "Windows Camera is open. Take a photo, then add it with + → Photos.", "info");
            return;
        }
        Say(msg, "info");
    }

    [RelayCommand]
    private void AttachNoteFromMenu(GeminiNote? note)
    {
        IsPlusMenuOpen = false;
        if (note == null)
        {
            if (Notes.Count == 0)
            {
                ActiveSubView = "notes";
                Say("Create a note first, then attach it from + → Notebook.", "info");
                return;
            }
            note = Notes[0];
        }
        PendingAttachments.Add(new ChatAttachment("note", $"📓 {note.Title}", note.Content));
        ActiveSubView = "chat";
        Say($"Attached note '{note.Title}'.", "ok");
    }

    [RelayCommand]
    private void AttachLocationContext()
    {
        IsPlusMenuOpen = false;
        if (string.IsNullOrWhiteSpace(LocationInput))
        {
            ActiveSubView = "personal";
            Say("Enter your city/location in Personal Intelligence / Location first.", "info");
            return;
        }
        Host.Settings.Gemini.LocationContext = LocationInput.Trim();
        Host.SaveSettings();
        PendingAttachments.Add(new ChatAttachment("location", $"🗺️ {LocationInput.Trim()}", LocationInput.Trim()));
        Say($"Attached location context: {LocationInput.Trim()}", "ok");
    }

    [RelayCommand]
    private void RemoveAttachment(ChatAttachment? att)
    {
        if (att != null) PendingAttachments.Remove(att);
    }

    // ---- Mic Recording & Transcription ----
    [RelayCommand]
    private async Task ToggleMicAsync()
    {
        if (!IsRecordingMic)
        {
            if (_voice.StartRecording(out var err))
            {
                IsRecordingMic = true;
                Say("Listening... Click Mic again to transcribe.", "info");
            }
            else
            {
                Say(err, "warn");
            }
            return;
        }

        IsRecordingMic = false;
        var wav = _voice.StopRecording();
        if (wav == null)
        {
            Say("No audio captured.", "warn");
            return;
        }
        Say("Transcribing voice with Gemini...", "info");
        try
        {
            var text = await Host.GeminiChat.TranscribeAudioAsync(wav);
            if (!string.IsNullOrWhiteSpace(text))
                PromptText = string.IsNullOrWhiteSpace(PromptText) ? text : $"{PromptText.TrimEnd()} {text}";
            Say("Voice transcribed.", "ok");
        }
        catch (Exception ex)
        {
            Say(ex.Message, "error");
        }
        finally
        {
            try { File.Delete(wav); } catch { }
        }
    }

    // ---- Send Prompt ----
    [RelayCommand]
    private async Task SendPromptAsync()
    {
        var text = (PromptText ?? "").Trim();
        if (IsSending || (string.IsNullOrEmpty(text) && PendingAttachments.Count == 0)) return;
        if (!Host.Gemini.IsConfigured)
        {
            Say("Add your Gemini API key in Settings first.", "warn");
            return;
        }
        var typed = PromptText ?? "";
        if (string.IsNullOrEmpty(text)) text = "Analyze the attached item(s).";

        var atts = PendingAttachments.ToList();
        var thread = _activeThread;
        var mode = ActiveMode;
        var cts = new CancellationTokenSource();
        _sendCts = cts;
        _sendingThreadId = thread.Id;
        LiveText = "";
        LiveStatus = "Sending…";
        IsSending = true;
        OnPropertyChanged(nameof(ShowLive));
        PendingAttachments.Clear();
        PromptText = "";
        ActiveSubView = "chat";
        VoiceAndCameraService.StopSpeaking();

        var hooks = new GeminiTurnHooks
        {
            OnTextDelta = t => Ui(() => { if (_sendCts == cts) LiveText = t; }),
            OnStatus = st => Ui(() => { if (_sendCts == cts) LiveStatus = st; }),
            CanvasText = mode == GeminiChatMode.Canvas ? CanvasText : null
        };

        try
        {
            // The question is in the chat as soon as this call returns its task: show it now, not with the answer.
            var turn = Host.GeminiChat.SendChatTurnAsync(thread, text, atts, mode, SelectedModel?.Id, cts.Token, hooks);
            RenderActiveThread();
            var reply = await turn;

            // The engine replaces a default model this key's plan can never use: the list follows it.
            var nowDefault = Host.Settings.Gemini.Model;
            if (!string.IsNullOrWhiteSpace(nowDefault) && !nowDefault.Equals(SelectedModel?.Id, StringComparison.OrdinalIgnoreCase) &&
                Models.FirstOrDefault(m => m.Id.Equals(nowDefault, StringComparison.OrdinalIgnoreCase)) is { } healed)
                SelectedModel = healed;

            if (!string.IsNullOrWhiteSpace(reply.CanvasContent) && thread == _activeThread)
            {
                CanvasText = reply.CanvasContent;
                IsCanvasOpen = true;
            }
            Say(reply.Note ?? "", reply.Note != null ? "info" : "muted");
            if (Host.Settings.Gemini.VoiceReadAloud && !string.IsNullOrWhiteSpace(reply.Text))
                VoiceAndCameraService.SpeakAsync(reply.Text);
        }
        catch (OperationCanceledException)
        {
            RestoreUnsent(typed, atts);
            Say("Stopped. Your message is back in the box.", "muted");
        }
        catch (Exception ex)
        {
            // Nothing the user wrote is lost: the message and its attachments go back where they were.
            RestoreUnsent(typed, atts);
            Say("Gemini error: " + Diagnostics.Redactor.Redact(ex.Message), "error");
        }
        finally
        {
            if (_sendCts == cts) _sendCts = null;
            cts.Dispose();
            IsSending = false;
            _sendingThreadId = null;
            LiveText = "";
            LiveStatus = "";
            OnPropertyChanged(nameof(ShowLive));
            RefreshAllCollections();
            RenderActiveThread();
        }
    }

    private void RestoreUnsent(string typed, List<ChatAttachment> atts)
    {
        if (string.IsNullOrEmpty(PromptText)) PromptText = typed;
        if (PendingAttachments.Count == 0)
            foreach (var a in atts) PendingAttachments.Add(a);
    }

    /// <summary>Stops the answer that is on its way.</summary>
    [RelayCommand]
    private void StopSending() => _sendCts?.Cancel();

    [RelayCommand]
    private void CopyMessage(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); Say("Copied.", "ok"); }
        catch (System.Runtime.InteropServices.COMException) { Say("The clipboard is busy. Try again.", "warn"); }
    }

    [RelayCommand]
    private void OpenLink(string? url) => Controls.MarkdownText.Open(url);

    // ---- Canvas Actions ----
    [RelayCommand]
    private void CopyCanvas()
    {
        if (string.IsNullOrEmpty(CanvasText)) return;
        try { Clipboard.SetText(CanvasText); Say("Canvas copied to clipboard.", "ok"); } catch { }
    }

    [RelayCommand]
    private void SaveCanvasAsNote()
    {
        if (string.IsNullOrWhiteSpace(CanvasText)) return;
        var note = new GeminiNote { Title = $"Canvas — {_activeThread.Title}", Content = CanvasText };
        Host.GeminiStore.SaveNote(note);
        RefreshAllCollections();
        Say("Canvas saved to Notebook.", "ok");
    }

    [RelayCommand]
    private void SaveCanvasToDrive()
    {
        if (string.IsNullOrWhiteSpace(CanvasText)) return;
        var firstMount = Host.Mounts.Sessions.FirstOrDefault(s => s.State == MountState.Mounted)?.Root;
        var dlg = new SaveFileDialog
        {
            Title = "Save Canvas File",
            InitialDirectory = firstMount ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            FileName = "gemini-canvas.md",
            Filter = "Markdown (*.md)|*.md|Text (*.txt)|*.txt|HTML (*.html)|*.html|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllText(dlg.FileName, CanvasText);
        Host.GeminiStore.SaveLibraryItem(new GeminiLibraryItem
        {
            Kind = "canvas",
            Title = Path.GetFileName(dlg.FileName),
            FilePath = dlg.FileName,
            MimeType = "text/plain",
            Prompt = _activeThread.Title,
            Model = SelectedModel?.Id ?? ""
        });
        RefreshAllCollections();
        Say($"Saved canvas to {dlg.FileName}", "ok");
    }

    [RelayCommand]
    private void OpenCanvasFromMessage(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return;
        CanvasText = content;
        IsCanvasOpen = true;
    }

    [RelayCommand]
    private void OpenMediaFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
    }

    [RelayCommand]
    private void DeleteLibraryItem(GeminiLibraryItem? item)
    {
        if (item == null) return;
        Host.GeminiStore.DeleteLibraryItem(item.Id);
        // Files the app made (in its own library folder) go with the entry; a canvas the user saved somewhere
        // of their own choosing is their file and stays.
        try
        {
            var lib = Path.GetFullPath(Host.GeminiChat.LibraryDirectory) + Path.DirectorySeparatorChar;
            if (!string.IsNullOrWhiteSpace(item.FilePath) &&
                Path.GetFullPath(item.FilePath).StartsWith(lib, StringComparison.OrdinalIgnoreCase) && File.Exists(item.FilePath))
                File.Delete(item.FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        RefreshAllCollections();
        RenderActiveThread();
    }

    // ---- Notes ----
    [RelayCommand]
    private void SaveNewNote()
    {
        if (string.IsNullOrWhiteSpace(NoteContentInput) && string.IsNullOrWhiteSpace(NoteTitleInput)) return;
        var note = new GeminiNote
        {
            Title = string.IsNullOrWhiteSpace(NoteTitleInput) ? "Untitled Note" : NoteTitleInput.Trim(),
            Content = NoteContentInput.Trim()
        };
        Host.GeminiStore.SaveNote(note);
        NoteTitleInput = "";
        NoteContentInput = "";
        RefreshAllCollections();
        Say($"Saved note '{note.Title}'.", "ok");
    }

    [RelayCommand]
    private void DeleteNote(GeminiNote? note)
    {
        if (note == null) return;
        Host.GeminiStore.DeleteNote(note.Id);
        RefreshAllCollections();
    }

    // ---- Gems & Avatar ----
    [RelayCommand]
    private void SaveGem()
    {
        if (string.IsNullOrWhiteSpace(GemNameInput) || string.IsNullOrWhiteSpace(GemInstructionsInput))
        {
            Say("Enter both Gem name and instructions.", "warn");
            return;
        }
        var gem = new GeminiGem
        {
            Name = GemNameInput.Trim(),
            Emoji = string.IsNullOrWhiteSpace(GemEmojiInput) ? "💎" : GemEmojiInput.Trim(),
            Instructions = GemInstructionsInput.Trim(),
            PreferredModel = SelectedModel?.Id,
            CloudFolder = string.IsNullOrWhiteSpace(GemFolderInput) ? null : GemFolderInput.Trim()
        };
        Host.GeminiStore.SaveGem(gem);
        GemNameInput = "";
        GemInstructionsInput = "";
        GemFolderInput = "";
        RefreshAllCollections();
        Say($"Saved Gem '{gem.Name}'.", "ok");
    }

    [RelayCommand]
    private void ActivateGem(GeminiGem? gem)
    {
        Host.Settings.Gemini.ActiveGemId = gem?.Id;
        _activeThread.GemId = gem?.Id;
        Host.SaveSettings();
        if (gem?.PreferredModel is { Length: > 0 } preferred &&
            Models.FirstOrDefault(m => m.Id.Equals(preferred, StringComparison.OrdinalIgnoreCase)) is { } gemModel)
            SelectedModel = gemModel;
        UpdateActiveGemLabel();
        ActiveSubView = "chat";
        Say(gem != null ? $"Activated Gem: {gem.Emoji} {gem.Name}" : "Switched to default Gemini.", "ok");
    }

    [RelayCommand]
    private void DeleteGem(GeminiGem? gem)
    {
        if (gem == null) return;
        if (Host.Settings.Gemini.ActiveGemId == gem.Id) Host.Settings.Gemini.ActiveGemId = null;
        Host.GeminiStore.DeleteGem(gem.Id);
        Host.SaveSettings();
        RefreshAllCollections();
    }

    // ---- Scheduled Tasks ----
    [RelayCommand]
    private void CreateScheduledTask()
    {
        if (string.IsNullOrWhiteSpace(TaskTitleInput) || string.IsNullOrWhiteSpace(TaskPromptInput))
        {
            Say("Enter both task title and prompt.", "warn");
            return;
        }
        if (!int.TryParse(TaskIntervalMinutes, out var mins) || mins < 1) mins = 60;
        var task = new GeminiScheduledTask
        {
            Title = TaskTitleInput.Trim(),
            Prompt = TaskPromptInput.Trim(),
            IntervalMinutes = mins,
            Enabled = true,
            NextRunAt = DateTimeOffset.UtcNow.AddMinutes(mins)
        };
        Host.GeminiStore.SaveTask(task);
        TaskTitleInput = "";
        TaskPromptInput = "";
        RefreshAllCollections();
        Say($"Scheduled '{task.Title}' every {mins} min.", "ok");
    }

    [RelayCommand]
    private async Task RunScheduledTaskNowAsync(GeminiScheduledTask? task)
    {
        if (task == null) return;
        Say($"Running '{task.Title}'...", "info");
        var res = await Host.GeminiScheduler.RunTaskNowAsync(task);
        RefreshAllCollections();
        Say(res.Length > 100 ? res[..100] + "…" : res, "ok");
    }

    [RelayCommand]
    private void ToggleScheduledTask(GeminiScheduledTask? task)
    {
        if (task == null) return;
        task.Enabled = !task.Enabled;
        if (task.Enabled) task.NextRunAt = DateTimeOffset.UtcNow.AddMinutes(Math.Max(1, task.IntervalMinutes));
        Host.GeminiStore.SaveTask(task);
        RefreshAllCollections();
    }

    [RelayCommand]
    private void DeleteScheduledTask(GeminiScheduledTask? task)
    {
        if (task == null) return;
        Host.GeminiStore.DeleteTask(task.Id);
        RefreshAllCollections();
    }

    // ---- Personal Intelligence / Avatar / Voice / Cloud Control Settings ----
    [RelayCommand]
    private void SavePersonalAndControlSettings()
    {
        var g = Host.Settings.Gemini;
        g.PersonalIntelligence = string.IsNullOrWhiteSpace(PersonalIntelligenceInput) ? null : PersonalIntelligenceInput.Trim();
        g.PersonalIntelligenceEnabled = PersonalIntelligenceEnabled;
        g.CloudControlEnabled = CloudControlEnabled;
        g.VoiceReadAloud = VoiceReadAloud;
        g.ActiveAvatarName = string.IsNullOrWhiteSpace(AvatarNameInput) ? "Gemini" : AvatarNameInput.Trim();
        g.ActiveAvatarEmoji = string.IsNullOrWhiteSpace(AvatarEmojiInput) ? "✨" : AvatarEmojiInput.Trim();
        g.LocationContext = string.IsNullOrWhiteSpace(LocationInput) ? null : LocationInput.Trim();
        Host.SaveSettings();
        GreetingText = $"Hi! {g.ActiveAvatarEmoji} Where should we start?";
        UpdateActiveGemLabel();
        Say("Gemini settings saved.", "ok");
    }

    [RelayCommand]
    private void TestVoiceOutput() =>
        VoiceAndCameraService.SpeakAsync($"Hello! I am {AvatarNameInput}, connected to your Cloud-SSD workspace.");

    private void RenderActiveThread()
    {
        var avatar = $"{Host.Settings.Gemini.ActiveAvatarEmoji} {Host.Settings.Gemini.ActiveAvatarName}";
        var rows = _activeThread.Messages.Select(m =>
        {
            var isUser = m.Role == "user";
            var meta = isUser
                ? (m.Attachments.Count > 0 ? string.Join(" · ", m.Attachments.Select(a => a.Name)) : null)
                : string.Join(" · ", new[] { m.ModelUsed, m.Mode, m.CreatedAt.LocalDateTime.ToString("HH:mm") }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var tools = m.ToolActions.Count > 0 ? "⚙ Cloud Control: " + string.Join(", ", m.ToolActions) : null;
            var hasMedia = !string.IsNullOrWhiteSpace(m.GeneratedMediaPath) && File.Exists(m.GeneratedMediaPath);
            return new ChatMessageItem
            {
                Id = m.Id,
                IsUser = isUser,
                SenderLabel = isUser ? "You" : avatar,
                Text = m.Text,
                Meta = meta,
                ToolBadge = tools,
                Note = m.Note,
                Sources = m.Sources.Select(ToSourceLink).ToList(),
                MediaPath = m.GeneratedMediaPath,
                ImagePath = hasMedia && m.GeneratedMediaKind == "image" ? m.GeneratedMediaPath : null,
                HasMediaFile = hasMedia,
                CanvasContent = m.CanvasContent
            };
        }).ToList();

        Messages.ReplaceWith(rows);
        IsEmptyChat = rows.Count == 0 && !ShowLive;
    }

    /// <summary>A search source is stored as "title — address" (or just the address).</summary>
    private static ChatSourceLink ToSourceLink(string source)
    {
        var at = source.LastIndexOf(" — ", StringComparison.Ordinal);
        return at > 0
            ? new ChatSourceLink(source[..at].Trim(), source[(at + 3)..].Trim())
            : new ChatSourceLink(source, source);
    }

    partial void OnIsSendingChanged(bool value) => OnPropertyChanged(nameof(ShowLive));
}
