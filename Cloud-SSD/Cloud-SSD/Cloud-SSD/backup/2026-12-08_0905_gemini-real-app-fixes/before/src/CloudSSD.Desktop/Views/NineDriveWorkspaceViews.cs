using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CloudSSD.App;
using CloudSSD.Core;
using Microsoft.Win32;

namespace CloudSSD.Desktop.Views;

internal static class WorkspaceUiHelpers
{
    public static Border KpiCard(string label, out TextBlock valueBlock, string glyph, string toneKey = "Accent")
    {
        var icons = Application.Current?.TryFindResource("IconFont") as FontFamily;
        var stack = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var icon = new TextBlock { Text = glyph, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
        if (icons != null) icon.FontFamily = icons;
        icon.SetResourceReference(TextBlock.ForegroundProperty, toneKey);
        DockPanel.SetDock(icon, Dock.Right);
        top.Children.Add(icon);

        var lbl = new TextBlock { Text = label.ToUpperInvariant(), VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("Label") is Style ls) lbl.Style = ls;
        lbl.Margin = new Thickness(0);
        top.Children.Add(lbl);
        stack.Children.Add(top);

        valueBlock = new TextBlock { Text = "0" };
        if (Application.Current?.TryFindResource("Metric") is Style ms) valueBlock.Style = ms;
        stack.Children.Add(valueBlock);

        var card = new Border { Child = stack };
        if (Application.Current?.TryFindResource("Card") is Style cs) card.Style = cs;
        return card;
    }

    public static Button PillBtn(string text, bool primary = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 4) };
        if (primary && Application.Current?.TryFindResource("Primary") is Style p) b.Style = p;
        return b;
    }

    public static Brush BrushFromHex(string? hex, Brush fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex.Trim());
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
        catch { return fallback; }
    }

    public static string GlyphForFolderIcon(string? iconKey)
    {
        foreach (var item in WorkspaceMetaStore.PresetIcons)
            if (string.Equals(item.Key, iconKey, StringComparison.OrdinalIgnoreCase))
                return item.Glyph;
        return "\uE8B7";
    }

    public static void OpenInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }

    public static bool TryCopyClipboard(string text)
    {
        try { Clipboard.SetText(text); return true; }
        catch { return false; }
    }
}

/// <summary>9Drive Starred page: KPI cards + spotlight pinned cards + full list.</summary>
public sealed class StarredWorkspaceView : UserControl
{
    private readonly AppHost _host;
    private readonly TextBlock _kpiFiles, _kpiFolders, _kpiQuick, _empty;
    private readonly WrapPanel _spotlight = new() { Margin = new Thickness(0, 4, 0, 12) };
    private readonly StackPanel _rows = new();

    public StarredWorkspaceView(AppHost host)
    {
        _host = host;
        var root = new StackPanel { Margin = new Thickness(0, 0, 12, 20) };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var refresh = WorkspaceUiHelpers.PillBtn("Refresh");
        refresh.Click += (_, _) => Render();
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        var title = new TextBlock { Text = "Pinned files & folders for quick access across all connected drives.", VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("Caption") is Style cap) title.Style = cap;
        header.Children.Add(title);
        root.Children.Add(header);

        var kpis = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -12, 4) };
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Starred Files", out _kpiFiles, "\uE735", "Warning"));
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Starred Folders", out _kpiFolders, "\uE8B7", "Accent"));
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Total Pinned", out _kpiQuick, "\uE734", "Success"));
        root.Children.Add(kpis);

        root.Children.Add(_spotlight);

        _empty = new TextBlock { Text = "No starred items yet. Right-click or click ★ on any file/folder in All Files to pin it here.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8, 4, 8) };
        if (Application.Current?.TryFindResource("Caption") is Style c2) _empty.Style = c2;
        root.Children.Add(_empty);
        root.Children.Add(_rows);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        Loaded += (_, _) => { _host.Workspace.Changed += OnChanged; Render(); };
        Unloaded += (_, _) => _host.Workspace.Changed -= OnChanged;
        Render();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Render);

    private void Render()
    {
        var items = _host.Workspace.Snapshot().Starred;
        int files = items.Count(i => !i.IsDir), dirs = items.Count(i => i.IsDir);
        _kpiFiles.Text = files.ToString();
        _kpiFolders.Text = dirs.ToString();
        _kpiQuick.Text = items.Count.ToString();

        _spotlight.Children.Clear();
        _rows.Children.Clear();
        _empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var icons = Application.Current?.TryFindResource("IconFont") as FontFamily;
        foreach (var item in items.Take(6))
        {
            var sp = new StackPanel();
            var star = new TextBlock { Text = "\uE735", FontSize = 18 };
            if (icons != null) star.FontFamily = icons;
            star.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
            sp.Children.Add(star);

            var name = new TextBlock { Text = item.Name, FontWeight = FontWeights.Bold, FontSize = 14, Margin = new Thickness(0, 10, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            sp.Children.Add(name);

            var meta = new TextBlock { Text = $"Starred {item.StarredAt.LocalDateTime:dd MMM HH:mm} · {(item.IsDir ? "Folder" : ByteSize.Format(item.SizeBytes))}", FontSize = 11.5 };
            meta.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            sp.Children.Add(meta);

            var card = new Border { Child = sp, Width = 225, Cursor = Cursors.Hand };
            if (Application.Current?.TryFindResource("Card") is Style cs) card.Style = cs;
            card.MouseLeftButtonUp += (_, _) => OpenItem(item);
            _spotlight.Children.Add(card);
        }

        foreach (var item in items)
        {
            var row = new DockPanel();
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var openBtn = WorkspaceUiHelpers.PillBtn("Open");
            openBtn.Click += (_, _) => OpenItem(item);
            btns.Children.Add(openBtn);
            if (!item.IsDir)
            {
                var sh = WorkspaceUiHelpers.PillBtn("Share");
                sh.Click += (_, _) => new ShareLinkWindow(_host, item.Path) { Owner = Application.Current?.MainWindow }.ShowDialog();
                btns.Children.Add(sh);
            }
            var unstar = WorkspaceUiHelpers.PillBtn("Unstar");
            unstar.Click += (_, _) => _host.Workspace.ToggleStar(item.Path);
            btns.Children.Add(unstar);
            DockPanel.SetDock(btns, Dock.Right);
            row.Children.Add(btns);

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var nm = new TextBlock { Text = (item.IsDir ? "📁 " : "★ ") + item.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            nm.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            left.Children.Add(nm);
            var sub = new TextBlock { Text = item.Path, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            left.Children.Add(sub);
            row.Children.Add(left);

            var card = new Border { Child = row, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(14, 10, 14, 10) };
            if (Application.Current?.TryFindResource("Card") is Style cs) card.Style = cs;
            card.Margin = new Thickness(0, 0, 0, 8);
            card.Padding = new Thickness(14, 10, 14, 10);
            _rows.Children.Add(card);
        }
    }

    private void OpenItem(StarredEntry item)
    {
        try
        {
            if (File.Exists(item.Path) || Directory.Exists(item.Path))
            {
                _host.Workspace.RecordRecent(item.Path, item.Name, item.IsDir, item.SizeBytes, "Opened");
                Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
            }
        }
        catch { }
    }
}

/// <summary>9Drive Recent page: metrics + recent timeline + quick open/share.</summary>
public sealed class RecentWorkspaceView : UserControl
{
    private readonly AppHost _host;
    private readonly TextBlock _kpiOpened, _kpiUploaded, _kpiTotal, _empty;
    private readonly StackPanel _rows = new();

    public RecentWorkspaceView(AppHost host)
    {
        _host = host;
        var root = new StackPanel { Margin = new Thickness(0, 0, 12, 20) };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var refresh = WorkspaceUiHelpers.PillBtn("Refresh");
        refresh.Click += (_, _) => Render();
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        var cap = new TextBlock { Text = "Latest opened, uploaded, and previewed files across Cloud-SSD.", VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("Caption") is Style cs) cap.Style = cs;
        header.Children.Add(cap);
        root.Children.Add(header);

        var kpis = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -12, 8) };
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Opened Recent", out _kpiOpened, "\uE7C3", "Accent"));
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Uploaded Files", out _kpiUploaded, "\uE898", "Success"));
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Tracked Items", out _kpiTotal, "\uE81C", "Purple"));
        root.Children.Add(kpis);

        _empty = new TextBlock { Text = "No recent files yet. Open, preview, or upload any file and it will appear here.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8, 4, 8) };
        if (Application.Current?.TryFindResource("Caption") is Style c2) _empty.Style = c2;
        root.Children.Add(_empty);
        root.Children.Add(_rows);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        Loaded += (_, _) => { _host.Workspace.Changed += OnChanged; Render(); };
        Unloaded += (_, _) => _host.Workspace.Changed -= OnChanged;
        Render();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Render);

    private void Render()
    {
        var list = _host.Workspace.Snapshot().Recent;
        _kpiOpened.Text = list.Count(r => r.Action.Contains("Open", StringComparison.OrdinalIgnoreCase)).ToString();
        _kpiUploaded.Text = list.Count(r => r.Action.Contains("Upload", StringComparison.OrdinalIgnoreCase)).ToString();
        _kpiTotal.Text = list.Count.ToString();

        _rows.Children.Clear();
        _empty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var r in list)
        {
            var dp = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var openBtn = WorkspaceUiHelpers.PillBtn("Open");
            openBtn.Click += (_, _) =>
            {
                try { if (File.Exists(r.Path) || Directory.Exists(r.Path)) Process.Start(new ProcessStartInfo(r.Path) { UseShellExecute = true }); }
                catch { }
            };
            right.Children.Add(openBtn);
            var starBtn = WorkspaceUiHelpers.PillBtn("★ Star");
            starBtn.Click += (_, _) => _host.Workspace.ToggleStar(r.Path, r.Name, r.IsDir, r.SizeBytes);
            right.Children.Add(starBtn);
            DockPanel.SetDock(right, Dock.Right);
            dp.Children.Add(right);

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = $"{r.Name}  ·  {r.Action}", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            left.Children.Add(title);
            var sub = new TextBlock { Text = $"{r.OpenedAt.LocalDateTime:dd MMM yyyy HH:mm}  ·  {(r.SizeBytes > 0 ? ByteSize.Format(r.SizeBytes) + "  ·  " : "")}{r.Path}", FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            left.Children.Add(sub);
            dp.Children.Add(left);

            var card = new Border { Child = dp };
            if (Application.Current?.TryFindResource("Card") is Style s) card.Style = s;
            card.Margin = new Thickness(0, 0, 0, 8);
            card.Padding = new Thickness(14, 10, 14, 10);
            _rows.Children.Add(card);
        }
    }
}

/// <summary>9Drive Shared Links & Invites manager in Desktop.</summary>
public sealed class SharedWorkspaceView : UserControl
{
    private readonly AppHost _host;
    private readonly TextBlock _kpiActive, _kpiDownloads, _kpiTotal, _status;
    private readonly StackPanel _rows = new();

    public SharedWorkspaceView(AppHost host)
    {
        _host = host;
        var root = new StackPanel { Margin = new Thickness(0, 0, 12, 20) };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var newBtn = WorkspaceUiHelpers.PillBtn("+ Create Share Link", primary: true);
        newBtn.Click += (_, _) => { new ShareLinkWindow(_host, null) { Owner = Application.Current?.MainWindow }.ShowDialog(); Render(); };
        var refBtn = WorkspaceUiHelpers.PillBtn("Refresh");
        refBtn.Click += (_, _) => Render();
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        btns.Children.Add(newBtn);
        btns.Children.Add(refBtn);
        DockPanel.SetDock(btns, Dock.Right);
        header.Children.Add(btns);

        var cap = new TextBlock { Text = "Public Web Viewer share links (/v/{id}), direct URLs, embed codes, and expiration controls.", VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("Caption") is Style c) cap.Style = c;
        header.Children.Add(cap);
        root.Children.Add(header);

        var kpis = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -12, 8) };
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Active Share Links", out _kpiActive, "\uE71B", "Success"));
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Total Downloads", out _kpiDownloads, "\uE896", "Accent"));
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("All Links", out _kpiTotal, "\uE72D", "Purple"));
        root.Children.Add(kpis);

        _status = new TextBlock { Margin = new Thickness(2, 0, 0, 8), FontSize = 12 };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        root.Children.Add(_status);
        root.Children.Add(_rows);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        Loaded += (_, _) => Render();
        Render();
    }

    private void Render()
    {
        var links = _host.MobileBridge.GetShareLinksSnapshot();
        _kpiActive.Text = links.Count(l => l.Usable).ToString();
        _kpiDownloads.Text = links.Sum(l => l.Downloads).ToString();
        _kpiTotal.Text = links.Count.ToString();
        _rows.Children.Clear();

        if (links.Count == 0)
        {
            var empty = new TextBlock { Text = "No share links created yet. Click '+ Create Share Link' or right-click a file in All Files.", Margin = new Thickness(4, 10, 4, 10) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _rows.Children.Add(empty);
            return;
        }

        foreach (var l in links)
        {
            var dp = new DockPanel();
            var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            var copyV = WorkspaceUiHelpers.PillBtn("Copy Viewer");
            copyV.Click += (_, _) => { WorkspaceUiHelpers.TryCopyClipboard(l.ViewerUrl); _status.Text = "Copied Web Viewer link: " + l.ViewerUrl; };
            var copyE = WorkspaceUiHelpers.PillBtn("Copy Embed");
            copyE.Click += (_, _) =>
            {
                var iframe = $"<iframe src=\"{l.EmbedUrl}\" width=\"100%\" height=\"520\" frameborder=\"0\" allowfullscreen></iframe>";
                WorkspaceUiHelpers.TryCopyClipboard(iframe);
                _status.Text = "Copied HTML5 <iframe> embed snippet.";
            };
            var openV = WorkspaceUiHelpers.PillBtn("Open", primary: l.Usable);
            openV.IsEnabled = l.Usable;
            openV.Click += (_, _) => WorkspaceUiHelpers.OpenInBrowser(l.ViewerUrl);
            var rev = WorkspaceUiHelpers.PillBtn("Revoke");
            rev.IsEnabled = !l.Revoked;
            rev.Click += (_, _) => { _host.MobileBridge.Shares.RevokeLink(l.Id); _host.Workspace.RecordActivity("SHARE_REVOKED", l.Name, l.Path, "Revoked share link"); Render(); };

            foreach (var b in new[] { copyV, copyE, openV, rev }) actions.Children.Add(b);
            DockPanel.SetDock(actions, Dock.Right);
            dp.Children.Add(actions);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var badge = l.Usable ? "ACTIVE" : (l.Revoked ? "REVOKED" : "EXPIRED");
            var title = new TextBlock { Text = $"{l.Name}  [{badge}]", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            title.SetResourceReference(TextBlock.ForegroundProperty, l.Usable ? "Text" : "Muted");
            info.Children.Add(title);
            var sub = new TextBlock { Text = $"{l.ViewerUrl}  ·  Downloads: {l.Downloads}{(l.MaxDownloads is { } m ? "/" + m : "")}  ·  Expires {l.ExpiresAt.LocalDateTime:dd MMM HH:mm}", FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            info.Children.Add(sub);
            dp.Children.Add(info);

            var card = new Border { Child = dp };
            if (Application.Current?.TryFindResource("Card") is Style cs) card.Style = cs;
            card.Margin = new Thickness(0, 0, 0, 8);
            card.Padding = new Thickness(14, 10, 14, 10);
            _rows.Children.Add(card);
        }
    }
}

/// <summary>9Drive Archived workspace: isolates older files cleanly out of active folders with 1-click Restore.</summary>
public sealed class ArchivedWorkspaceView : UserControl
{
    private readonly AppHost _host;
    private readonly TextBlock _kpiCount, _kpiRecoverable, _kpiSize, _status;
    private readonly StackPanel _rows = new();

    public ArchivedWorkspaceView(AppHost host)
    {
        _host = host;
        var root = new StackPanel { Margin = new Thickness(0, 0, 12, 20) };

        var bannerText = new TextBlock { Text = "Archived files stay safely stored offline/isolated and do not clutter your active cloud folders. Restore them anytime in 1 click.", TextWrapping = TextWrapping.Wrap };
        bannerText.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
        var banner = new Border { Child = bannerText, Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 10) };
        banner.SetResourceReference(BackgroundProperty, "Surface2");
        banner.SetResourceReference(BorderBrushProperty, "Warning");
        root.Children.Add(banner);

        var kpis = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -12, 8) };
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Archived Items", out _kpiCount, "\uF012", "Warning"));
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Recoverable", out _kpiRecoverable, "\uE7A7", "Success"));
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Storage Archived", out _kpiSize, "\uEDA2", "Accent"));
        root.Children.Add(kpis);

        _status = new TextBlock { Margin = new Thickness(2, 0, 0, 8), FontSize = 12 };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        root.Children.Add(_status);
        root.Children.Add(_rows);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        Loaded += (_, _) => { _host.Workspace.Changed += OnChanged; Render(); };
        Unloaded += (_, _) => _host.Workspace.Changed -= OnChanged;
        Render();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Render);

    private void Render()
    {
        var items = _host.Workspace.Snapshot().Archived;
        _kpiCount.Text = items.Count.ToString();
        _kpiRecoverable.Text = items.Count.ToString();
        _kpiSize.Text = ByteSize.Format(items.Sum(i => i.SizeBytes));
        _rows.Children.Clear();

        if (items.Count == 0)
        {
            var empty = new TextBlock { Text = "No archived files yet. Right-click or choose Archive on any file in All Files.", Margin = new Thickness(4, 10, 4, 10) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _rows.Children.Add(empty);
            return;
        }

        foreach (var item in items)
        {
            var dp = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var restore = WorkspaceUiHelpers.PillBtn("Restore", primary: true);
            restore.Click += (_, _) =>
            {
                try { var dest = _host.Workspace.RestoreArchived(item.Id); _status.Text = "Restored → " + dest; }
                catch (Exception ex) { _status.Text = ex.Message; }
            };
            var del = WorkspaceUiHelpers.PillBtn("Delete Forever");
            del.Click += (_, _) =>
            {
                if (MessageBox.Show($"Permanently delete archived item '{item.Name}'?", "Cloud-SSD", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                    _host.Workspace.DeleteArchivedPermanently(item.Id);
            };
            right.Children.Add(restore);
            right.Children.Add(del);
            DockPanel.SetDock(right, Dock.Right);
            dp.Children.Add(right);

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var t = new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            left.Children.Add(t);
            var s = new TextBlock { Text = $"Archived {item.ArchivedAt.LocalDateTime:dd MMM yyyy HH:mm}  ·  {ByteSize.Format(item.SizeBytes)}  ·  From: {item.OriginalPath}", FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
            s.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            left.Children.Add(s);
            dp.Children.Add(left);

            var card = new Border { Child = dp };
            if (Application.Current?.TryFindResource("Card") is Style cs) card.Style = cs;
            card.Margin = new Thickness(0, 0, 0, 8);
            card.Padding = new Thickness(14, 10, 14, 10);
            _rows.Children.Add(card);
        }
    }
}

/// <summary>9Drive Recycle Bin view: restore deleted files or empty the local bin.</summary>
public sealed class RecycleBinWorkspaceView : UserControl
{
    private readonly AppHost _host;
    private readonly TextBlock _kpiCount, _kpiSize, _status;
    private readonly StackPanel _rows = new();
    private readonly Dictionary<string, CheckBox> _checks = new();

    public RecycleBinWorkspaceView(AppHost host)
    {
        _host = host;
        var root = new StackPanel { Margin = new Thickness(0, 0, 12, 20) };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var restSel = WorkspaceUiHelpers.PillBtn("Restore Selected", primary: true);
        restSel.Click += (_, _) => RestoreSelected();
        var emptyBtn = WorkspaceUiHelpers.PillBtn("Empty Recycle Bin");
        emptyBtn.Click += async (_, _) =>
        {
            if (MessageBox.Show("Empty Recycle Bin permanently? Recoverable copies will be deleted.", "Cloud-SSD", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await Task.Run(RecycleBin.Empty);
            _host.Workspace.RecordActivity("TRASH_EMPTIED", "Recycle Bin", "", "Emptied local recycle bin");
            Render();
        };
        var refBtn = WorkspaceUiHelpers.PillBtn("Refresh");
        refBtn.Click += (_, _) => Render();
        btns.Children.Add(restSel);
        btns.Children.Add(emptyBtn);
        btns.Children.Add(refBtn);
        DockPanel.SetDock(btns, Dock.Right);
        header.Children.Add(btns);

        var cap = new TextBlock { Text = "Recover deleted files back to their original folder, or permanently empty the bin.", VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("Caption") is Style c) cap.Style = c;
        header.Children.Add(cap);
        root.Children.Add(header);

        var kpis = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 0, -12, 8) };
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Items in Recycle Bin", out _kpiCount, "\uE74D", "Danger"));
        kpis.Children.Add(WorkspaceUiHelpers.KpiCard("Bin Size", out _kpiSize, "\uEDA2", "Warning"));
        root.Children.Add(kpis);

        _status = new TextBlock { Margin = new Thickness(2, 0, 0, 8), FontSize = 12 };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        root.Children.Add(_status);
        root.Children.Add(_rows);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        Loaded += (_, _) => Render();
        Render();
    }

    private void Render()
    {
        var (binBytes, binItems) = RecycleBin.Size();
        var list = new List<DeletedItem>();
        foreach (var dev in _host.Settings.MobileBridge.PairedDevices)
            list.AddRange(_host.MobileBridge.DeleteLog.ForDevice(dev.Id));
        list.AddRange(_host.MobileBridge.DeleteLog.ForDevice("desktop"));
        var sorted = list.DistinctBy(x => x.Id).OrderByDescending(x => x.At).ToList();

        _kpiCount.Text = Math.Max(binItems, sorted.Count(d => DeleteLog.InBin(d))).ToString();
        _kpiSize.Text = ByteSize.Format(binBytes);
        _rows.Children.Clear();
        _checks.Clear();

        if (sorted.Count == 0)
        {
            var empty = new TextBlock { Text = "Recycle Bin is empty. Deleted files with reversible backups will appear here.", Margin = new Thickness(4, 10, 4, 10) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _rows.Children.Add(empty);
            return;
        }

        foreach (var d in sorted)
        {
            bool inBin = !string.IsNullOrWhiteSpace(d.Bin) && DeleteLog.InBin(d);
            var dp = new DockPanel();
            if (inBin)
            {
                var cb = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                _checks[d.Id] = cb;
                DockPanel.SetDock(cb, Dock.Left);
                dp.Children.Add(cb);
            }

            var restoreBtn = WorkspaceUiHelpers.PillBtn(inBin ? "Restore" : "Purged");
            restoreBtn.IsEnabled = inBin;
            restoreBtn.Click += (_, _) =>
            {
                try
                {
                    var p = _host.MobileBridge.DeleteLog.Restore(d.Id);
                    _host.Workspace.RecordActivity("FILE_RESTORED", d.Name, p, "Restored from Recycle Bin");
                    _status.Text = "Restored → " + p;
                    Render();
                }
                catch (Exception ex) { _status.Text = ex.Message; }
            };
            DockPanel.SetDock(restoreBtn, Dock.Right);
            dp.Children.Add(restoreBtn);

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = $"{d.Name}  ·  {(inBin ? "Recoverable" : "Removed from bin")}", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            left.Children.Add(title);
            var sub = new TextBlock { Text = $"{d.At.LocalDateTime:dd MMM yyyy HH:mm}  ·  {d.OriginalPath ?? d.Where}", FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            left.Children.Add(sub);
            dp.Children.Add(left);

            var card = new Border { Child = dp };
            if (Application.Current?.TryFindResource("Card") is Style cs) card.Style = cs;
            card.Margin = new Thickness(0, 0, 0, 8);
            card.Padding = new Thickness(14, 10, 14, 10);
            _rows.Children.Add(card);
        }
    }

    private void RestoreSelected()
    {
        var ids = _checks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
        if (ids.Count == 0) { _status.Text = "Check one or more recoverable items first."; return; }
        int ok = 0;
        foreach (var id in ids)
        {
            try { _host.MobileBridge.DeleteLog.Restore(id); ok++; }
            catch { }
        }
        _status.Text = $"Restored {ok} item(s).";
        Render();
    }
}

/// <summary>9Drive Activity Log view: unified workspace audit trail with color-coded action badges.</summary>
public sealed class ActivityLogWorkspaceView : UserControl
{
    private readonly AppHost _host;
    private readonly StackPanel _rows = new();
    private readonly TextBox _filterBox;

    public ActivityLogWorkspaceView(AppHost host)
    {
        _host = host;
        var root = new DockPanel { Margin = new Thickness(0, 0, 12, 20) };

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var refBtn = WorkspaceUiHelpers.PillBtn("Refresh");
        refBtn.Click += (_, _) => Render();
        DockPanel.SetDock(refBtn, Dock.Right);
        top.Children.Add(refBtn);

        _filterBox = new TextBox { Width = 240, Padding = new Thickness(8, 5, 8, 5), ToolTip = "Filter logs by action or file name" };
        _filterBox.TextChanged += (_, _) => Render();
        DockPanel.SetDock(_filterBox, Dock.Right);
        top.Children.Add(_filterBox);

        var cap = new TextBlock { Text = "Recent Activity Trail — uploads, folders, shares, edits, and device accesses.", VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("Caption") is Style cs) cap.Style = cs;
        top.Children.Add(cap);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var listWrap = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _rows };
        root.Children.Add(listWrap);
        Content = root;

        Loaded += (_, _) => { _host.Workspace.Changed += OnChanged; Render(); };
        Unloaded += (_, _) => _host.Workspace.Changed -= OnChanged;
        Render();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Render);

    private void Render()
    {
        var q = _filterBox.Text.Trim();
        var items = _host.Workspace.ListActivities(120)
            .Select(a => (a.At, a.Action, a.TargetName, a.Detail, a.Bytes))
            .Concat(_host.Settings.MobileBridge.PairedDevices.SelectMany(d =>
                _host.MobileBridge.AccessLog.Read(d.Id, 20).Select(e => (e.At, e.Category.ToUpperInvariant(), $"{d.Name}: {e.Target}", e.Allowed ? "Allowed" : "Denied", (long?)null))))
            .OrderByDescending(x => x.At)
            .Where(x => q.Length == 0 || x.Item2.Contains(q, StringComparison.OrdinalIgnoreCase) || x.Item3.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Take(100)
            .ToList();

        _rows.Children.Clear();
        if (items.Count == 0)
        {
            var empty = new TextBlock { Text = "No activity recorded yet.", Margin = new Thickness(4, 10, 4, 10) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _rows.Children.Add(empty);
            return;
        }

        foreach (var entry in items)
        {
            var (at, action, target, detail, bytes) = entry;
            string toneKey = action.Contains("DELETE") || action.Contains("TRASH") || action.Contains("REVOKED") ? "Danger"
                : action.Contains("RESTORE") || action.Contains("STAR") || action.Contains("ARCHIVE") ? "Warning"
                : action.Contains("CREATE") || action.Contains("UPLOAD") ? "Success"
                : action.Contains("MOVE") || action.Contains("STYLE") ? "Purple"
                : "Accent";

            var dp = new DockPanel();
            var time = new TextBlock { Text = at.LocalDateTime.ToString("dd MMM HH:mm:ss"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            time.SetResourceReference(TextBlock.ForegroundProperty, "Dim");
            DockPanel.SetDock(time, Dock.Right);
            dp.Children.Add(time);

            var badgeTxt = new TextBlock { Text = action.Replace('_', ' '), FontSize = 10.5, FontWeight = FontWeights.Bold };
            badgeTxt.SetResourceReference(TextBlock.ForegroundProperty, toneKey);
            var badge = new Border { Child = badgeTxt, Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, MinWidth = 110 };
            badge.SetResourceReference(BackgroundProperty, "Surface2");
            DockPanel.SetDock(badge, Dock.Left);
            dp.Children.Add(badge);

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var main = new TextBlock { Text = target, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            main.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            mid.Children.Add(main);
            var subText = string.IsNullOrEmpty(detail) ? "" : detail;
            if (bytes is { } b && b > 0) subText = string.IsNullOrEmpty(subText) ? ByteSize.Format(b) : $"{subText} · {ByteSize.Format(b)}";
            if (!string.IsNullOrEmpty(subText))
            {
                var sub = new TextBlock { Text = subText, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
                sub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                mid.Children.Add(sub);
            }
            dp.Children.Add(mid);

            var card = new Border { Child = dp };
            if (Application.Current?.TryFindResource("Card") is Style cs) card.Style = cs;
            card.Margin = new Thickness(0, 0, 0, 6);
            card.Padding = new Thickness(12, 8, 12, 8);
            _rows.Children.Add(card);
        }
    }
}

/// <summary>9Drive Folder Appearance dialog: edit folder name, 8 preset hex colors (or custom hex), and 16 icons.</summary>
public sealed class NineDriveFolderDialog : Window
{
    public string FolderName { get; private set; }
    public string SelectedColor { get; private set; }
    public string SelectedIconKey { get; private set; }

    public NineDriveFolderDialog(string title, string initialName, string initialColor, string initialIcon)
    {
        Title = title;
        FolderName = initialName;
        SelectedColor = initialColor;
        SelectedIconKey = initialIcon;

        Width = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (Application.Current?.TryFindResource("DialogWindow") is Style ds) Style = ds;

        var root = new StackPanel { Margin = new Thickness(20) };
        var lblName = new TextBlock { Text = "FOLDER NAME" };
        if (Application.Current?.TryFindResource("Label") is Style ls) lblName.Style = ls;
        root.Children.Add(lblName);

        var nameBox = new TextBox { Text = initialName, Margin = new Thickness(0, 0, 0, 12) };
        root.Children.Add(nameBox);

        var lblCol = new TextBlock { Text = "FOLDER COLOR" };
        if (Application.Current?.TryFindResource("Label") is Style ls2) lblCol.Style = ls2;
        root.Children.Add(lblCol);

        var colorRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        var hexBox = new TextBox { Text = initialColor, Width = 100, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var colorBtns = new List<(string Hex, Border B)>();
        void SelectColor(string hex)
        {
            SelectedColor = hex;
            hexBox.Text = hex;
            foreach (var (h, b) in colorBtns)
                b.BorderThickness = string.Equals(h, hex, StringComparison.OrdinalIgnoreCase) ? new Thickness(2.5) : new Thickness(1);
        }
        foreach (var hex in WorkspaceMetaStore.PresetColors)
        {
            var swatch = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 6, 4), Cursor = Cursors.Hand,
                Background = WorkspaceUiHelpers.BrushFromHex(hex, Brushes.DodgerBlue),
                BorderBrush = Brushes.White,
                BorderThickness = string.Equals(hex, initialColor, StringComparison.OrdinalIgnoreCase) ? new Thickness(2.5) : new Thickness(1)
            };
            var h = hex;
            swatch.MouseLeftButtonUp += (_, _) => SelectColor(h);
            colorBtns.Add((h, swatch));
            colorRow.Children.Add(swatch);
        }
        hexBox.TextChanged += (_, _) => { if (hexBox.Text.StartsWith('#') && (hexBox.Text.Length is 4 or 7)) SelectedColor = hexBox.Text; };
        colorRow.Children.Add(hexBox);
        root.Children.Add(colorRow);

        var lblIco = new TextBlock { Text = "FOLDER ICON" };
        if (Application.Current?.TryFindResource("Label") is Style ls3) lblIco.Style = ls3;
        root.Children.Add(lblIco);

        var iconFont = Application.Current?.TryFindResource("IconFont") as FontFamily;
        var iconsGrid = new WrapPanel { Margin = new Thickness(0, 0, 0, 16) };
        var iconBorders = new List<(string Key, Border B)>();
        void SelectIcon(string key)
        {
            SelectedIconKey = key;
            foreach (var (k, b) in iconBorders)
                b.SetResourceReference(BorderBrushProperty, string.Equals(k, key, StringComparison.OrdinalIgnoreCase) ? "Accent" : "BorderBrush");
        }
        foreach (var (key, label, glyph) in WorkspaceMetaStore.PresetIcons)
        {
            var tb = new TextBlock { Text = glyph, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (iconFont != null) tb.FontFamily = iconFont;
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            var cell = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 6, 6),
                BorderThickness = new Thickness(1.5), Cursor = Cursors.Hand, ToolTip = label, Child = tb
            };
            cell.SetResourceReference(BackgroundProperty, "Surface");
            var k = key;
            cell.MouseLeftButtonUp += (_, _) => SelectIcon(k);
            iconBorders.Add((k, cell));
            iconsGrid.Children.Add(cell);
        }
        SelectIcon(initialIcon);
        root.Children.Add(iconsGrid);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = WorkspaceUiHelpers.PillBtn("Cancel");
        cancel.Click += (_, _) => DialogResult = false;
        var save = WorkspaceUiHelpers.PillBtn("Save", primary: true);
        save.Margin = new Thickness(0);
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text)) return;
            FolderName = nameBox.Text.Trim();
            DialogResult = true;
        };
        btns.Children.Add(cancel);
        btns.Children.Add(save);
        root.Children.Add(btns);
        Content = root;
    }
}

/// <summary>9Drive In-App File Preview Modal for Images, Text/Code/Logs, and local/cloud files.</summary>
public sealed class NineDrivePreviewDialog : Window
{
    public NineDrivePreviewDialog(string filePath)
    {
        var name = Path.GetFileName(filePath);
        Title = $"{name} · Preview";
        Width = 860;
        Height = 620;
        SizeToContent = SizeToContent.Manual;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Bg");
        SetResourceReference(ForegroundProperty, "Text");

        var root = new DockPanel { Margin = new Thickness(16) };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var openExt = WorkspaceUiHelpers.PillBtn("Open Externally", primary: true);
        openExt.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true }); } catch { } };
        DockPanel.SetDock(openExt, Dock.Right);
        top.Children.Add(openExt);
        var hdr = new TextBlock { Text = name, FontSize = 16, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        hdr.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        top.Children.Add(hdr);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp")
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(filePath, UriKind.Absolute);
                bmp.EndInit();
                var img = new Image { Source = bmp, Stretch = Stretch.Uniform };
                var frame = new Border { Child = img, CornerRadius = new CornerRadius(12), Padding = new Thickness(8), BorderThickness = new Thickness(1) };
                frame.SetResourceReference(BackgroundProperty, "Surface");
                frame.SetResourceReference(BorderBrushProperty, "BorderBrush");
                root.Children.Add(frame);
            }
            catch (Exception ex)
            {
                root.Children.Add(new TextBlock { Text = "Failed to load image preview: " + ex.Message, TextWrapping = TextWrapping.Wrap });
            }
        }
        else if (ext is ".txt" or ".md" or ".json" or ".log" or ".csv" or ".xml" or ".yml" or ".yaml" or ".cs" or ".js" or ".ts" or ".ps1" or ".html" or ".css" or ".ini" or ".conf")
        {
            string text;
            try
            {
                var fi = new FileInfo(filePath);
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                var buf = new char[(int)Math.Min(256 * 1024, Math.Max(1024, fi.Length))];
                int read = sr.Read(buf, 0, buf.Length);
                text = new string(buf, 0, read) + (sr.Peek() >= 0 ? "\n\n[... truncated for preview ...]" : "");
            }
            catch (Exception ex) { text = "Failed to read file: " + ex.Message; }

            var tb = new TextBox
            {
                Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 12.5
            };
            if (Application.Current?.TryFindResource("MonoFont") is FontFamily mf) tb.FontFamily = mf;
            root.Children.Add(tb);
        }
        else
        {
            var note = new TextBlock
            {
                Text = $"Preview for '{ext}' files is not embedded natively. Click 'Open Externally' or create a Web Share Link (/v/{{id}}) for HTML5 audio/video/PDF streaming.",
                TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            root.Children.Add(note);
        }

        Content = root;
    }
}

/// <summary>9Drive Drag & Drop Multi-File Upload Dialog targeting active folder or specific cloud drive.</summary>
public sealed class NineDriveUploadDialog : Window
{
    public List<string> PickedFiles { get; } = new();
    public string TargetDirectory { get; private set; }

    public NineDriveUploadDialog(string defaultDir, List<(string Label, string Path)> targetChoices)
    {
        Title = "Upload Files";
        TargetDirectory = defaultDir;
        Width = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (Application.Current?.TryFindResource("DialogWindow") is Style ds) Style = ds;

        var root = new StackPanel { Margin = new Thickness(20) };
        var listText = new TextBlock { Text = "Drop files here or click Browse...", TextWrapping = TextWrapping.Wrap, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center };
        listText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var dropZone = new Border
        {
            AllowDrop = true, Height = 120, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(2),
            Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 12), Cursor = Cursors.Hand,
            Child = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                Children = {
                    new TextBlock { Text = "📤 Drag & Drop files here", FontWeight = FontWeights.Bold, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) },
                    listText
                }
            }
        };
        dropZone.SetResourceReference(BackgroundProperty, "Surface2");
        dropZone.SetResourceReference(BorderBrushProperty, "Accent");
        void AddFiles(IEnumerable<string> paths)
        {
            foreach (var p in paths) if (File.Exists(p) && !PickedFiles.Contains(p, StringComparer.OrdinalIgnoreCase)) PickedFiles.Add(p);
            listText.Text = PickedFiles.Count == 0 ? "Drop files here or click Browse..." : $"{PickedFiles.Count} file(s): " + string.Join(", ", PickedFiles.Take(4).Select(Path.GetFileName)) + (PickedFiles.Count > 4 ? "..." : "");
        }
        dropZone.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        dropZone.Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files); };
        dropZone.MouseLeftButtonUp += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = "Select files to upload", Multiselect = true };
            if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
        };
        root.Children.Add(dropZone);

        var lbl = new TextBlock { Text = "DESTINATION FOLDER / ACCOUNT" };
        if (Application.Current?.TryFindResource("Label") is Style ls) lbl.Style = ls;
        root.Children.Add(lbl);

        var combo = new ComboBox { Margin = new Thickness(0, 0, 0, 16) };
        int sel = 0;
        for (int i = 0; i < targetChoices.Count; i++)
        {
            combo.Items.Add(new ComboBoxItem { Content = targetChoices[i].Label, Tag = targetChoices[i].Path });
            if (string.Equals(targetChoices[i].Path.TrimEnd('\\'), defaultDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) sel = i;
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = sel;
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem ci && ci.Tag is string p) TargetDirectory = p; };
        root.Children.Add(combo);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = WorkspaceUiHelpers.PillBtn("Cancel");
        cancel.Click += (_, _) => DialogResult = false;
        var upload = WorkspaceUiHelpers.PillBtn("Upload Files", primary: true);
        upload.Margin = new Thickness(0);
        upload.Click += (_, _) =>
        {
            if (PickedFiles.Count == 0)
            {
                var dlg = new OpenFileDialog { Title = "Select files to upload", Multiselect = true };
                if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
                if (PickedFiles.Count == 0) return;
            }
            DialogResult = true;
        };
        btns.Children.Add(cancel);
        btns.Children.Add(upload);
        root.Children.Add(btns);
        Content = root;
    }
}
