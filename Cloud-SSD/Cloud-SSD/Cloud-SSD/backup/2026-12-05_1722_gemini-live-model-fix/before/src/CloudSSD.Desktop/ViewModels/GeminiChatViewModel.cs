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

public sealed record ChatMessageItem(
    string Id,
    bool IsUser,
    string SenderLabel,
    string Text,
    string? Meta,
    string? ToolBadge,
    string? SourcesText,
    string? MediaPath,
    bool HasImagePreview,
    bool HasMediaFile,
    string? CanvasContent,
    bool HasCanvas);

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
        "create_cloud_note — Save notes directly to your Gemini Notebook"
    };

    [ObservableProperty] private GeminiModelInfo? _selectedModel;
    [ObservableProperty] private string _modelsStatusText = "Loading models from Google API...";
    [ObservableProperty] private string _promptText = "";
    [ObservableProperty] private GeminiChatMode _activeMode = GeminiChatMode.Normal;
    [ObservableProperty] private string _activeModeLabel = "Chat";
    [ObservableProperty] private bool _isSending;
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
            var list = await Host.GeminiChat.FetchAvailableModelsAsync();
            Models.ReplaceWith(list);
            var want = Host.Settings.Gemini.Model;
            SelectedModel = list.FirstOrDefault(m => m.Id.Equals(want, StringComparison.OrdinalIgnoreCase))
                ?? list.FirstOrDefault(m => m.Category == "chat")
                ?? list.FirstOrDefault();
            ModelsStatusText = list.Count > 0
                ? $"{list.Count} live model(s) loaded for your API key."
                : "No generative models returned for this API key.";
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
        RenderActiveThread();
        UpdateActiveGemLabel();
    }

    [RelayCommand]
    private void LoadThread(GeminiChatThread? thread)
    {
        if (thread == null) return;
        _activeThread = Host.GeminiStore.GetThread(thread.Id) ?? thread;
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
        var (file, msg) = VoiceAndCameraService.TryCaptureFromCamera();
        if (file != null)
            PendingAttachments.Add(new ChatAttachment("camera", Path.GetFileName(file), file, "image/jpeg"));
        Say(msg, file != null ? "ok" : "info");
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
        if (string.IsNullOrEmpty(text)) text = "Analyze the attached item(s).";

        IsSending = true;
        var atts = PendingAttachments.ToList();
        PendingAttachments.Clear();
        PromptText = "";
        ActiveSubView = "chat";

        try
        {
            var reply = await Host.GeminiChat.SendChatTurnAsync(_activeThread, text, atts, ActiveMode, SelectedModel?.Id);
            if (!string.IsNullOrWhiteSpace(reply.CanvasContent))
            {
                CanvasText = reply.CanvasContent;
                IsCanvasOpen = true;
            }
            RefreshAllCollections();
            RenderActiveThread();
            if (Host.Settings.Gemini.VoiceReadAloud && !string.IsNullOrWhiteSpace(reply.Text))
                VoiceAndCameraService.SpeakAsync(reply.Text);
        }
        catch (Exception ex)
        {
            Say("Gemini error: " + ex.Message, "error");
        }
        finally
        {
            IsSending = false;
        }
    }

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
        RefreshAllCollections();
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
            var sources = m.Sources.Count > 0 ? "Sources:\n" + string.Join("\n", m.Sources) : null;
            var hasMedia = !string.IsNullOrWhiteSpace(m.GeneratedMediaPath) && File.Exists(m.GeneratedMediaPath);
            var hasImg = hasMedia && m.GeneratedMediaKind == "image";
            return new ChatMessageItem(
                m.Id,
                isUser,
                isUser ? "You" : avatar,
                m.Text,
                meta,
                tools,
                sources,
                m.GeneratedMediaPath,
                hasImg,
                hasMedia,
                m.CanvasContent,
                !string.IsNullOrWhiteSpace(m.CanvasContent));
        }).ToList();

        Messages.ReplaceWith(rows);
        IsEmptyChat = rows.Count == 0;
    }
}
