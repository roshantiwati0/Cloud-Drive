using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CloudSSD.App.Gemini;

/// <summary>
/// Function-calling tools that give Gemini the public web when Google's own search tool is refused for the key:
/// a web search and a page reader. The page reader is driven by a model that reads untrusted pages, so it only
/// ever opens public http/https addresses, never this PC or the home network.
/// </summary>
public static class WebResearchTools
{
    public const string SearchToolName = "web_search";
    public const string ReadToolName = "read_web_page";

    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Cloud-SSD";
    private const int MaxSearchResults = 6;
    private const int MaxQueryChars = 300;
    private const int MaxBodyBytes = 1_500_000;
    private const int MaxTextChars = 12000;
    private const int MaxRedirects = 5;
    private const string SearchDownText = "Web search is not reachable right now.";
    private const string NotAllowedText = "Only public http or https web pages can be read.";
    private const string NotFoundText = "This address could not be found.";

    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    private static readonly IReadOnlyList<string> None = Array.Empty<string>();

    private static readonly HashSet<string> TextTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "text/html", "text/plain", "application/xhtml+xml", "application/json", "application/xml", "text/xml", "text/markdown"
    };

    private const RegexOptions RxOptions = RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // Keep these below RegexTimeout: static fields are set in the order they are written.
    private static readonly Regex ResultLinkRx = Rx("""<a\b(?<attrs>[^>]*\bclass\s*=\s*["'][^"']*\bresult__a\b[^"']*["'][^>]*)>(?<text>.*?)</a\s*>""");
    private static readonly Regex SnippetRx = Rx("""<(?<tag>a|div|span|td)\b[^>]*\bclass\s*=\s*["'][^"']*\bresult__snippet\b[^"']*["'][^>]*>(?<text>.*?)</\k<tag>\s*>""");
    private static readonly Regex HrefRx = Rx("""\bhref\s*=\s*(?:"(?<v>[^"]*)"|'(?<v>[^']*)')""");
    private static readonly Regex CommentRx = Rx("""<!--.*?-->""");
    private static readonly Regex BlockRx = Rx("""<(?<tag>script|style|noscript|svg|head)\b[^>]*(?<!/)>.*?</\k<tag>\s*>""");
    private static readonly Regex UnclosedRx = Rx("""<(?:script|style)\b[^>]*>.*""");
    private static readonly Regex BreakRx = Rx("""<br\b[^>]*>|<hr\b[^>]*>|</(?:p|div|h[1-6]|li|ul|ol|dl|dt|dd|tr|table|section|article|header|footer|main|nav|aside|blockquote|pre|figure|figcaption|form|title)\s*>""");
    private static readonly Regex CellRx = Rx("""</t[dh]\s*>""");
    private static readonly Regex TagRx = Rx("""</?[a-z!?][^>]*>""");
    private static readonly Regex TitleRx = Rx("""<title\b[^>]*>(?<text>.*?)</title\s*>""");
    private static readonly Regex InlineSpaceRx = Rx("""[^\S\n]+""");
    private static readonly Regex SpaceRx = Rx("""\s+""");

    private static Regex Rx(string pattern) => new(pattern, RxOptions, RegexTimeout);

    public static object[] FunctionDeclarations { get; } =
    [
        new
        {
            name = SearchToolName,
            description = "Search the public web. Returns titles, addresses and short snippets. Follow up with read_web_page on the most relevant results before answering.",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    query = new { type = "STRING", description = "What to search for, in a few words" }
                },
                required = new[] { "query" }
            }
        },
        new
        {
            name = ReadToolName,
            description = "Read the text of one public web page (http/https).",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    url = new { type = "STRING", description = "Full address of the page, starting with http:// or https://" }
                },
                required = new[] { "url" }
            }
        }
    ];

    /// <summary>Looks up a host name. Tests replace it so they never touch real DNS.</summary>
    internal static Func<string, CancellationToken, Task<IPAddress[]>> ResolveHost { get; set; } =
        (host, ct) => Dns.GetHostAddressesAsync(host, ct);

    public static bool Handles(string name) => name is SearchToolName or ReadToolName;

    /// <summary>Runs one tool. Label is a short line for the UI, Sources are addresses worth showing as sources.
    /// Never throws, except when <paramref name="ct"/> itself is cancelled.</summary>
    public static async Task<(string Label, object Result, IReadOnlyList<string> Sources)> ExecuteAsync(
        HttpClient http, string name, JsonElement args, CancellationToken ct)
    {
        if (name == SearchToolName)
        {
            var query = Cut(CollapseSpaces(GetString(args, "query")), MaxQueryChars);
            var label = $"{SearchToolName}({Cut(query, 40)})";
            if (query.Length == 0) return (label, Error("No search words were given."), None);
            try
            {
                var (result, sources) = await SearchAsync(http, query, ct).ConfigureAwait(false);
                return (label, result, sources);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { return (label, Error(SearchDownText), None); }
        }

        if (name == ReadToolName)
        {
            var url = GetString(args, "url").Trim();
            var host = Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.Host.Length > 0 ? parsed.Host : Cut(url, 40);
            var label = $"{ReadToolName}({host})";
            if (url.Length == 0) return (label, Error("No address was given."), None);
            try
            {
                var (result, sources) = await ReadPageAsync(http, url, ct).ConfigureAwait(false);
                return (label, result, sources);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { return (label, Error("This page could not be opened."), None); }
        }

        return ("unknown", Error("Unknown tool."), None);
    }

    // ---- web_search ----------------------------------------------------------------------------------------------

    private static async Task<(object Result, IReadOnlyList<string> Sources)> SearchAsync(HttpClient http, string query, CancellationToken ct)
    {
        var hits = await SearchDuckDuckGoAsync(http, query, ct).ConfigureAwait(false);
        if (hits.Count > 0)
        {
            var top = hits.Take(MaxSearchResults).ToList();
            object result = new
            {
                query,
                results = top.Select(h => new { title = h.Title, url = h.Url, snippet = h.Snippet }).ToArray()
            };
            IReadOnlyList<string> sources = top.Select(h => h.Url).ToArray();
            return (result, sources);
        }

        var wiki = await SearchWikipediaAsync(http, query, ct).ConfigureAwait(false);
        if (wiki.Count > 0)
        {
            object result = new
            {
                query,
                results = wiki.Select(h => new { title = h.Title, url = h.Url, snippet = h.Snippet }).ToArray(),
                note = "Search engine unavailable; these are Wikipedia results only."
            };
            IReadOnlyList<string> sources = wiki.Select(h => h.Url).ToArray();
            return (result, sources);
        }

        return (Error(SearchDownText), None);
    }

    private static async Task<List<(string Title, string Url, string Snippet)>> SearchDuckDuckGoAsync(
        HttpClient http, string query, CancellationToken ct)
    {
        var html = await GetTextAsync(http, "https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query), ct).ConfigureAwait(false);
        if (html is null) return [];
        try { return ParseDuckDuckGoHtml(html); }
        catch (RegexMatchTimeoutException) { return []; }
    }

    private static async Task<List<(string Title, string Url, string Snippet)>> SearchWikipediaAsync(
        HttpClient http, string query, CancellationToken ct)
    {
        var results = new List<(string Title, string Url, string Snippet)>();
        var address = "https://en.wikipedia.org/w/api.php?action=query&list=search&srsearch=" + Uri.EscapeDataString(query) + "&srlimit=5&format=json";
        var json = await GetTextAsync(http, address, ct).ConfigureAwait(false);
        if (json is null) return results;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return results;
            if (!root.TryGetProperty("query", out var q) || q.ValueKind != JsonValueKind.Object) return results;
            if (!q.TryGetProperty("search", out var search) || search.ValueKind != JsonValueKind.Array) return results;

            foreach (var item in search.EnumerateArray())
            {
                var title = GetString(item, "title");
                if (title.Length == 0) continue;
                var url = "https://en.wikipedia.org/wiki/" + Uri.EscapeDataString(title.Replace(' ', '_'));
                results.Add((title, url, PlainText(GetString(item, "snippet"))));
            }
        }
        catch (JsonException) { }
        catch (RegexMatchTimeoutException) { }
        return results;
    }

    /// <summary>GET a fixed search address. Null when it did not answer 200 in time.</summary>
    private static async Task<string?> GetTextAsync(HttpClient http, string address, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(SearchTimeout);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, address);
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (resp.StatusCode != HttpStatusCode.OK) return null;
            var (text, _) = await ReadLimitedAsync(resp.Content, MaxBodyBytes, cts.Token).ConfigureAwait(false);
            return text;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
    }

    internal static List<(string Title, string Url, string Snippet)> ParseDuckDuckGoHtml(string html)
    {
        var results = new List<(string Title, string Url, string Snippet)>();
        if (string.IsNullOrEmpty(html)) return results;

        var links = ResultLinkRx.Matches(html);
        var snippets = SnippetRx.Matches(html);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < links.Count; i++)
        {
            var link = links[i];
            var href = HrefRx.Match(link.Groups["attrs"].Value);
            if (!href.Success) continue;

            var url = UnwrapDuckDuckGoLink(href.Groups["v"].Value);
            if (url is null) continue;
            var title = PlainText(link.Groups["text"].Value);
            if (title.Length == 0 || !seen.Add(url)) continue;

            // The snippet of a result sits between its title link and the next title link.
            var end = i + 1 < links.Count ? links[i + 1].Index : html.Length;
            var snippet = "";
            foreach (Match s in snippets)
            {
                if (s.Index < link.Index) continue;
                if (s.Index >= end) break;
                snippet = PlainText(s.Groups["text"].Value);
                break;
            }

            results.Add((title, url, snippet));
        }

        return results;
    }

    /// <summary>DuckDuckGo wraps a hit as //duckduckgo.com/l/?uddg=&lt;real address&gt;. Null for ads and inner links.</summary>
    private static string? UnwrapDuckDuckGoLink(string href)
    {
        var link = WebUtility.HtmlDecode(href).Trim();
        if (link.StartsWith("//", StringComparison.Ordinal)) link = "https:" + link;
        else if (link.StartsWith('/')) link = "https://duckduckgo.com" + link;

        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || !IsHttp(uri)) return null;

        var isDuck = uri.Host.Equals("duckduckgo.com", StringComparison.OrdinalIgnoreCase)
                     || uri.Host.EndsWith(".duckduckgo.com", StringComparison.OrdinalIgnoreCase);
        if (!isDuck) return uri.AbsoluteUri;

        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!part.StartsWith("uddg=", StringComparison.Ordinal)) continue;
            var real = Uri.UnescapeDataString(part["uddg=".Length..]);
            return Uri.TryCreate(real, UriKind.Absolute, out var target) && IsHttp(target) ? target.AbsoluteUri : null;
        }

        return null;
    }

    // ---- read_web_page -------------------------------------------------------------------------------------------

    private static async Task<(object Result, IReadOnlyList<string> Sources)> ReadPageAsync(HttpClient http, string url, CancellationToken ct)
    {
        if (!IsPublicHttpUrl(url, out var start)) return (Error(NotAllowedText), None);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(PageTimeout);
        try
        {
            var current = start;
            for (var hop = 0; ; hop++)
            {
                var refusal = await CheckResolvedAsync(current, cts.Token).ConfigureAwait(false);
                if (refusal != null) return (Error(refusal), None);

                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,text/plain;q=0.9,*/*;q=0.5");
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);

                // The client may have followed redirects on its own: check where we really ended up before reading.
                var final = resp.RequestMessage?.RequestUri ?? current;
                if (final != current)
                {
                    if (!final.IsAbsoluteUri || !IsPublicHttpUrl(final.AbsoluteUri, out var landed)) return (Error(NotAllowedText), None);
                    refusal = await CheckResolvedAsync(landed, cts.Token).ConfigureAwait(false);
                    if (refusal != null) return (Error(refusal), None);
                    final = landed;
                }

                // A client that does not follow redirects: follow them here, one checked step at a time.
                var status = (int)resp.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    var location = resp.Headers.Location;
                    if (location is null || hop >= MaxRedirects) return (Error("This page keeps redirecting and could not be opened."), None);
                    var next = location.IsAbsoluteUri ? location : new Uri(final, location);
                    if (!IsPublicHttpUrl(next.AbsoluteUri, out var nextUri)) return (Error(NotAllowedText), None);
                    current = nextUri;
                    continue;
                }

                if (!resp.IsSuccessStatusCode) return (Error($"The page answered with an error ({status})."), None);

                var mediaType = resp.Content.Headers.ContentType?.MediaType?.Trim().ToLowerInvariant() ?? "";
                if (!TextTypes.Contains(mediaType))
                    return (Error($"This address is not a text page ({(mediaType.Length == 0 ? "unknown type" : mediaType)})."), None);

                var (body, bodyCut) = await ReadLimitedAsync(resp.Content, MaxBodyBytes, cts.Token).ConfigureAwait(false);

                var isHtml = mediaType is "text/html" or "application/xhtml+xml";
                var title = isHtml ? ExtractTitle(body) : "";
                var full = isHtml ? ReadableText(body) : body.Trim();
                if (full.Length == 0) return (Error("This page has no readable text (it may need JavaScript)."), None);

                var text = Cut(full, MaxTextChars);
                var address = final.AbsoluteUri;
                object result = new { url = address, title, text, truncated = bodyCut || text.Length < full.Length };
                IReadOnlyList<string> sources = new[] { address };
                return (result, sources);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return (Error("The page took too long to answer."), None); }
        catch (Exception) { return (Error("This page could not be opened."), None); }
    }

    /// <summary>Looks the host up and refuses it when any of its addresses is not public. Null means allowed.</summary>
    private static async Task<string?> CheckResolvedAsync(Uri uri, CancellationToken ct)
    {
        // A literal IP was already judged by IsPublicHttpUrl.
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6) return null;

        IPAddress[] addresses;
        try { addresses = await ResolveHost(uri.IdnHost, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return NotFoundText; }

        if (addresses is null || addresses.Length == 0) return NotFoundText;
        return addresses.All(IsPublicAddress) ? null : NotAllowedText;
    }

    /// <summary>Syntax and literal-IP check only, no DNS: http/https, not localhost, not a non-public IP.</summary>
    internal static bool IsPublicHttpUrl(string url, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed) || !IsHttp(parsed)) return false;

        var host = parsed.DnsSafeHost.Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0) return false;
        if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal)) return false;

        // Drop an IPv6 zone ("fe80::1%eth0") before parsing.
        var zone = host.IndexOf('%');
        var literal = zone >= 0 ? host[..zone] : host;
        if (IPAddress.TryParse(literal, out var ip) && !IsPublicAddress(ip)) return false;

        uri = parsed;
        return true;
    }

    /// <summary>False for loopback, private, link-local, CGNAT, unique-local, multicast, unspecified and reserved
    /// addresses, also when they are wrapped inside an IPv6 address.</summary>
    internal static bool IsPublicAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();

        if (ip.AddressFamily == AddressFamily.InterNetwork) return IsPublicV4(b[0], b[1], b[2]);
        if (ip.AddressFamily != AddressFamily.InterNetworkV6 || b.Length != 16) return false;

        if (b.Take(12).All(x => x == 0)) return false;               // ::, ::1 and the old ::a.b.c.d form
        if ((b[0] & 0xFE) == 0xFC) return false;                     // fc00::/7 unique-local
        if (b[0] == 0xFE && (b[1] & 0x80) == 0x80) return false;     // fe80::/10 link-local, fec0::/10 site-local
        if (b[0] == 0xFF) return false;                              // multicast
        if (b[0] == 0x20 && b[1] == 0x02) return IsPublicV4(b[2], b[3], b[4]);   // 6to4 carries an IPv4 address
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b.Skip(4).Take(8).All(x => x == 0))
            return IsPublicV4(b[12], b[13], b[14]);                  // NAT64 carries an IPv4 address
        return true;
    }

    private static bool IsPublicV4(byte a, byte b, byte c)
    {
        if (a == 0 || a == 10 || a == 127) return false;             // this network, private, loopback
        if (a == 100 && (b & 0xC0) == 64) return false;              // 100.64.0.0/10 CGNAT
        if (a == 169 && b == 254) return false;                      // link-local
        if (a == 172 && (b & 0xF0) == 16) return false;              // 172.16.0.0/12 private
        if (a == 192 && b == 168) return false;                      // private
        if (a == 192 && b == 0 && c == 0) return false;              // 192.0.0.0/24 protocol use
        if (a == 198 && (b & 0xFE) == 18) return false;              // 198.18.0.0/15 test networks
        if (a >= 224) return false;                                  // multicast, reserved, broadcast
        return true;
    }

    // ---- text helpers --------------------------------------------------------------------------------------------

    /// <summary>The readable text of an HTML page: no scripts, styles or tags, one line per block, cut to maxChars.</summary>
    internal static string ExtractReadableText(string html, int maxChars) => Cut(ReadableText(html), maxChars);

    private static string ReadableText(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";

        var text = CommentRx.Replace(html, " ");
        text = BlockRx.Replace(text, " ");
        text = UnclosedRx.Replace(text, " ");   // a script or style cut off by the size limit
        text = BreakRx.Replace(text, "\n");
        text = CellRx.Replace(text, " ");
        text = TagRx.Replace(text, "");
        text = WebUtility.HtmlDecode(text);
        text = InlineSpaceRx.Replace(text.Replace("\r", "\n"), " ");

        var sb = new StringBuilder(text.Length);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
        }
        return sb.ToString();
    }

    private static string ExtractTitle(string html)
    {
        var m = TitleRx.Match(html);
        return m.Success ? Cut(PlainText(m.Groups["text"].Value), 200) : "";
    }

    /// <summary>A small piece of HTML as one line of plain text.</summary>
    private static string PlainText(string html) => CollapseSpaces(WebUtility.HtmlDecode(TagRx.Replace(html, "")));

    private static string CollapseSpaces(string text) => SpaceRx.Replace(text, " ").Trim();

    private static string Cut(string text, int max)
    {
        if (max <= 0) return "";
        if (text.Length <= max) return text;
        if (char.IsHighSurrogate(text[max - 1])) max--;   // do not split a character in two
        return text[..max];
    }

    /// <summary>Reads at most maxBytes of a body as text. Truncated is true when there was more.</summary>
    private static async Task<(string Text, bool Truncated)> ReadLimitedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        var truncated = false;

        while (true)
        {
            var room = maxBytes - (int)buffer.Length;
            if (room <= 0)
            {
                truncated = await stream.ReadAsync(chunk.AsMemory(0, 1), ct).ConfigureAwait(false) > 0;
                break;
            }

            var n = await stream.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, room)), ct).ConfigureAwait(false);
            if (n == 0) break;
            buffer.Write(chunk, 0, n);
        }

        var encoding = Encoding.UTF8;
        var charset = content.Headers.ContentType?.CharSet?.Trim('"', '\'', ' ');
        if (!string.IsNullOrEmpty(charset))
        {
            try { encoding = Encoding.GetEncoding(charset); }
            catch (ArgumentException) { }   // unknown charset: stay with UTF-8
        }

        return (encoding.GetString(buffer.GetBuffer(), 0, (int)buffer.Length), truncated);
    }

    private static bool IsHttp(Uri uri) => uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    private static string GetString(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    private static object Error(string message) => new { error = message };
}
