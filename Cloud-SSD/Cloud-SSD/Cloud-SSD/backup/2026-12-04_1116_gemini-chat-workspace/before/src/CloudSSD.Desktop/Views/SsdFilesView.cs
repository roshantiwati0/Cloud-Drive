using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CloudSSD.App;
using CloudSSD.Core;
using CloudSSD.Desktop.ViewModels;
using Microsoft.Win32;

namespace CloudSSD.Desktop.Views;

/// <summary>
/// Full 9Drive Workspace All-Files view: List/Grid toggle, xs/sm/md/lg scale pills, custom colored/icon folders,
/// drag-and-drop move, Cut/Paste folders, multi-file Drag-and-Drop upload, right-click File/Folder/Empty menus,
/// inline Copy Share Link, Starred/Archive toggles, slide-over File Details drawer, and In-App Preview modal.
/// </summary>
public sealed class SsdFilesView : UserControl
{
    private sealed record Entry(string Name, string Path, bool IsDir, long Size, DateTime Modified);

    private static readonly (string Key, string Name, string Icon, string[] Ext)[] Kinds =
    [
        ("photos", "Photos", "\uEB9F", [".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp", ".heic", ".svg"]),
        ("videos", "Videos", "\uE714", [".mp4", ".mkv", ".webm", ".avi", ".mov", ".m4v", ".3gp"]),
        ("audio", "Audio", "\uEC4F", [".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".opus"]),
        ("docs", "Documents", "\uE8A5", [".pdf", ".doc", ".docx", ".txt", ".xls", ".xlsx", ".ppt", ".pptx", ".csv", ".md"]),
        ("apps", "Apps and archives", "\uE7B8", [".apk", ".exe", ".msi", ".zip", ".rar", ".7z", ".tar", ".gz", ".iso"]),
    ];

    private const int MaxRows = 3000, MaxKindRows = 1000, KindDepth = 6;
    private static readonly TimeSpan KindTime = TimeSpan.FromSeconds(20);

    private readonly AppHost _host;
    private readonly TextBlock _status, _details, _cutText;
    private readonly Border _detailsBox, _cutBanner, _drawerPanel;
    private readonly StackPanel _drawerBody = new();
    private readonly WrapPanel _crumbs;
    private readonly ListBox _list, _side;
    private readonly ScrollViewer _gridScroll;
    private readonly WrapPanel _gridFolders = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly WrapPanel _gridFiles = new();
    private readonly Button _up, _upload, _send, _open, _preview, _newFolder, _rename, _move, _star, _archive, _zip, _delete, _show, _gemini, _share, _viewGridBtn, _viewListBtn;
    private readonly Dictionary<string, RadioButton> _scaleButtons = new();
    private readonly TextBox _searchBox;
    private readonly ComboBox _kindFilter;
    private readonly Border _taskBox;
    private readonly TextBlock _taskTitle, _taskInfo;
    private readonly ProgressBar _taskBar;
    private readonly Button _taskCancel;

    private TransferTask? _task;
    private string? _root;
    private string? _path;
    private string? _kind;
    private int _seq;
    private bool _started, _syncingSide, _lastShowFolder, _gridMode = true, _drawerOpen;
    private string _sizeScale = "md";
    private long? _minBytesFilter, _maxBytesFilter;
    private Entry? _cutFolder;
    private Entry? _drawerEntry;
    private Point _dragStart;
    private List<Entry> _allEntries = [];
    private List<Entry> _renderedEntries = [];
    private readonly HashSet<string> _gridSelected = new(StringComparer.OrdinalIgnoreCase);

    private static string T(string s) => LocalizationManager.T(s);
    private static string L(string f, params object[] a) => string.Format(T(f), a);

    public SsdFilesView(AppHost host)
    {
        _host = host;
        var icons = Application.Current?.TryFindResource("IconFont") as FontFamily;
        var root = new DockPanel();

        // Status line
        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        if (Application.Current?.TryFindResource("Caption") is Style cap) _status.Style = cap;
        DockPanel.SetDock(_status, Dock.Top);
        root.Children.Add(_status);

        // Transfer progress box (bottom)
        _taskTitle = new TextBlock { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _taskTitle.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        _taskInfo = new TextBlock { FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _taskInfo.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        _taskBar = new ProgressBar { Height = 6, Maximum = 1, Margin = new Thickness(0, 8, 0, 0) };
        _taskCancel = Tool(T("Cancel"));
        _taskCancel.Margin = new Thickness(8, 0, 0, 0);
        _taskCancel.VerticalAlignment = VerticalAlignment.Center;
        _taskCancel.Click += (_, _) => { if (_task != null) _host.MobileBridge.Tasks.Cancel(_task.Id); };
        var taskRow = new DockPanel();
        DockPanel.SetDock(_taskCancel, Dock.Right);
        taskRow.Children.Add(_taskCancel);
        var taskText = new StackPanel();
        taskText.Children.Add(_taskTitle);
        taskText.Children.Add(_taskInfo);
        taskText.Children.Add(_taskBar);
        taskRow.Children.Add(taskText);
        _taskBox = new Border { Child = taskRow, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
        if (Application.Current?.TryFindResource("Card") is Style card) _taskBox.Style = card;
        _taskBox.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(_taskBox, Dock.Bottom);
        root.Children.Add(_taskBox);

        // Selection footer bar
        _details = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        _details.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        _detailsBox = new Border
        {
            Child = _details, Visibility = Visibility.Collapsed,
            Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 8, 0, 0),
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1)
        };
        _detailsBox.SetResourceReference(BackgroundProperty, "Surface");
        _detailsBox.SetResourceReference(BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(_detailsBox, Dock.Bottom);
        root.Children.Add(_detailsBox);

        // Left: Connected cloud drives & file kind filters
        _side = new ListBox { Width = 205, Margin = new Thickness(0, 0, 14, 0), BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        if (Application.Current?.TryFindResource("NavItem") is Style nav) _side.ItemContainerStyle = nav;
        ScrollViewer.SetHorizontalScrollBarVisibility(_side, ScrollBarVisibility.Disabled);
        _side.SelectionChanged += (_, _) =>
        {
            if (_syncingSide || _side.SelectedItem is not ListBoxItem item) return;
            if (item.Tag is string tag && tag.StartsWith("kind:", StringComparison.Ordinal)) LoadKind(tag[5..]);
            else if (item.Tag is string drive) { _root = drive; Load(drive); }
        };
        DockPanel.SetDock(_side, Dock.Left);
        root.Children.Add(_side);

        // Breadcrumbs + Scale switcher + Grid/List view toggle
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var viewSwitches = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var scaleWrap = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 0) };
        foreach (var sc in new[] { "xs", "sm", "md", "lg" })
        {
            var scLocal = sc;
            var rb = new RadioButton
            {
                Content = sc.ToUpperInvariant(), GroupName = "cssd-grid-scale", Height = 28, Padding = new Thickness(9, 0, 9, 0),
                IsChecked = sc == _sizeScale, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
            };
            if (Application.Current?.TryFindResource("PillRadio") is Style pr) rb.Style = pr;
            rb.Checked += (_, _) => { _sizeScale = scLocal; if (_gridMode) RenderGrid(_renderedEntries); };
            _scaleButtons[sc] = rb;
            scaleWrap.Children.Add(rb);
        }
        viewSwitches.Children.Add(scaleWrap);

        _viewGridBtn = new Button { Content = "\uE80A", Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0, 0, 4, 0), ToolTip = "Grid View" };
        _viewListBtn = new Button { Content = "\uE8FD", Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0), ToolTip = "List View" };
        if (icons != null) { _viewGridBtn.FontFamily = icons; _viewListBtn.FontFamily = icons; }
        _viewGridBtn.Click += (_, _) => SetViewMode(grid: true);
        _viewListBtn.Click += (_, _) => SetViewMode(grid: false);
        viewSwitches.Children.Add(_viewGridBtn);
        viewSwitches.Children.Add(_viewListBtn);
        DockPanel.SetDock(viewSwitches, Dock.Right);
        bar.Children.Add(viewSwitches);

        _up = new Button { Content = "\uE74A", Padding = new Thickness(10, 4, 10, 4), ToolTip = T("Up") };
        if (icons != null) _up.FontFamily = icons;
        System.Windows.Automation.AutomationProperties.SetName(_up, T("Up"));
        _up.Click += (_, _) => GoUp();
        DockPanel.SetDock(_up, Dock.Left);
        bar.Children.Add(_up);
        _crumbs = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        bar.Children.Add(_crumbs);
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);

        // Search & type filter row
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _kindFilter = new ComboBox { Width = 145, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _kindFilter.Items.Add(new ComboBoxItem { Content = T("All types"), Tag = "" });
        foreach (var k in Kinds) _kindFilter.Items.Add(new ComboBoxItem { Content = T(k.Name), Tag = k.Key });
        _kindFilter.SelectedIndex = 0;
        _kindFilter.SelectionChanged += (_, _) => RenderFiltered();
        DockPanel.SetDock(_kindFilter, Dock.Right);
        searchRow.Children.Add(_kindFilter);

        var clearSearch = Tool(T("Clear"));
        clearSearch.Margin = new Thickness(6, 0, 0, 0);
        clearSearch.Click += (_, _) =>
        {
            _searchBox!.Text = "";
            _kindFilter.SelectedIndex = 0;
            _minBytesFilter = null;
            _maxBytesFilter = null;
            if (_path != null) Load(_path); else RenderFiltered();
        };
        DockPanel.SetDock(clearSearch, Dock.Right);
        searchRow.Children.Add(clearSearch);

        var deepSearch = Tool(T("Deep search"));
        deepSearch.Margin = new Thickness(6, 0, 0, 0);
        deepSearch.Click += (_, _) => RunDeepSearch();
        DockPanel.SetDock(deepSearch, Dock.Right);
        searchRow.Children.Add(deepSearch);

        _searchBox = new TextBox { VerticalContentAlignment = VerticalAlignment.Center, ToolTip = T("Filter current folder as you type, or press Enter for deep subfolder search") };
        _searchBox.TextChanged += (_, _) => RenderFiltered();
        _searchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) RunDeepSearch(); };
        searchRow.Children.Add(_searchBox);
        DockPanel.SetDock(searchRow, Dock.Top);
        root.Children.Add(searchRow);

        // Action toolbar
        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        _upload = Tool("📤 Upload", primary: true);
        _upload.Click += (_, _) => OpenUploadDialog();
        _newFolder = Tool("+ New Folder");
        _newFolder.Click += (_, _) => CreateFolderSelected();
        _send = Tool(T("Send to phone"));
        _send.Click += (_, _) => SendSelected();
        _preview = Tool("👁 Preview");
        _preview.Click += (_, _) => PreviewSelected();
        _open = Tool(T("Open"));
        _open.Click += (_, _) => OpenSelected();
        _star = Tool("★ Star");
        _star.Click += (_, _) => ToggleStarSelected();
        _archive = Tool("Archive");
        _archive.Click += (_, _) => ArchiveSelected();
        _rename = Tool(T("Rename"));
        _rename.Click += (_, _) => RenameSelected();
        _move = Tool(T("Move"));
        _move.Click += (_, _) => MoveSelected();
        _zip = Tool("ZIP");
        _zip.Click += (_, _) => ExportZipSelected();
        _share = Tool("🔗 Share");
        _share.Click += (_, _) => OpenShareLink();
        _gemini = Tool("✨ Gemini");
        _gemini.Click += (_, _) => OpenGeminiInsights();
        var detailsBtn = Tool("ℹ Details");
        detailsBtn.Click += (_, _) => ToggleDrawer(Selected().FirstOrDefault());
        _delete = Tool(T("Delete"));
        _delete.Click += (_, _) => DeleteSelected();
        _show = Tool("Explorer");
        _show.Click += (_, _) => ShowInExplorer();
        var refresh = Tool(T("Refresh"));
        refresh.Click += (_, _) => { if (_kind != null) LoadKind(_kind); else if (_path != null) Load(_path); else FillSide(); };

        foreach (var b in new[] { _upload, _newFolder, _send, _preview, _open, _star, _archive, _rename, _move, _zip, _share, _gemini, detailsBtn, _delete, _show, refresh })
            tools.Children.Add(b);
        DockPanel.SetDock(tools, Dock.Top);
        root.Children.Add(tools);

        // Cut folder paste banner
        _cutText = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _cutText.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
        var pasteBtn = WorkspaceUiHelpers.PillBtn("Paste Folder Here", primary: true);
        pasteBtn.Click += (_, _) => PasteCutFolder();
        var cancelCut = WorkspaceUiHelpers.PillBtn("Cancel Cut");
        cancelCut.Margin = new Thickness(0);
        cancelCut.Click += (_, _) => { _cutFolder = null; UpdateCutBanner(); };
        var cutRow = new DockPanel();
        var cutBtns = new StackPanel { Orientation = Orientation.Horizontal };
        cutBtns.Children.Add(pasteBtn);
        cutBtns.Children.Add(cancelCut);
        DockPanel.SetDock(cutBtns, Dock.Right);
        cutRow.Children.Add(cutBtns);
        cutRow.Children.Add(_cutText);
        _cutBanner = new Border { Child = cutRow, Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1) };
        _cutBanner.SetResourceReference(BackgroundProperty, "Surface2");
        _cutBanner.SetResourceReference(BorderBrushProperty, "Warning");
        DockPanel.SetDock(_cutBanner, Dock.Top);
        root.Children.Add(_cutBanner);

        // Slide-over Right File Details Drawer
        var drawerClose = WorkspaceUiHelpers.PillBtn("✕");
        drawerClose.Margin = new Thickness(0);
        drawerClose.Click += (_, _) => { _drawerOpen = false; if (_drawerPanel != null) _drawerPanel.Visibility = Visibility.Collapsed; };
        var drawerHead = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(drawerClose, Dock.Right);
        drawerHead.Children.Add(drawerClose);
        var drawerTitle = new TextBlock { Text = "File Details", FontSize = 15, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        drawerTitle.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        drawerHead.Children.Add(drawerTitle);
        var drawerStack = new DockPanel();
        DockPanel.SetDock(drawerHead, Dock.Top);
        drawerStack.Children.Add(drawerHead);
        drawerStack.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _drawerBody });
        _drawerPanel = new Border { Child = drawerStack, Width = 280, Visibility = Visibility.Collapsed, Margin = new Thickness(12, 0, 0, 0), CornerRadius = new CornerRadius(14), Padding = new Thickness(14), BorderThickness = new Thickness(1) };
        _drawerPanel.SetResourceReference(BackgroundProperty, "Surface");
        _drawerPanel.SetResourceReference(BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(_drawerPanel, Dock.Right);
        root.Children.Add(_drawerPanel);

        // Content Host: Grid ScrollViewer + List ListBox stacked cleanly
        var contentHost = new Grid();
        _list = new ListBox { SelectionMode = SelectionMode.Extended, MinHeight = 220, Visibility = Visibility.Collapsed };
        _list.SetResourceReference(BackgroundProperty, "Surface");
        _list.SetResourceReference(ForegroundProperty, "Text");
        _list.SetResourceReference(BorderBrushProperty, "BorderBrush");
        _list.SelectionChanged += (_, _) => { UpdateButtons(); UpdateDetailsDrawer(Selected().FirstOrDefault()); };
        _list.MouseDoubleClick += (_, _) => OpenOrPreviewSelected();
        _list.KeyDown += OnListKeyDown;

        var gridStack = new StackPanel();
        gridStack.Children.Add(_gridFolders);
        gridStack.Children.Add(_gridFiles);
        _gridScroll = new ScrollViewer
        {
            Content = gridStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent, Padding = new Thickness(2)
        };
        _gridScroll.ContextMenu = BuildEmptyContextMenu();
        _list.ContextMenu = BuildEmptyContextMenu();
        _gridScroll.MouseDown += (s, e) =>
        {
            if (e.OriginalSource == _gridScroll || e.OriginalSource == gridStack)
            {
                _gridSelected.Clear();
                RenderGrid(_renderedEntries);
                UpdateButtons();
            }
        };

        contentHost.Children.Add(_gridScroll);
        contentHost.Children.Add(_list);
        root.Children.Add(contentHost);
        Content = root;

        Loaded += (_, _) =>
        {
            _host.StateChanged -= OnHostChanged;
            _host.StateChanged += OnHostChanged;
            _host.Workspace.Changed -= OnWorkspaceChanged;
            _host.Workspace.Changed += OnWorkspaceChanged;
            if (Application.Current?.MainWindow?.DataContext is MainViewModel mvm)
            {
                mvm.HeaderSearchRequested -= OnHeaderSearch;
                mvm.HeaderSearchRequested += OnHeaderSearch;
            }
            SetViewMode(_gridMode);
            if (_started) { FillSide(); return; }
            _started = true;
            FillSide();
            if (_root != null) Load(_root);
        };
        Unloaded += (_, _) =>
        {
            _host.StateChanged -= OnHostChanged;
            _host.Workspace.Changed -= OnWorkspaceChanged;
            if (Application.Current?.MainWindow?.DataContext is MainViewModel mvm)
                mvm.HeaderSearchRequested -= OnHeaderSearch;
        };
        ShowCrumbs();
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OpenOrPreviewSelected();
        else if (e.Key == Key.Back) GoUp();
        else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && _cutFolder != null) PasteCutFolder();
    }

    private void OnHeaderSearch(string query, string? kind, long? minB, long? maxB) => Dispatcher.BeginInvoke(() =>
    {
        _minBytesFilter = minB;
        _maxBytesFilter = maxB;
        if (_searchBox != null) _searchBox.Text = query;
        if (_kindFilter != null)
        {
            int idx = 0;
            for (int i = 0; i < _kindFilter.Items.Count; i++)
                if (_kindFilter.Items[i] is ComboBoxItem ci && (ci.Tag as string) == (kind ?? "")) { idx = i; break; }
            _kindFilter.SelectedIndex = idx;
        }
        if (!string.IsNullOrEmpty(query) || !string.IsNullOrEmpty(kind) || minB != null || maxB != null)
            RunDeepSearch();
        else if (_path != null)
            Load(_path);
    });

    private void SetViewMode(bool grid)
    {
        _gridMode = grid;
        _gridScroll.Visibility = grid ? Visibility.Visible : Visibility.Collapsed;
        _list.Visibility = grid ? Visibility.Collapsed : Visibility.Visible;
        if (Application.Current?.TryFindResource("Primary") is Style pri && Application.Current?.TryFindResource("ButtonBase") is Style def)
        {
            _viewGridBtn.Style = grid ? pri : def;
            _viewListBtn.Style = grid ? def : pri;
        }
        RenderCurrentEntries();
    }

    private ContextMenu BuildEmptyContextMenu()
    {
        var menu = new ContextMenu();
        var upMi = new MenuItem { Header = "📤 Upload Files…" };
        upMi.Click += (_, _) => OpenUploadDialog();
        var nfMi = new MenuItem { Header = "+ New Folder…" };
        nfMi.Click += (_, _) => CreateFolderSelected();
        var pasteMi = new MenuItem { Header = "📋 Paste Cut Folder" };
        pasteMi.Click += (_, _) => PasteCutFolder();
        menu.Opened += (_, _) => { pasteMi.IsEnabled = _cutFolder != null; };
        var refMi = new MenuItem { Header = "Refresh" };
        refMi.Click += (_, _) => { if (_path != null) Load(_path); };
        menu.Items.Add(upMi);
        menu.Items.Add(nfMi);
        menu.Items.Add(pasteMi);
        menu.Items.Add(new Separator());
        menu.Items.Add(refMi);
        return menu;
    }

    private void OnHostChanged() => Dispatcher.BeginInvoke(() =>
    {
        var before = _root;
        FillSide();
        if (_root != before && _root != null) Load(_root);
    });

    private void OnWorkspaceChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (_renderedEntries.Count > 0) RenderCurrentEntries();
        if (_drawerOpen && _drawerEntry != null) UpdateDetailsDrawer(_drawerEntry);
    });

    private List<(string Name, string Root)> Drives() =>
        _host.Mounts.Sessions.Where(s => s.State == MountState.Mounted)
            .OrderBy(s => s.Id == AppHost.CombinedMountId ? 0 : 1).ThenBy(s => s.DriveLetter)
            .Select(s => (s.Definition.DisplayName + " (" + s.DriveLetter + ":)", s.Root)).ToList();

    private void FillSide()
    {
        var icons = Application.Current?.TryFindResource("IconFont") as FontFamily;
        var drives = Drives();
        if (_root != null && drives.All(d => d.Root != _root)) { _root = null; _path = null; _kind = null; }
        _root ??= drives.Count > 0 ? drives[0].Root : null;
        _syncingSide = true;
        try
        {
            _side.Items.Clear();
            foreach (var d in drives) _side.Items.Add(SideItem("\uE753", d.Name, d.Root, icons, translate: false));
            if (drives.Count > 0)
            {
                var label = new TextBlock { Text = T("Kinds of files"), FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(14, 12, 0, 4) };
                label.SetResourceReference(TextBlock.ForegroundProperty, "Dim");
                var plain = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
                _side.Items.Add(new ListBoxItem { Content = label, IsEnabled = false, Focusable = false, Template = plain });
                foreach (var k in Kinds) _side.Items.Add(SideItem(k.Icon, T(k.Name), "kind:" + k.Key, icons, translate: true));
            }
            SelectSide();
        }
        finally { _syncingSide = false; }
        if (drives.Count == 0)
        {
            _list.Items.Clear();
            _gridFolders.Children.Clear();
            _gridFiles.Children.Clear();
            _status.Text = T("No cloud drive is connected. Open Cloud Drives and connect one: its files show here.");
            ShowCrumbs();
        }
        UpdateButtons();
    }

    private static ListBoxItem SideItem(string glyph, string name, string tag, FontFamily? icons, bool translate)
    {
        var row = new DockPanel();
        var icon = new TextBlock { Text = glyph, FontSize = 15, Width = 26, VerticalAlignment = VerticalAlignment.Center };
        if (icons != null) icon.FontFamily = icons;
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var text = new TextBlock { Text = name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        row.Children.Add(text);
        var item = new ListBoxItem { Content = row, Tag = tag, ToolTip = translate ? null : name };
        System.Windows.Automation.AutomationProperties.SetName(item, name);
        return item;
    }

    private void SelectSide()
    {
        var want = _kind != null ? "kind:" + _kind : _root;
        bool was = _syncingSide;
        _syncingSide = true;
        try
        {
            foreach (var item in _side.Items.OfType<ListBoxItem>())
                if (item.IsEnabled && (item.Tag as string) == want) { _side.SelectedItem = item; break; }
        }
        finally { _syncingSide = was; }
    }

    private static Button Tool(string text, bool primary = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 6, 5), FontSize = 12.5 };
        if (primary && Application.Current?.TryFindResource("Primary") is Style p) b.Style = p;
        return b;
    }

    private void UpdateButtons()
    {
        var picked = Selected();
        _up.IsEnabled = _kind is null && _path != null && _root != null && !SamePath(_path, _root);
        _show.IsEnabled = _root != null;
        _upload.IsEnabled = (_path ?? _root) != null;
        _newFolder.IsEnabled = _kind is null && _path != null;
        _open.IsEnabled = picked.Count == 1;
        _preview.IsEnabled = picked.Count == 1 && !picked[0].IsDir;
        _star.IsEnabled = picked.Count > 0;
        _archive.IsEnabled = picked.Count > 0;
        _rename.IsEnabled = picked.Count == 1;
        _move.IsEnabled = picked.Count > 0;
        _zip.IsEnabled = picked.Count > 0;
        _delete.IsEnabled = picked.Count > 0;
        _gemini.IsEnabled = picked.Any(e => !e.IsDir);

        if (picked.Count == 0)
        {
            _detailsBox.Visibility = Visibility.Collapsed;
            _details.Text = "";
        }
        else if (picked.Count == 1)
        {
            var e = picked[0];
            var sizeStr = e.IsDir ? T("Folder") : $"{ByteSize.Format(e.Size)} ({e.Size:N0} B)";
            _details.Text = $"{e.Name}  ·  {sizeStr}  ·  {e.Modified:dd MMM yyyy HH:mm}  ·  {e.Path}";
            _detailsBox.Visibility = Visibility.Visible;
        }
        else
        {
            int files = picked.Count(e => !e.IsDir);
            int dirs = picked.Count - files;
            long totalBytes = picked.Where(e => !e.IsDir).Sum(e => e.Size);
            _details.Text = $"{picked.Count} selected ({files} file(s), {dirs} folder(s))  ·  {ByteSize.Format(totalBytes)}";
            _detailsBox.Visibility = Visibility.Visible;
        }
    }

    private void UpdateCutBanner()
    {
        if (_cutFolder is null) { _cutBanner.Visibility = Visibility.Collapsed; return; }
        _cutText.Text = $"Cut folder: \"{_cutFolder.Name}\" — open destination folder and click Paste Folder (Ctrl+V).";
        _cutBanner.Visibility = Visibility.Visible;
    }

    private void ToggleDrawer(Entry? entry)
    {
        if (entry != null) { _drawerEntry = entry; _drawerOpen = true; }
        else _drawerOpen = !_drawerOpen;
        _drawerPanel.Visibility = _drawerOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_drawerOpen) UpdateDetailsDrawer(_drawerEntry ?? Selected().FirstOrDefault());
    }

    private void UpdateDetailsDrawer(Entry? e)
    {
        if (e != null) _drawerEntry = e;
        if (!_drawerOpen) return;
        _drawerBody.Children.Clear();
        if (_drawerEntry is not { } item)
        {
            var empty = new TextBlock { Text = "Select a file or folder to inspect its metadata.", TextWrapping = TextWrapping.Wrap };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _drawerBody.Children.Add(empty);
            return;
        }

        void Row(string lbl, string val)
        {
            var sp = new StackPanel();
            var l = new TextBlock { Text = lbl.ToUpperInvariant(), FontSize = 10, FontWeight = FontWeights.Bold };
            l.SetResourceReference(TextBlock.ForegroundProperty, "Dim");
            var v = new TextBlock { Text = val, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            v.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            sp.Children.Add(l);
            sp.Children.Add(v);
            var box = new Border { Child = sp, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 8) };
            box.SetResourceReference(BackgroundProperty, "Surface2");
            _drawerBody.Children.Add(box);
        }

        bool starred = _host.Workspace.IsStarred(item.Path);
        Row("Name", item.Name);
        Row("Kind", item.IsDir ? "Folder" : Path.GetExtension(item.Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ex ? ex + " File" : "File");
        Row("Size", item.IsDir ? "Folder" : $"{ByteSize.Format(item.Size)} ({item.Size:N0} bytes)");
        Row("Modified At", item.Modified.ToString("dd MMM yyyy HH:mm:ss"));
        Row("Folder", Path.GetDirectoryName(item.Path) ?? _root ?? "");
        Row("Starred", starred ? "★ Pinned to Starred" : "No");

        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (!item.IsDir)
        {
            var prev = WorkspaceUiHelpers.PillBtn("Preview", primary: true);
            prev.Click += (_, _) => PreviewEntry(item);
            actions.Children.Add(prev);
            var sh = WorkspaceUiHelpers.PillBtn("Share Link");
            sh.Click += (_, _) => OpenShareLink(item.Path);
            actions.Children.Add(sh);
        }
        var st = WorkspaceUiHelpers.PillBtn(starred ? "Unstar" : "★ Star");
        st.Click += (_, _) => { _host.Workspace.ToggleStar(item.Path, item.Name, item.IsDir, item.Size); UpdateDetailsDrawer(item); };
        actions.Children.Add(st);
        _drawerBody.Children.Add(actions);
    }

    private void OpenShareLink(string? explicitPath = null)
    {
        var path = explicitPath ?? Selected().FirstOrDefault(e => !e.IsDir)?.Path;
        var win = new ShareLinkWindow(_host, path) { Owner = Application.Current?.MainWindow };
        win.ShowDialog();
    }

    private void CopyQuickShareLink(Entry e)
    {
        if (e.IsDir)
        {
            WorkspaceUiHelpers.TryCopyClipboard(e.Path);
            _status.Text = "Copied folder path: " + e.Path;
            return;
        }
        var link = _host.MobileBridge.CreateShareLinkDetails(e.Path, TimeSpan.FromHours(24), null);
        if (link is null) { _status.Text = "Could not create share link."; return; }
        _host.Workspace.RecordActivity("SHARE_CREATED", link.Name, link.Path, "Copied quick 24h share link", link.SizeBytes);
        WorkspaceUiHelpers.TryCopyClipboard(link.ViewerUrl);
        _status.Text = "Copied Web Viewer link → " + link.ViewerUrl;
    }

    private void OpenGeminiInsights()
    {
        var picked = Selected().Where(e => !e.IsDir).ToList();
        if (picked.Count == 0) { _status.Text = T("Pick a file first to analyze with Gemini."); return; }
        new GeminiInsightsWindow(_host, picked[0].Path).ShowDialog();
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private void GoUp()
    {
        if (_kind != null || _path is null || _root is null || SamePath(_path, _root)) return;
        Load(Path.GetDirectoryName(_path.TrimEnd('\\')) ?? _root);
    }

    private async void Load(string path)
    {
        int seq = ++_seq;
        _status.Text = T("Opening…");
        List<Entry>? entries = null;
        string? error = null;
        bool cut = false;
        await Task.Run(() =>
        {
            try
            {
                var opt = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
                var list = new List<Entry>();
                foreach (var d in new DirectoryInfo(path).EnumerateFileSystemInfos("*", opt))
                {
                    if (list.Count >= MaxRows) { cut = true; break; }
                    bool dir = (d.Attributes & FileAttributes.Directory) != 0;
                    list.Add(new Entry(d.Name, d.FullName, dir, dir ? 0 : ((FileInfo)d).Length, d.LastWriteTime));
                }
                entries = list.OrderByDescending(e => e.IsDir).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; }
        });
        if (seq != _seq) return;
        if (entries is null) { _status.Text = error ?? T("Something went wrong."); return; }
        _path = path;
        _kind = null;
        _gridSelected.Clear();
        SelectSide();
        _status.Text = L("{0} folders · {1} files", entries.Count(e => e.IsDir), entries.Count(e => !e.IsDir))
            + (cut ? " · " + L("only the first {0} are shown", MaxRows.ToString("N0")) : "");
        ShowCrumbs();
        Fill(entries, showFolder: false);
        UpdateButtons();
    }

    private void Fill(List<Entry> entries, bool showFolder)
    {
        _allEntries = entries;
        _lastShowFolder = showFolder;
        RenderFiltered();
    }

    private void RenderFiltered()
    {
        var q = _searchBox?.Text?.Trim() ?? "";
        var kindKey = (_kindFilter?.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        HashSet<string>? exts = string.IsNullOrEmpty(kindKey)
            ? null
            : new HashSet<string>(Kinds.First(k => k.Key == kindKey).Ext, StringComparer.OrdinalIgnoreCase);

        IEnumerable<Entry> filtered = _allEntries;
        if (!string.IsNullOrEmpty(q))
        {
            var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            filtered = filtered.Where(e => words.All(w => e.Name.Contains(w, StringComparison.OrdinalIgnoreCase)));
        }
        if (exts != null)
            filtered = filtered.Where(e => !e.IsDir && exts.Contains(Path.GetExtension(e.Name)));
        if (_minBytesFilter != null)
            filtered = filtered.Where(e => !e.IsDir && e.Size >= _minBytesFilter.Value);
        if (_maxBytesFilter != null)
            filtered = filtered.Where(e => !e.IsDir && e.Size <= _maxBytesFilter.Value);

        _renderedEntries = filtered.ToList();
        RenderCurrentEntries();
        UpdateButtons();
    }

    private void RenderCurrentEntries()
    {
        if (_gridMode) RenderGrid(_renderedEntries);
        else RenderList(_renderedEntries, _lastShowFolder);
    }

    private async void RunDeepSearch()
    {
        var q = _searchBox?.Text?.Trim() ?? "";
        var kindKey = (_kindFilter?.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        var root = _path ?? _root;
        if (root is null) return;
        if (string.IsNullOrEmpty(q) && string.IsNullOrEmpty(kindKey) && _minBytesFilter is null && _maxBytesFilter is null)
        {
            if (_path != null) Load(_path);
            return;
        }
        int seq = ++_seq;
        _list.Items.Clear();
        _gridFolders.Children.Clear();
        _gridFiles.Children.Clear();
        _status.Text = T("Searching subfolders…");
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        HashSet<string>? exts = string.IsNullOrEmpty(kindKey)
            ? null
            : new HashSet<string>(Kinds.First(k => k.Key == kindKey).Ext, StringComparer.OrdinalIgnoreCase);

        var found = new List<Entry>();
        bool cut = false;
        await Task.Run(() =>
        {
            var opt = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            var clock = Stopwatch.StartNew();
            var queue = new Queue<(string Dir, int Depth)>();
            queue.Enqueue((root, 0));
            while (queue.Count > 0 && !cut)
            {
                var (dir, depth) = queue.Dequeue();
                try
                {
                    foreach (var f in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", opt))
                    {
                        if (seq != _seq) return;
                        if (found.Count >= MaxKindRows || clock.Elapsed > KindTime) { cut = true; break; }
                        bool isDir = (f.Attributes & FileAttributes.Directory) != 0;
                        if (isDir && depth < KindDepth) queue.Enqueue((f.FullName, depth + 1));
                        if (!words.All(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
                        if (exts != null && (isDir || !exts.Contains(f.Extension))) continue;
                        long len = isDir ? 0 : ((FileInfo)f).Length;
                        if (_minBytesFilter != null && (isDir || len < _minBytesFilter.Value)) continue;
                        if (_maxBytesFilter != null && (isDir || len > _maxBytesFilter.Value)) continue;
                        found.Add(new Entry(f.Name, f.FullName, isDir, len, f.LastWriteTime));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        });
        if (seq != _seq) return;
        found = found.OrderByDescending(e => e.IsDir).ThenByDescending(e => e.Modified).ToList();
        _status.Text = L("{0} match(es)", found.Count) + (cut ? " · " + T("stopped early") : "");
        _allEntries = found;
        _renderedEntries = found;
        _lastShowFolder = true;
        RenderCurrentEntries();
        UpdateButtons();
    }

    private async void LoadKind(string kind)
    {
        if (_root is not { } drive) return;
        int seq = ++_seq;
        var k = Kinds.First(x => x.Key == kind);
        _kind = kind;
        _gridSelected.Clear();
        ShowCrumbs();
        UpdateButtons();
        _list.Items.Clear();
        _gridFolders.Children.Clear();
        _gridFiles.Children.Clear();
        _status.Text = L("Looking for {0} on {1}…", T(k.Name), drive.TrimEnd('\\'));
        var found = new List<Entry>();
        bool cut = false;
        await Task.Run(() =>
        {
            var ext = new HashSet<string>(k.Ext, StringComparer.OrdinalIgnoreCase);
            var opt = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            var clock = Stopwatch.StartNew();
            var queue = new Queue<(string Dir, int Depth)>();
            queue.Enqueue((drive, 0));
            while (queue.Count > 0 && !cut)
            {
                var (dir, depth) = queue.Dequeue();
                try
                {
                    foreach (var f in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", opt))
                    {
                        if (seq != _seq) return;
                        if (found.Count >= MaxKindRows || clock.Elapsed > KindTime) { cut = true; break; }
                        if ((f.Attributes & FileAttributes.Directory) != 0) { if (depth < KindDepth) queue.Enqueue((f.FullName, depth + 1)); }
                        else if (ext.Contains(f.Extension)) found.Add(new Entry(f.Name, f.FullName, false, ((FileInfo)f).Length, f.LastWriteTime));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        });
        if (seq != _seq) return;
        found = found.OrderByDescending(e => e.Modified).ToList();
        _status.Text = L("{0} files", found.Count.ToString("N0")) + " · " + ByteSize.Format(found.Sum(e => e.Size))
            + (cut ? " · " + T("there are more: open a folder to see all of it") : "");
        Fill(found, showFolder: true);
    }

    private void RenderGrid(List<Entry> entries)
    {
        _gridFolders.Children.Clear();
        _gridFiles.Children.Clear();
        var icons = Application.Current?.TryFindResource("IconFont") as FontFamily;
        var accentBrush = Application.Current?.TryFindResource("Accent") as Brush ?? Brushes.DodgerBlue;
        var (cardW, cardH, iconSize, titleSize) = _sizeScale switch
        {
            "xs" => (135.0, 108.0, 26.0, 11.5),
            "sm" => (165.0, 130.0, 34.0, 12.0),
            "lg" => (250.0, 195.0, 52.0, 14.5),
            _ => (205.0, 158.0, 42.0, 13.0)
        };

        foreach (var e in entries.Where(x => x.IsDir))
        {
            var style = _host.Workspace.GetFolderStyle(e.Path);
            var col = WorkspaceUiHelpers.BrushFromHex(style.Color, accentBrush);
            var glyph = WorkspaceUiHelpers.GlyphForFolderIcon(style.IconKey);
            bool selected = _gridSelected.Contains(e.Path);
            bool starred = _host.Workspace.IsStarred(e.Path);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var iconTb = new TextBlock { Text = glyph, FontSize = iconSize, Foreground = col, HorizontalAlignment = HorizontalAlignment.Center };
            if (icons != null) iconTb.FontFamily = icons;
            sp.Children.Add(iconTb);

            var nameTb = new TextBlock
            {
                Text = (starred ? "★ " : "") + e.Name, FontSize = titleSize, FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(6, 8, 6, 2), MaxWidth = cardW - 22
            };
            nameTb.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            sp.Children.Add(nameTb);

            var dateTb = new TextBlock { Text = e.Modified.ToString("dd MMM yyyy"), FontSize = Math.Max(10, titleSize - 2), TextAlignment = TextAlignment.Center };
            dateTb.SetResourceReference(TextBlock.ForegroundProperty, "Dim");
            sp.Children.Add(dateTb);

            var card = new Border
            {
                Child = sp, Width = cardW, Height = cardH, Margin = new Thickness(0, 0, 10, 10),
                CornerRadius = new CornerRadius(14), Padding = new Thickness(8), Cursor = Cursors.Hand,
                AllowDrop = true, BorderThickness = new Thickness(selected ? 2 : 1)
            };
            card.SetResourceReference(BackgroundProperty, selected ? "AccentSoft" : "Surface");
            card.SetResourceReference(BorderBrushProperty, selected ? "Accent" : "BorderBrush");
            card.ContextMenu = BuildEntryContextMenu(e);
            card.MouseLeftButtonDown += (_, ev) =>
            {
                if (ev.ClickCount == 2) { Load(e.Path); ev.Handled = true; return; }
                ToggleGridSelect(e, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            };
            card.DragOver += (_, ev) =>
            {
                ev.Effects = ev.Data.GetDataPresent("CloudSSD.EntryPath") || ev.Data.GetDataPresent(DataFormats.FileDrop)
                    ? DragDropEffects.Move : DragDropEffects.None;
                ev.Handled = true;
            };
            card.Drop += (_, ev) =>
            {
                if (ev.Data.GetData("CloudSSD.EntryPath") is string srcPath) MoveDroppedEntry(srcPath, e.Path);
            };
            _gridFolders.Children.Add(card);
        }

        foreach (var e in entries.Where(x => !x.IsDir))
        {
            bool selected = _gridSelected.Contains(e.Path);
            bool starred = _host.Workspace.IsStarred(e.Path);
            var (badgeTxt, badgeHex) = KindBadgeOf(e.Name);

            var wrap = new DockPanel();
            var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var starBtn = new TextBlock { Text = starred ? "★" : "☆", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            starBtn.SetResourceReference(TextBlock.ForegroundProperty, starred ? "Warning" : "Dim");
            starBtn.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; _host.Workspace.ToggleStar(e.Path, e.Name, false, e.Size); };
            DockPanel.SetDock(starBtn, Dock.Right);
            topRow.Children.Add(starBtn);

            var badge = new Border { Background = WorkspaceUiHelpers.BrushFromHex(badgeHex, Brushes.Indigo), CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 2, 6, 2), HorizontalAlignment = HorizontalAlignment.Left };
            badge.Child = new TextBlock { Text = badgeTxt, FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
            topRow.Children.Add(badge);
            DockPanel.SetDock(topRow, Dock.Top);
            wrap.Children.Add(topRow);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var nameTb = new TextBlock
            {
                Text = e.Name, FontSize = titleSize, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = titleSize * 2.9
            };
            nameTb.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            sp.Children.Add(nameTb);

            var subTb = new TextBlock { Text = $"{ByteSize.Format(e.Size)}  ·  {e.Modified:dd MMM}", FontSize = Math.Max(10, titleSize - 2), Margin = new Thickness(0, 4, 0, 0) };
            subTb.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            sp.Children.Add(subTb);
            wrap.Children.Add(sp);

            var card = new Border
            {
                Child = wrap, Width = cardW, Height = cardH, Margin = new Thickness(0, 0, 10, 10),
                CornerRadius = new CornerRadius(14), Padding = new Thickness(12), Cursor = Cursors.Hand,
                BorderThickness = new Thickness(selected ? 2 : 1)
            };
            card.SetResourceReference(BackgroundProperty, selected ? "AccentSoft" : "Surface");
            card.SetResourceReference(BorderBrushProperty, selected ? "Accent" : "BorderBrush");
            card.ContextMenu = BuildEntryContextMenu(e);
            card.MouseLeftButtonDown += (s, ev) =>
            {
                _dragStart = ev.GetPosition(null);
                if (ev.ClickCount == 2) { PreviewEntry(e); ev.Handled = true; return; }
                ToggleGridSelect(e, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            };
            card.MouseMove += (s, ev) =>
            {
                if (ev.LeftButton == MouseButtonState.Pressed && (ev.GetPosition(null) - _dragStart).Length > 10)
                    DragDrop.DoDragDrop(card, new DataObject("CloudSSD.EntryPath", e.Path), DragDropEffects.Move);
            };
            _gridFiles.Children.Add(card);
        }
    }

    private void ToggleGridSelect(Entry e, bool multi)
    {
        if (!multi) _gridSelected.Clear();
        if (multi && _gridSelected.Contains(e.Path)) _gridSelected.Remove(e.Path);
        else _gridSelected.Add(e.Path);
        RenderGrid(_renderedEntries);
        UpdateButtons();
        UpdateDetailsDrawer(e);
    }

    private async void MoveDroppedEntry(string srcPath, string destFolder)
    {
        try
        {
            if (SamePath(Path.GetDirectoryName(srcPath) ?? "", destFolder)) return;
            var name = Path.GetFileName(srcPath);
            var dst = Path.Combine(destFolder, name);
            if (File.Exists(dst) || Directory.Exists(dst)) { _status.Text = "Item already exists in destination folder."; return; }
            await Task.Run(() =>
            {
                if (Directory.Exists(srcPath)) Directory.Move(srcPath, dst);
                else File.Move(srcPath, dst);
            });
            _host.Workspace.RecordActivity("FILE_MOVED", name, dst, $"Moved to {Path.GetFileName(destFolder)}");
            if (_path != null) Load(_path);
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private void RenderList(List<Entry> entries, bool showFolder)
    {
        _list.Items.Clear();
        var icons = Application.Current?.TryFindResource("IconFont") as FontFamily;
        var accent = Application.Current?.TryFindResource("Accent") as Brush ?? Brushes.DodgerBlue;
        foreach (var e in entries)
        {
            var row = new DockPanel();
            if (!e.IsDir)
            {
                var copyBtn = WorkspaceUiHelpers.PillBtn("Copy Link");
                copyBtn.Padding = new Thickness(8, 3, 8, 3);
                copyBtn.FontSize = 11;
                copyBtn.Margin = new Thickness(8, 0, 0, 0);
                copyBtn.Click += (_, _) => CopyQuickShareLink(e);
                DockPanel.SetDock(copyBtn, Dock.Right);
                row.Children.Add(copyBtn);
            }
            var detail = (e.IsDir ? "" : ByteSize.Format(e.Size) + "   ") + e.Modified.ToString("dd MMM yyyy HH:mm");
            var info = new TextBlock { Text = detail, FontSize = 11.5, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            info.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(info, Dock.Right);
            row.Children.Add(info);

            var fStyle = e.IsDir ? _host.Workspace.GetFolderStyle(e.Path) : null;
            var icon = new TextBlock
            {
                Text = e.IsDir ? WorkspaceUiHelpers.GlyphForFolderIcon(fStyle?.IconKey) : "\uE8A5",
                Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 16
            };
            if (icons != null) icon.FontFamily = icons;
            if (e.IsDir) icon.Foreground = WorkspaceUiHelpers.BrushFromHex(fStyle?.Color, accent);
            else icon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);

            bool starred = _host.Workspace.IsStarred(e.Path);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(new TextBlock { Text = (starred ? "★ " : "") + e.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (showFolder)
            {
                var where = new TextBlock { Text = Path.GetDirectoryName(e.Path) ?? "", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
                where.SetResourceReference(TextBlock.ForegroundProperty, "Dim");
                names.Children.Add(where);
            }
            row.Children.Add(names);

            var item = new ListBoxItem { Content = row, Tag = e, Padding = new Thickness(10, 7, 10, 7), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            item.ContextMenu = BuildEntryContextMenu(e, item);
            System.Windows.Automation.AutomationProperties.SetName(item, e.Name);
            _list.Items.Add(item);
        }
    }

    private ContextMenu BuildEntryContextMenu(Entry e, ListBoxItem? listItem = null)
    {
        var menu = new ContextMenu();
        void FocusSingle()
        {
            if (listItem != null) _list.SelectedItem = listItem;
            else { _gridSelected.Clear(); _gridSelected.Add(e.Path); }
        }

        if (e.IsDir)
        {
            var openMi = new MenuItem { Header = "Open Folder" };
            openMi.Click += (_, _) => Load(e.Path);
            var custMi = new MenuItem { Header = "🎨 Rename & Customize Color/Icon…" };
            custMi.Click += (_, _) => CustomizeFolder(e);
            var cutMi = new MenuItem { Header = "✂ Cut Folder (Move)" };
            cutMi.Click += (_, _) => { _cutFolder = e; UpdateCutBanner(); };
            menu.Items.Add(openMi);
            menu.Items.Add(custMi);
            menu.Items.Add(cutMi);
        }
        else
        {
            var prevMi = new MenuItem { Header = "👁 Preview" };
            prevMi.Click += (_, _) => PreviewEntry(e);
            var openMi = new MenuItem { Header = "Open Externally" };
            openMi.Click += (_, _) => { FocusSingle(); OpenSelected(); };
            var shareMi = new MenuItem { Header = "🔗 Create Share Link…" };
            shareMi.Click += (_, _) => OpenShareLink(e.Path);
            var copyLinkMi = new MenuItem { Header = "📋 Copy Quick Share Link" };
            copyLinkMi.Click += (_, _) => CopyQuickShareLink(e);
            var geminiMi = new MenuItem { Header = "✨ Ask Gemini Insights" };
            geminiMi.Click += (_, _) => new GeminiInsightsWindow(_host, e.Path).ShowDialog();
            menu.Items.Add(prevMi);
            menu.Items.Add(openMi);
            menu.Items.Add(shareMi);
            menu.Items.Add(copyLinkMi);
            menu.Items.Add(geminiMi);
        }

        var starMi = new MenuItem { Header = _host.Workspace.IsStarred(e.Path) ? "☆ Remove from Starred" : "★ Pin to Starred" };
        starMi.Click += (_, _) => _host.Workspace.ToggleStar(e.Path, e.Name, e.IsDir, e.Size);
        var detMi = new MenuItem { Header = "ℹ Details Drawer" };
        detMi.Click += (_, _) => ToggleDrawer(e);
        var arcMi = new MenuItem { Header = "📦 Archive" };
        arcMi.Click += (_, _) => { FocusSingle(); ArchiveSelected(); };

        menu.Items.Add(new Separator());
        menu.Items.Add(starMi);
        menu.Items.Add(detMi);
        menu.Items.Add(arcMi);
        var renMi = new MenuItem { Header = T("Rename…") };
        renMi.Click += (_, _) => { FocusSingle(); RenameSelected(); };
        var movMi = new MenuItem { Header = T("Move to…") };
        movMi.Click += (_, _) => { FocusSingle(); MoveSelected(); };
        var zipMi = new MenuItem { Header = T("Download ZIP…") };
        zipMi.Click += (_, _) => { FocusSingle(); ExportZipSelected(); };
        var delMi = new MenuItem { Header = T("Delete") };
        delMi.Click += (_, _) => { FocusSingle(); DeleteSelected(); };
        menu.Items.Add(renMi);
        menu.Items.Add(movMi);
        menu.Items.Add(zipMi);
        menu.Items.Add(delMi);
        return menu;
    }

    private static (string Label, string Hex) KindBadgeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp" or ".svg" => ("IMG", "#10B981"),
        ".mp4" or ".mkv" or ".webm" or ".avi" or ".mov" => ("VID", "#8B5CF6"),
        ".pdf" => ("PDF", "#EF4444"),
        ".zip" or ".rar" or ".7z" or ".exe" or ".apk" or ".msi" => ("ARC", "#F59E0B"),
        _ => ("DOC", "#3B82F6")
    };

    private void ShowCrumbs()
    {
        _crumbs.Children.Clear();
        void Crumb(string text, Action? open)
        {
            var b = new Button { Content = text, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 2, 0), IsEnabled = open != null };
            if (Application.Current?.TryFindResource("Ghost") is Style g) b.Style = g;
            if (open != null) b.Click += (_, _) => open();
            _crumbs.Children.Add(b);
        }
        void Sep()
        {
            var sep = new TextBlock { Text = "›", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) };
            sep.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _crumbs.Children.Add(sep);
        }
        if (_root is null) { Crumb(T("Cloud SSD"), null); return; }
        if (_kind != null)
        {
            Crumb(_root.TrimEnd('\\'), () => Load(_root));
            Sep();
            Crumb(T(Kinds.First(k => k.Key == _kind).Name), null);
            return;
        }
        var rest = _path is null || _path.Length <= _root.Length ? Array.Empty<string>() : _path[_root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        Crumb(_root.TrimEnd('\\'), rest.Length == 0 ? null : () => Load(_root));
        for (int i = 0; i < rest.Length; i++)
        {
            Sep();
            var target = Path.Combine(_root, Path.Combine(rest[..(i + 1)]));
            Crumb(rest[i], i == rest.Length - 1 ? null : () => Load(target));
        }
    }

    private List<Entry> Selected()
    {
        if (_gridMode)
            return _renderedEntries.Where(e => _gridSelected.Contains(e.Path)).ToList();
        return _list.SelectedItems.OfType<ListBoxItem>().Select(i => i.Tag).OfType<Entry>().ToList();
    }

    private void OpenOrPreviewSelected()
    {
        var picked = Selected();
        if (picked.Count == 0) { _status.Text = T("Pick a file or a folder first."); return; }
        var e = picked[0];
        if (e.IsDir) Load(e.Path);
        else PreviewEntry(e);
    }

    private void PreviewSelected()
    {
        var picked = Selected().Where(x => !x.IsDir).ToList();
        if (picked.Count == 0) { _status.Text = "Select a file to preview."; return; }
        PreviewEntry(picked[0]);
    }

    private void PreviewEntry(Entry e)
    {
        _host.Workspace.RecordRecent(e.Path, e.Name, false, e.Size, "Opened");
        new NineDrivePreviewDialog(e.Path) { Owner = Application.Current?.MainWindow }.ShowDialog();
    }

    private void OpenSelected()
    {
        var picked = Selected();
        if (picked.Count == 0) { _status.Text = T("Pick a file or a folder first."); return; }
        var e = picked[0];
        if (e.IsDir) { Load(e.Path); return; }
        _host.Workspace.RecordRecent(e.Path, e.Name, false, e.Size, "Opened");
        try { Process.Start(new ProcessStartInfo(e.Path) { UseShellExecute = true }); }
        catch (Win32Exception ex) { _status.Text = ex.Message; }
    }

    private void ShowInExplorer()
    {
        var picked = Selected();
        try
        {
            if (picked.Count == 1) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{picked[0].Path}\"") { UseShellExecute = true });
            else if ((_path ?? _root) is { } folder) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Win32Exception) { }
    }

    private void ToggleStarSelected()
    {
        var picked = Selected();
        if (picked.Count == 0) return;
        foreach (var e in picked) _host.Workspace.ToggleStar(e.Path, e.Name, e.IsDir, e.Size);
        RenderCurrentEntries();
    }

    private async void ArchiveSelected()
    {
        var picked = Selected();
        if (picked.Count == 0) return;
        if (MessageBox.Show(Application.Current?.MainWindow!, $"Move {picked.Count} selected item(s) to Archived? You can restore them anytime.", "Archive", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        int ok = 0;
        await Task.Run(() =>
        {
            foreach (var e in picked)
            {
                try { _host.Workspace.ArchiveItem(e.Path); ok++; }
                catch { }
            }
        });
        _status.Text = $"Archived {ok} item(s). Open the 'Archived' tab to restore.";
        if (_kind != null) LoadKind(_kind); else if (_path != null) Load(_path);
    }

    private async void OpenUploadDialog()
    {
        var baseDir = _path ?? _root;
        if (baseDir is null) return;
        var choices = new List<(string Label, string Path)> { ($"Current Folder ({baseDir})", baseDir) };
        foreach (var d in Drives())
            if (!SamePath(d.Root, baseDir)) choices.Add((d.Name, d.Root));

        var dlg = new NineDriveUploadDialog(baseDir, choices) { Owner = Application.Current?.MainWindow };
        if (dlg.ShowDialog() != true || dlg.PickedFiles.Count == 0) return;

        string targetDir = dlg.TargetDirectory;
        _status.Text = $"Uploading {dlg.PickedFiles.Count} file(s) → {targetDir}…";
        int ok = 0;
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(targetDir);
                foreach (var src in dlg.PickedFiles)
                {
                    var name = Path.GetFileName(src);
                    var dst = Path.Combine(targetDir, name);
                    if (File.Exists(dst))
                    {
                        var stem = Path.GetFileNameWithoutExtension(name);
                        var ext = Path.GetExtension(name);
                        for (int n = 2; n < 1000; n++)
                        {
                            var cand = Path.Combine(targetDir, $"{stem} ({n}){ext}");
                            if (!File.Exists(cand)) { dst = cand; break; }
                        }
                    }
                    File.Copy(src, dst, overwrite: false);
                    var len = new FileInfo(dst).Length;
                    _host.Workspace.RecordRecent(dst, Path.GetFileName(dst), false, len, "Uploaded");
                    ok++;
                }
            });
            _status.Text = $"Uploaded {ok} file(s) cleanly.";
            if (_path != null && SamePath(_path, targetDir)) Load(_path);
        }
        catch (Exception ex) { _status.Text = "Upload failed: " + ex.Message; }
    }

    private async void CreateFolderSelected()
    {
        if (_path is null) return;
        var dlg = new NineDriveFolderDialog("New Folder", "New Folder", WorkspaceMetaStore.DefaultFolderColor, WorkspaceMetaStore.DefaultFolderIcon)
        { Owner = Application.Current?.MainWindow };
        if (dlg.ShowDialog() != true) return;
        if (dlg.FolderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { _status.Text = T("Invalid folder name."); return; }
        var target = Path.Combine(_path, dlg.FolderName);
        try
        {
            await Task.Run(() => Directory.CreateDirectory(target));
            _host.Workspace.SetFolderStyle(target, dlg.SelectedColor, dlg.SelectedIconKey);
            _host.Workspace.RecordActivity("CREATE_FOLDER", dlg.FolderName, target, "Created folder");
            Load(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = ex.Message; }
    }

    private async void CustomizeFolder(Entry e)
    {
        var cur = _host.Workspace.GetFolderStyle(e.Path);
        var dlg = new NineDriveFolderDialog("Customize & Rename Folder", e.Name, cur.Color, cur.IconKey)
        { Owner = Application.Current?.MainWindow };
        if (dlg.ShowDialog() != true) return;
        if (dlg.FolderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { _status.Text = T("Invalid folder name."); return; }

        string finalPath = e.Path;
        if (!string.Equals(dlg.FolderName, e.Name, StringComparison.Ordinal))
        {
            var dst = Path.Combine(Path.GetDirectoryName(e.Path)!, dlg.FolderName);
            if (!Directory.Exists(dst) && !File.Exists(dst))
            {
                await Task.Run(() => Directory.Move(e.Path, dst));
                finalPath = dst;
            }
        }
        _host.Workspace.SetFolderStyle(finalPath, dlg.SelectedColor, dlg.SelectedIconKey);
        if (_path != null) Load(_path);
    }

    private async void PasteCutFolder()
    {
        if (_cutFolder is not { } src || _path is null) return;
        if (SamePath(Path.GetDirectoryName(src.Path) ?? "", _path)) { _cutFolder = null; UpdateCutBanner(); return; }
        if (_path.StartsWith(src.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) { _status.Text = "Cannot move a folder into its own subfolder."; return; }
        var dst = Path.Combine(_path, src.Name);
        if (Directory.Exists(dst) || File.Exists(dst)) { _status.Text = "Target already contains a folder with that name."; return; }
        try
        {
            await Task.Run(() => Directory.Move(src.Path, dst));
            _host.Workspace.RecordActivity("FOLDER_MOVED", src.Name, dst, "Pasted folder");
            _cutFolder = null;
            UpdateCutBanner();
            Load(_path);
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private void RenameSelected()
    {
        var picked = Selected();
        if (picked.Count != 1) return;
        var e = picked[0];
        if (e.IsDir) { CustomizeFolder(e); return; }
        RenameFileEntry(e);
    }

    private async void RenameFileEntry(Entry e)
    {
        var dlg = new NineDriveFolderDialog("Rename File", e.Name, WorkspaceMetaStore.DefaultFolderColor, WorkspaceMetaStore.DefaultFolderIcon)
        { Owner = Application.Current?.MainWindow };
        if (dlg.ShowDialog() != true || dlg.FolderName == e.Name) return;
        if (dlg.FolderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { _status.Text = T("Invalid file name."); return; }

        var dst = Path.Combine(Path.GetDirectoryName(e.Path)!, dlg.FolderName);
        if (File.Exists(dst) || Directory.Exists(dst)) { _status.Text = T("An item with that name already exists."); return; }
        _status.Text = L("Renaming {0}…", e.Name);
        try
        {
            await Task.Run(() => File.Move(e.Path, dst));
            _host.Workspace.RecordActivity("FILE_RENAMED", dlg.FolderName, dst, $"From {e.Name}");
            if (_kind != null) LoadKind(_kind); else if (_path != null) Load(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = ex.Message; }
    }

    private async void MoveSelected()
    {
        var picked = Selected();
        if (picked.Count == 0) return;
        var dlg = new OpenFolderDialog
        {
            Title = T("Select destination folder"),
            InitialDirectory = _path ?? _root ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dlg.ShowDialog(Application.Current?.MainWindow) != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;

        string destDir = dlg.FolderName;
        _status.Text = L("Moving {0} item(s)…", picked.Count);
        int moved = 0;
        try
        {
            await Task.Run(() =>
            {
                foreach (var e in picked)
                {
                    var dst = Path.Combine(destDir, e.Name);
                    if (SamePath(e.Path, dst)) continue;
                    if (e.IsDir && destDir.StartsWith(e.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (e.IsDir) Directory.Move(e.Path, dst);
                    else File.Move(e.Path, dst);
                    _host.Workspace.RecordActivity("FILE_MOVED", e.Name, dst, $"Moved to {Path.GetFileName(destDir)}");
                    moved++;
                }
            });
            _status.Text = L("Moved {0} item(s).", moved);
            if (_kind != null) LoadKind(_kind); else if (_path != null) Load(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = ex.Message; }
    }

    private async void DeleteSelected()
    {
        var picked = Selected();
        if (picked.Count == 0) return;
        if (MessageBox.Show(Application.Current?.MainWindow!,
                L("Delete {0} selected item(s)?\n\nOn local drives this uses Recycle Bin; on cloud drives it uses cloud trash when supported.", picked.Count),
                T("Delete"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        _status.Text = L("Deleting {0} item(s)…", picked.Count);
        try
        {
            await Task.Run(() =>
            {
                foreach (var e in picked)
                {
                    if (RecycleBin.Send(e.Path))
                    {
                        _host.MobileBridge.DeleteLog.Add("desktop", "Desktop", e.Name, Path.GetDirectoryName(e.Path) ?? "Cloud-SSD", e.IsDir, "recycle", e.Path);
                        _host.Workspace.RecordActivity("FILE_TRASHED", e.Name, e.Path, "Moved to Recycle Bin", e.Size > 0 ? e.Size : null);
                        continue;
                    }
                    if (e.IsDir) Directory.Delete(e.Path, recursive: true);
                    else File.Delete(e.Path);
                    _host.MobileBridge.DeleteLog.Add("desktop", "Desktop", e.Name, Path.GetDirectoryName(e.Path) ?? "Cloud-SSD", e.IsDir, "cloud", e.Path);
                    _host.Workspace.RecordActivity("FILE_DELETED", e.Name, e.Path, "Deleted", e.Size > 0 ? e.Size : null);
                }
            });
            _status.Text = L("Deleted {0} item(s).", picked.Count);
            if (_kind != null) LoadKind(_kind); else if (_path != null) Load(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = ex.Message; }
    }

    private async void ExportZipSelected()
    {
        var picked = Selected();
        if (picked.Count == 0) return;
        var defaultName = picked.Count == 1 ? Path.GetFileNameWithoutExtension(picked[0].Name) + ".zip" : "cloudssd-download.zip";
        var dlg = new SaveFileDialog
        {
            Title = T("Save selected items as ZIP"),
            Filter = "ZIP archive (*.zip)|*.zip",
            FileName = defaultName
        };
        if (dlg.ShowDialog(Application.Current?.MainWindow) != true || string.IsNullOrWhiteSpace(dlg.FileName)) return;

        string outZip = dlg.FileName;
        _status.Text = L("Creating ZIP from {0} item(s)…", picked.Count);
        int added = 0;
        try
        {
            await Task.Run(() =>
            {
                if (File.Exists(outZip)) File.Delete(outZip);
                using var zip = ZipFile.Open(outZip, ZipArchiveMode.Create);
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                void AddEntry(FileInfo f, string entryName)
                {
                    entryName = entryName.Replace('\\', '/').TrimStart('/');
                    if (!used.Add(entryName))
                    {
                        var dir = Path.GetDirectoryName(entryName)?.Replace('\\', '/') ?? "";
                        var stem = Path.GetFileNameWithoutExtension(entryName);
                        var ext = Path.GetExtension(entryName);
                        for (int i = 2; i < 10000; i++)
                        {
                            var cand = (string.IsNullOrEmpty(dir) ? "" : dir + "/") + $"{stem} ({i}){ext}";
                            if (used.Add(cand)) { entryName = cand; break; }
                        }
                    }
                    var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
                    using var dst = entry.Open();
                    using var src = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    src.CopyTo(dst, 128 * 1024);
                    added++;
                }

                void WalkDir(DirectoryInfo dir, string prefix)
                {
                    var opt = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
                    foreach (var child in dir.EnumerateFileSystemInfos("*", opt))
                    {
                        if (child is FileInfo fi) AddEntry(fi, $"{prefix}/{fi.Name}");
                        else if (child is DirectoryInfo sub) WalkDir(sub, $"{prefix}/{sub.Name}");
                    }
                }

                foreach (var e in picked)
                {
                    if (e.IsDir) WalkDir(new DirectoryInfo(e.Path), e.Name);
                    else if (File.Exists(e.Path)) AddEntry(new FileInfo(e.Path), e.Name);
                }
            });
            _host.Workspace.RecordActivity("ZIP_EXPORTED", Path.GetFileName(outZip), outZip, $"{added} files zipped");
            _status.Text = L("Saved ZIP ({0} files) → {1}", added, outZip);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = ex.Message; }
    }

    private void SendSelected()
    {
        var picked = Selected();
        if (picked.Count == 0) { _status.Text = T("Pick the files and folders to send first."); return; }
        var phones = _host.MobileBridge.GetDevices()
            .Where(d => !d.Blocked && d.Kind is DeviceKind.Phone or DeviceKind.Tablet)
            .OrderByDescending(d => d.Listening).ThenBy(d => d.Name).ToList();
        if (phones.Count == 0) { _status.Text = T("No phone is paired yet. Open Devices → Add or connect first."); return; }
        if (phones.Count == 1) { SendTo(phones[0].Id, picked); return; }
        var menu = new ContextMenu { PlacementTarget = _send, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var d in phones)
        {
            var id = d.Id;
            var mi = new MenuItem { Header = d.Name + (d.Listening ? "" : " · " + T("app not open")) };
            mi.Click += (_, _) => SendTo(id, picked);
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    private void SendTo(string deviceId, List<Entry> picked)
    {
        var device = _host.Settings.MobileBridge.PairedDevices.FirstOrDefault(d => d.Id == deviceId);
        if (device is null) return;
        _status.Text = L("Sending to {0} › Download. If it asks, allow it on the phone.", device.Name);
        Watch(_host.MobileBridge.SendToPhoneFolder(device, picked.Select(e => e.Path).ToList(), "Download"), device.Name);
    }

    private string _taskPhone = "";
    private void Watch(TransferTask? task, string phone)
    {
        if (_task != null) _task.PropertyChanged -= OnTaskChanged;
        _task = task;
        _taskPhone = phone;
        if (_task is null) return;
        _task.PropertyChanged += OnTaskChanged;
        ShowTask();
    }

    private void OnTaskChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.BeginInvoke(ShowTask);

    private void ShowTask()
    {
        if (_task is not { } t) return;
        _taskBox.Visibility = Visibility.Visible;
        var what = t.Kind == "folder" && t.Folder.Length > 0 ? t.Folder : t.Files == 1 ? T("1 file") : L("{0} files", t.Files);
        _taskTitle.Text = L("{0} → {1}", what, _taskPhone);
        _taskBar.Value = t.Bytes > 0 ? Math.Min(1, (double)t.DoneBytes / t.Bytes) : t.Files > 0 ? (double)t.DoneFiles / t.Files : 0;
        _taskBar.IsIndeterminate = t.State is "waiting" || (t.IsOpen && t.Files == 0);
        var count = L("{0} of {1}", t.DoneFiles, t.Files);
        var reason = (t.Failed.Select(f => f.Reason).FirstOrDefault() ?? "other") switch
        {
            "denied" => L("allow it on {0} (a note is waiting there)", _taskPhone),
            "network" => T("the connection dropped"),
            "space" => T("not enough space"),
            "missing" => T("the file is gone"),
            _ => T("something went wrong"),
        };
        _taskInfo.Text = t.State switch
        {
            "running" or "waiting" => count + (t.Speed > 0 ? " · " + ByteSize.Format(t.Speed) + "/s" : "") + (t.Current.Length > 0 ? " · " + t.Current : ""),
            "done" => L("Done: {0} files", t.DoneFiles) + " · " + t.SaveTo,
            "partial" => L("{0} done, {1} failed", t.DoneFiles, t.Failed.Count) + " · " + reason,
            "failed" => T("Failed") + " · " + reason,
            "cancelled" => T("Cancelled"),
            _ => count,
        };
        _taskCancel.Visibility = t.IsOpen ? Visibility.Visible : Visibility.Collapsed;
    }
}
