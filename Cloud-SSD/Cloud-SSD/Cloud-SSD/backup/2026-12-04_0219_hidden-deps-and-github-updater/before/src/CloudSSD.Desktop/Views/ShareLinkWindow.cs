using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CloudSSD.App;
using CloudSSD.Core;

namespace CloudSSD.Desktop.Views;

/// <summary>
/// Creates, copies, previews, and revokes LAN/tailnet public share links (/v/&lt;id&gt; web viewer &amp; /s/&lt;id&gt; raw download)
/// without exposing pairing credentials.
/// </summary>
public sealed class ShareLinkWindow : Window
{
    private readonly AppHost _host;
    private readonly string? _filePath;
    private readonly ComboBox _expiryBox = new();
    private readonly ComboBox _maxDlBox = new();
    private readonly TextBox _viewerUrlBox = new() { IsReadOnly = true };
    private readonly TextBox _directUrlBox = new() { IsReadOnly = true };
    private readonly StackPanel _resultPanel = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    private readonly ListBox _linksList = new() { MinHeight = 140, MaxHeight = 220 };
    private readonly TextBlock _status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

    public ShareLinkWindow(AppHost host, string? filePath = null)
    {
        _host = host;
        _filePath = !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath) ? filePath : null;
        Title = _filePath is null ? "Shared Links Manager" : $"Share Link — {Path.GetFileName(_filePath)}";
        Width = 640;
        Height = _filePath is null ? 460 : 580;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (Application.Current?.TryFindResource("DialogWindow") is Style dlg) Style = dlg;

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(new TextBlock
        {
            Text = _filePath is null ? "Manage Active Share Links" : "Create Public Share Link",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        var sub = new TextBlock
        {
            Text = _filePath is null
                ? "Links created here work on your Wi-Fi or Tailscale network without sharing your pairing key."
                : $"{Path.GetFileName(_filePath)} ({ByteSize.Format(new FileInfo(_filePath).Length)}) — viewable in any browser or downloadable directly.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        root.Children.Add(sub);

        if (_filePath != null)
        {
            var optsGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            optsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            optsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var expStack = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            expStack.Children.Add(new TextBlock { Text = "EXPIRES AFTER", FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            _expiryBox.Items.Add(new ComboBoxItem { Content = "1 hour", Tag = 1.0 });
            _expiryBox.Items.Add(new ComboBoxItem { Content = "6 hours", Tag = 6.0 });
            _expiryBox.Items.Add(new ComboBoxItem { Content = "24 hours", Tag = 24.0 });
            _expiryBox.Items.Add(new ComboBoxItem { Content = "3 days", Tag = 72.0 });
            _expiryBox.Items.Add(new ComboBoxItem { Content = "7 days", Tag = 168.0 });
            _expiryBox.Items.Add(new ComboBoxItem { Content = "30 days", Tag = 720.0 });
            _expiryBox.SelectedIndex = 2;
            expStack.Children.Add(_expiryBox);
            optsGrid.Children.Add(expStack);

            var maxStack = new StackPanel();
            maxStack.Children.Add(new TextBlock { Text = "DOWNLOAD LIMIT", FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            _maxDlBox.Items.Add(new ComboBoxItem { Content = "Unlimited", Tag = 0 });
            _maxDlBox.Items.Add(new ComboBoxItem { Content = "1 download (burn after reading)", Tag = 1 });
            _maxDlBox.Items.Add(new ComboBoxItem { Content = "3 downloads", Tag = 3 });
            _maxDlBox.Items.Add(new ComboBoxItem { Content = "10 downloads", Tag = 10 });
            _maxDlBox.Items.Add(new ComboBoxItem { Content = "25 downloads", Tag = 25 });
            _maxDlBox.SelectedIndex = 0;
            maxStack.Children.Add(_maxDlBox);
            Grid.SetColumn(maxStack, 1);
            optsGrid.Children.Add(maxStack);

            root.Children.Add(optsGrid);

            var createBtn = new Button { Content = "Create Share Link", Padding = new Thickness(14, 8, 14, 8), HorizontalAlignment = HorizontalAlignment.Left };
            if (Application.Current?.TryFindResource("Primary") is Style pri) createBtn.Style = pri;
            createBtn.Click += (_, _) => CreateLink();
            root.Children.Add(createBtn);

            // Result panel (shown after link creation)
            _resultPanel.Children.Add(MakeCopyRow("WEB VIEWER URL (preview video, photos, PDF, code)", _viewerUrlBox, openPreview: true));
            _resultPanel.Children.Add(MakeCopyRow("DIRECT DOWNLOAD URL", _directUrlBox, openPreview: false));
            root.Children.Add(_resultPanel);
        }

        _status.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        root.Children.Add(_status);

        root.Children.Add(new TextBlock
        {
            Text = "EXISTING LINKS",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 14, 0, 6)
        });
        _linksList.SetResourceReference(BackgroundProperty, "Surface");
        _linksList.SetResourceReference(ForegroundProperty, "Text");
        _linksList.SetResourceReference(BorderBrushProperty, "BorderBrush");
        root.Children.Add(_linksList);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var close = new Button { Content = "Close", IsCancel = true, Padding = new Thickness(14, 6, 14, 6) };
        close.Click += (_, _) => Close();
        footer.Children.Add(close);
        root.Children.Add(footer);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        ReloadLinks();
    }

    private UIElement MakeCopyRow(string label, TextBox box, bool openPreview)
    {
        var wrap = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
        var lbl = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 3) };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        wrap.Children.Add(lbl);

        var dock = new DockPanel();
        if (openPreview)
        {
            var openBtn = new Button { Content = "Preview", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0) };
            openBtn.Click += (_, _) => OpenUrl(box.Text);
            DockPanel.SetDock(openBtn, Dock.Right);
            dock.Children.Add(openBtn);
        }
        var copyBtn = new Button { Content = "Copy", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0) };
        copyBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(box.Text)) return;
            Clipboard.SetText(box.Text);
            _status.Text = "Copied link to clipboard.";
        };
        DockPanel.SetDock(copyBtn, Dock.Right);
        dock.Children.Add(copyBtn);
        dock.Children.Add(box);
        wrap.Children.Add(dock);
        return wrap;
    }

    private void CreateLink()
    {
        if (_filePath is null) return;
        if (!_host.MobileBridge.IsRunning)
        {
            if (_host.Settings.MobileBridge.Enabled) _host.MobileBridge.Start();
            if (!_host.MobileBridge.IsRunning)
            {
                _status.Text = "Start the Mobile Bridge first (Phone -> Switch bridge on) so other devices can open share links.";
                return;
            }
        }

        double hours = (_expiryBox.SelectedItem as ComboBoxItem)?.Tag is double h ? h : 24;
        int maxVal = (_maxDlBox.SelectedItem as ComboBoxItem)?.Tag is int m ? m : 0;
        var details = _host.MobileBridge.CreateShareLinkDetails(_filePath, TimeSpan.FromHours(hours), maxVal > 0 ? maxVal : null);
        if (details is null)
        {
            _status.Text = "Could not create share link (verify the file exists).";
            return;
        }

        _viewerUrlBox.Text = details.ViewerUrl;
        _directUrlBox.Text = details.DirectUrl;
        _resultPanel.Visibility = Visibility.Visible;
        try { Clipboard.SetText(details.ViewerUrl); } catch { }
        _status.Text = "Share link created and Web Viewer URL copied to clipboard.";
        ReloadLinks();
    }

    private void ReloadLinks()
    {
        _linksList.Items.Clear();
        var links = _host.MobileBridge.GetShareLinksSnapshot();
        if (links.Count == 0)
        {
            var empty = new ListBoxItem { Content = "No share links created yet.", IsEnabled = false };
            empty.SetResourceReference(ForegroundProperty, "Muted");
            _linksList.Items.Add(empty);
            return;
        }

        foreach (var l in links)
        {
            var row = new DockPanel();
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            if (l.Usable)
            {
                var copy = new Button { Content = "Copy", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 4, 0) };
                if (Application.Current?.TryFindResource("Ghost") is Style g1) copy.Style = g1;
                copy.Click += (_, _) => { Clipboard.SetText(l.ViewerUrl); _status.Text = $"Copied {l.ViewerUrl}"; };

                var view = new Button { Content = "View", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 4, 0) };
                if (Application.Current?.TryFindResource("Ghost") is Style g2) view.Style = g2;
                view.Click += (_, _) => OpenUrl(l.ViewerUrl);

                var rev = new Button { Content = "Revoke", Padding = new Thickness(8, 3, 8, 3) };
                if (Application.Current?.TryFindResource("Ghost") is Style g3) rev.Style = g3;
                rev.Click += (_, _) =>
                {
                    _host.MobileBridge.Shares.RevokeLink(l.Id);
                    _status.Text = $"Revoked share link for {l.Name}.";
                    ReloadLinks();
                };

                btns.Children.Add(copy);
                btns.Children.Add(view);
                btns.Children.Add(rev);
            }
            DockPanel.SetDock(btns, Dock.Right);
            row.Children.Add(btns);

            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = l.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            string state = l.Revoked ? "Revoked" : !l.Usable ? "Expired / Limit reached" : $"Active · expires {l.ExpiresAt.LocalDateTime:dd MMM HH:mm}";
            string counts = l.MaxDownloads is { } mx ? $"{l.Downloads}/{mx} downloads" : $"{l.Downloads} downloads";
            var cap = new TextBlock { Text = $"{state} · {counts}", FontSize = 11.5 };
            cap.SetResourceReference(TextBlock.ForegroundProperty, l.Usable ? "Muted" : "Danger");
            info.Children.Add(cap);
            row.Children.Add(info);

            _linksList.Items.Add(new ListBoxItem { Content = row, Padding = new Thickness(8, 6, 8, 6), HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
    }

    private static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
