using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace CloudSSD.Desktop.Controls;

/// <summary>
/// Shows a model's answer in a TextBlock the way it was meant to look: the answers come as Markdown, and shown as
/// plain text they are full of ** and # marks. Handles what chat answers actually use (headings, bold, italic,
/// inline code, code blocks, bullet lists, links); anything else is shown as written. Use:
/// <c>&lt;TextBlock c:MarkdownText.Text="{Binding Text}" /&gt;</c>.
/// </summary>
public static class MarkdownText
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(MarkdownText), new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject o) => (string?)o.GetValue(TextProperty);
    public static void SetText(DependencyObject o, string? value) => o.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb) return;
        tb.Inlines.Clear();
        foreach (var inline in Build(e.NewValue as string ?? ""))
            tb.Inlines.Add(inline);
    }

    /// <summary>The inlines for a Markdown text. Public so it can be checked without a window.</summary>
    public static List<Inline> Build(string markdown)
    {
        var result = new List<Inline>();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var inCode = false;
        var code = new StringBuilder();
        var first = true;

        void NewLine()
        {
            if (!first) result.Add(new LineBreak());
            first = false;
        }

        foreach (var raw in lines)
        {
            var trimmed = raw.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (inCode)
                {
                    NewLine();
                    result.Add(CodeRun(code.ToString().TrimEnd('\n')));
                    code.Clear();
                }
                inCode = !inCode;
                continue;
            }
            if (inCode)
            {
                code.Append(raw).Append('\n');
                continue;
            }

            NewLine();
            if (trimmed.Length == 0) continue;

            // # Heading
            var hashes = 0;
            while (hashes < trimmed.Length && hashes < 6 && trimmed[hashes] == '#') hashes++;
            if (hashes > 0 && hashes < trimmed.Length && trimmed[hashes] == ' ')
            {
                var head = new Bold();
                AddInline(head.Inlines, trimmed[(hashes + 1)..].Trim());
                head.FontSize = hashes switch { 1 => 18, 2 => 16, _ => 14.5 };
                result.Add(head);
                continue;
            }

            // - item / * item
            if (trimmed.Length > 2 && trimmed[0] is '*' or '-' or '+' && trimmed[1] == ' ')
            {
                var indent = raw.Length - trimmed.Length;
                var span = new Span();
                span.Inlines.Add(new Run(new string(' ', indent * 2) + "  •  "));
                AddInline(span.Inlines, trimmed[2..]);
                result.Add(span);
                continue;
            }

            // --- rule
            if (trimmed.Length >= 3 && trimmed.All(c => c is '-' or '*' or '_'))
            {
                result.Add(new Run("────────────────"));
                continue;
            }

            var line = new Span();
            AddInline(line.Inlines, raw);
            result.Add(line);
        }

        // A code block still open (an answer that is still arriving, or was cut off): show what there is.
        if (inCode && code.Length > 0)
        {
            NewLine();
            result.Add(CodeRun(code.ToString().TrimEnd('\n')));
        }
        return result;
    }

    private static void AddInline(InlineCollection target, string text)
    {
        var plain = new StringBuilder();
        void Flush()
        {
            if (plain.Length == 0) return;
            target.Add(new Run(plain.ToString()));
            plain.Clear();
        }

        var i = 0;
        while (i < text.Length)
        {
            var ch = text[i];

            // `code`
            if (ch == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    target.Add(CodeRun(text[(i + 1)..end]));
                    i = end + 1;
                    continue;
                }
            }

            // **bold**
            if (ch == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    Flush();
                    var bold = new Bold();
                    AddInline(bold.Inlines, text[(i + 2)..end]);
                    target.Add(bold);
                    i = end + 2;
                    continue;
                }
            }

            // *italic*  (a lone * with a space after it is a multiplication sign or a bullet, not a mark)
            if (ch == '*' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && text[i + 1] != '*')
            {
                var end = text.IndexOf('*', i + 1);
                if (end > i + 1 && !char.IsWhiteSpace(text[end - 1]))
                {
                    Flush();
                    var italic = new Italic();
                    AddInline(italic.Inlines, text[(i + 1)..end]);
                    target.Add(italic);
                    i = end + 1;
                    continue;
                }
            }

            // [text](https://...)
            if (ch == '[')
            {
                var close = text.IndexOf(']', i + 1);
                if (close > i && close + 1 < text.Length && text[close + 1] == '(')
                {
                    var end = text.IndexOf(')', close + 2);
                    if (end > close)
                    {
                        var url = text[(close + 2)..end].Trim();
                        if (IsWebLink(url))
                        {
                            Flush();
                            target.Add(Link(text[(i + 1)..close], url));
                            i = end + 1;
                            continue;
                        }
                    }
                }
            }

            // a bare https://... address
            if (ch == 'h' && (text.AsSpan(i).StartsWith("https://") || text.AsSpan(i).StartsWith("http://")))
            {
                var end = i;
                while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ')' and not '>' and not '"' and not '<') end++;
                var url = text[i..end].TrimEnd('.', ',', ';', ':', '!', '?');
                if (IsWebLink(url))
                {
                    Flush();
                    target.Add(Link(url, url));
                    i += url.Length;
                    continue;
                }
            }

            plain.Append(ch);
            i++;
        }
        Flush();
    }

    private static bool IsWebLink(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";

    private static Run CodeRun(string text)
    {
        var run = new Run(text) { FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New") };
        run.SetResourceReference(TextElement.BackgroundProperty, "Surface2");
        return run;
    }

    private static Hyperlink Link(string text, string url)
    {
        var link = new Hyperlink(new Run(text)) { NavigateUri = new Uri(url), ToolTip = url };
        link.SetResourceReference(TextElement.ForegroundProperty, "Accent");
        link.RequestNavigate += (_, e) =>
        {
            e.Handled = true;
            Open(e.Uri.AbsoluteUri);
        };
        return link;
    }

    /// <summary>Opens a web address in the user's browser. Only http and https: an answer can contain any text.</summary>
    public static void Open(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !IsWebLink(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
