using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CloudSSD.App.Gemini;
using Xunit;

namespace CloudSSD.Tests;

/// <summary>
/// The chat's own web tools (search + page reader). No test here touches the real internet or real DNS.
/// One collection, because some tests replace the static host lookup.
/// </summary>
[Collection("WebResearch")]
public sealed class WebResearchToolsTests
{
    private const string DuckSample = """
        <div class="result results_links results_links_deep web-result">
          <div class="links_main links_deep result__body">
            <h2 class="result__title">
              <a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Frclone.org%2Fdownloads%2F&amp;rut=abc123">Rclone <b>downloads</b></a>
            </h2>
            <a class="result__snippet" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Frclone.org%2Fdownloads%2F&amp;rut=abc123">The latest <b>rclone</b> release &amp; older versions.</a>
          </div>
        </div>
        <div class="result results_links results_links_deep web-result">
          <div class="links_main links_deep result__body">
            <h2 class="result__title">
              <a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fgithub.com%2Frclone%2Frclone%3Ftab%3Dreadme&amp;rut=def456">GitHub - rclone/rclone</a>
            </h2>
            <a class="result__snippet" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fgithub.com%2Frclone%2Frclone%3Ftab%3Dreadme&amp;rut=def456">Sync files to cloud storage.</a>
          </div>
        </div>
        """;

    // ---- declarations --------------------------------------------------------------------------------------------

    [Fact]
    public void Two_tools_are_declared_and_handled()
    {
        var json = JsonSerializer.Serialize(WebResearchTools.FunctionDeclarations);

        Assert.Equal(2, WebResearchTools.FunctionDeclarations.Length);
        Assert.Contains("\"name\":\"web_search\"", json);
        Assert.Contains("\"name\":\"read_web_page\"", json);
        Assert.True(WebResearchTools.Handles("web_search"));
        Assert.True(WebResearchTools.Handles("read_web_page"));
        Assert.False(WebResearchTools.Handles("list_cloud_folder"));
    }

    [Fact]
    public async Task Unknown_tool_gives_an_error_and_no_request()
    {
        var handler = new Stub(_ => Html("<p>x</p>"));
        using var http = new HttpClient(handler);

        var (label, result, sources) = await WebResearchTools.ExecuteAsync(http, "delete_everything", Args(new { }), CancellationToken.None);

        Assert.Equal("unknown", label);
        Assert.Equal("Unknown tool.", ToJson(result).GetProperty("error").GetString());
        Assert.Empty(sources);
        Assert.Equal(0, handler.Calls);
    }

    // ---- web_search ----------------------------------------------------------------------------------------------

    [Fact]
    public void DuckDuckGo_page_parses_to_title_real_address_and_snippet()
    {
        var hits = WebResearchTools.ParseDuckDuckGoHtml(DuckSample);

        Assert.Equal(2, hits.Count);
        Assert.Equal("Rclone downloads", hits[0].Title);
        Assert.Equal("https://rclone.org/downloads/", hits[0].Url);
        Assert.Equal("The latest rclone release & older versions.", hits[0].Snippet);
        Assert.Equal("GitHub - rclone/rclone", hits[1].Title);
        Assert.Equal("https://github.com/rclone/rclone?tab=readme", hits[1].Url);
        Assert.Equal("Sync files to cloud storage.", hits[1].Snippet);
    }

    [Fact]
    public async Task Web_search_asks_DuckDuckGo_and_returns_hits_as_sources()
    {
        Uri? asked = null;
        string agent = "";
        var handler = new Stub(req =>
        {
            asked = req.RequestUri;
            agent = string.Join(" ", req.Headers.GetValues("User-Agent"));
            return Html(DuckSample);
        });
        using var http = new HttpClient(handler);

        var (label, result, sources) = await WebResearchTools.ExecuteAsync(
            http, "web_search", Args(new { query = "rclone latest version" }), CancellationToken.None);

        Assert.Equal("web_search(rclone latest version)", label);
        Assert.NotNull(asked);
        Assert.Equal("html.duckduckgo.com", asked!.Host);
        Assert.Contains("q=rclone%20latest%20version", asked.Query);
        Assert.Contains("Cloud-SSD", agent);
        Assert.Equal(1, handler.Calls);

        var json = ToJson(result);
        Assert.Equal("rclone latest version", json.GetProperty("query").GetString());
        var results = json.GetProperty("results");
        Assert.Equal(2, results.GetArrayLength());
        Assert.Equal("Rclone downloads", results[0].GetProperty("title").GetString());
        Assert.Equal("https://rclone.org/downloads/", results[0].GetProperty("url").GetString());
        Assert.False(json.TryGetProperty("note", out _));

        Assert.Equal(2, sources.Count);
        Assert.Contains("https://rclone.org/downloads/", sources);
        Assert.Contains("https://github.com/rclone/rclone?tab=readme", sources);
    }

    [Fact]
    public async Task Long_query_is_cut_to_40_chars_in_the_label()
    {
        var handler = new Stub(_ => Html(DuckSample));
        using var http = new HttpClient(handler);
        var query = new string('a', 60);

        var (label, _, _) = await WebResearchTools.ExecuteAsync(http, "web_search", Args(new { query }), CancellationToken.None);

        Assert.Equal("web_search(" + new string('a', 40) + ")", label);
    }

    [Theory]
    [InlineData(true)]    // DuckDuckGo answers 202 (its "try again later" page)
    [InlineData(false)]   // DuckDuckGo answers 200 but with no results in the page
    public async Task Web_search_falls_back_to_Wikipedia(bool duckAnswers202)
    {
        var handler = new Stub(req =>
        {
            if (req.RequestUri!.Host.Contains("duckduckgo"))
                return duckAnswers202 ? new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("") } : Html("<html><body>No results.</body></html>");

            Assert.Equal("en.wikipedia.org", req.RequestUri.Host);
            return JsonReply(new
            {
                query = new
                {
                    search = new[]
                    {
                        new { title = "Cloud storage", snippet = "<span class=\"searchmatch\">Cloud</span> storage is a model of data storage" }
                    }
                }
            });
        });
        using var http = new HttpClient(handler);

        var (_, result, sources) = await WebResearchTools.ExecuteAsync(
            http, "web_search", Args(new { query = "cloud storage" }), CancellationToken.None);

        var json = ToJson(result);
        Assert.Equal("Search engine unavailable; these are Wikipedia results only.", json.GetProperty("note").GetString());
        var first = json.GetProperty("results")[0];
        Assert.Equal("Cloud storage", first.GetProperty("title").GetString());
        Assert.Equal("https://en.wikipedia.org/wiki/Cloud_storage", first.GetProperty("url").GetString());
        Assert.Equal("Cloud storage is a model of data storage", first.GetProperty("snippet").GetString());
        Assert.Equal("https://en.wikipedia.org/wiki/Cloud_storage", Assert.Single(sources));
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Web_search_says_so_when_both_engines_are_down()
    {
        var handler = new Stub(req =>
        {
            if (req.RequestUri!.Host.Contains("duckduckgo")) throw new HttpRequestException("no network");
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("") };
        });
        using var http = new HttpClient(handler);

        var (_, result, sources) = await WebResearchTools.ExecuteAsync(
            http, "web_search", Args(new { query = "anything" }), CancellationToken.None);

        Assert.Equal("Web search is not reachable right now.", ToJson(result).GetProperty("error").GetString());
        Assert.Empty(sources);
        Assert.Equal(2, handler.Calls);
    }

    // ---- page text -----------------------------------------------------------------------------------------------

    [Fact]
    public void Readable_text_drops_script_and_style_and_keeps_paragraphs()
    {
        const string html =
            "<html><head><title>T</title><style>.a{b:c}</style></head><body><!-- hidden note -->" +
            "<script>alert('x')</script><p>First &amp; foremost.</p><p>Second   paragraph<br>next line</p>" +
            "<noscript>enable js</noscript></body></html>";

        var text = WebResearchTools.ExtractReadableText(html, 1000);

        Assert.Equal("First & foremost.\nSecond paragraph\nnext line", text);
        Assert.DoesNotContain("alert", text);
        Assert.DoesNotContain("b:c", text);
        Assert.DoesNotContain("hidden note", text);
        Assert.DoesNotContain("enable js", text);
    }

    [Fact]
    public void Readable_text_is_cut_to_the_limit()
    {
        Assert.Equal("abcd", WebResearchTools.ExtractReadableText("<p>abcdefghij</p>", 4));
    }

    // ---- which addresses may be read -----------------------------------------------------------------------------

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.1", false)]
    [InlineData("192.168.1.5", false)]
    [InlineData("169.254.1.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("::ffff:192.168.1.5", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("1.1.1.1", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("100.128.0.1", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void Only_public_addresses_count_as_public(string ip, bool expected)
    {
        Assert.Equal(expected, WebResearchTools.IsPublicAddress(IPAddress.Parse(ip)));
    }

    [Theory]
    [InlineData("http://192.168.1.10/", false)]
    [InlineData("http://localhost:8080/", false)]
    [InlineData("http://LOCALHOST./", false)]
    [InlineData("http://[::1]:5000/", false)]
    [InlineData("file:///c:/x", false)]
    [InlineData("ftp://example.com/file.txt", false)]
    [InlineData("not an address", false)]
    [InlineData("", false)]
    [InlineData("https://example.com/page?x=1", true)]
    [InlineData("http://8.8.8.8/", true)]
    public void Address_check_allows_only_public_http_addresses(string url, bool expected)
    {
        var ok = WebResearchTools.IsPublicHttpUrl(url, out var uri);

        Assert.Equal(expected, ok);
        Assert.Equal(expected, uri != null);
    }

    [Theory]
    [InlineData("http://192.168.1.10/")]
    [InlineData("http://localhost:8080/")]
    [InlineData("file:///c:/x")]
    public async Task Read_web_page_refuses_local_addresses_without_any_request(string url)
    {
        var handler = new Stub(_ => Html("<p>secret</p>"));
        using var http = new HttpClient(handler);
        var lookups = 0;

        await WithResolver((_, _) => { lookups++; return Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }); }, async () =>
        {
            var (_, result, sources) = await WebResearchTools.ExecuteAsync(http, "read_web_page", Args(new { url }), CancellationToken.None);

            Assert.True(ToJson(result).TryGetProperty("error", out _));
            Assert.Empty(sources);
        });

        Assert.Equal(0, handler.Calls);
        Assert.Equal(0, lookups);
    }

    [Fact]
    public async Task Read_web_page_refuses_a_public_looking_name_that_points_into_the_home_network()
    {
        var handler = new Stub(_ => Html("<p>router admin</p>"));
        using var http = new HttpClient(handler);
        string? asked = null;

        await WithResolver((host, _) => { asked = host; return Task.FromResult(new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.5") }); }, async () =>
        {
            var (label, result, sources) = await WebResearchTools.ExecuteAsync(
                http, "read_web_page", Args(new { url = "https://innocent.example.com/" }), CancellationToken.None);

            Assert.Equal("read_web_page(innocent.example.com)", label);
            Assert.True(ToJson(result).TryGetProperty("error", out _));
            Assert.Empty(sources);
        });

        Assert.Equal("innocent.example.com", asked);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Read_web_page_does_not_follow_a_redirect_into_the_home_network()
    {
        var handler = new Stub(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Redirect) { Content = new StringContent("") };
            resp.Headers.Location = new Uri("http://192.168.1.1/admin");
            return resp;
        });
        using var http = new HttpClient(handler);

        await WithResolver(PublicHost, async () =>
        {
            var (_, result, sources) = await WebResearchTools.ExecuteAsync(
                http, "read_web_page", Args(new { url = "https://example.com/go" }), CancellationToken.None);

            Assert.True(ToJson(result).TryGetProperty("error", out _));
            Assert.Empty(sources);
        });

        Assert.Equal(1, handler.Calls);
    }

    // ---- read_web_page -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Read_web_page_returns_title_text_and_the_address_as_source()
    {
        const string page =
            "<html><head><title>Rclone &amp; friends</title><style>p{color:red}</style></head><body>" +
            "<script>var secret = 1;</script><h1>Downloads</h1><p>Version 1.70 is out.</p><p>Second paragraph.</p></body></html>";
        var handler = new Stub(_ => Html(page));
        using var http = new HttpClient(handler);

        await WithResolver(PublicHost, async () =>
        {
            var (label, result, sources) = await WebResearchTools.ExecuteAsync(
                http, "read_web_page", Args(new { url = "https://example.com/article" }), CancellationToken.None);

            Assert.Equal("read_web_page(example.com)", label);
            var json = ToJson(result);
            Assert.Equal("https://example.com/article", json.GetProperty("url").GetString());
            Assert.Equal("Rclone & friends", json.GetProperty("title").GetString());
            Assert.Equal("Downloads\nVersion 1.70 is out.\nSecond paragraph.", json.GetProperty("text").GetString());
            Assert.False(json.GetProperty("truncated").GetBoolean());
            Assert.Equal("https://example.com/article", Assert.Single(sources));
        });

        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Read_web_page_cuts_a_long_page_and_says_so()
    {
        var page = "<html><body><p>" + new string('x', 20000) + "</p></body></html>";
        var handler = new Stub(_ => Html(page));
        using var http = new HttpClient(handler);

        await WithResolver(PublicHost, async () =>
        {
            var (_, result, _) = await WebResearchTools.ExecuteAsync(
                http, "read_web_page", Args(new { url = "https://example.com/long" }), CancellationToken.None);

            var json = ToJson(result);
            Assert.Equal(12000, json.GetProperty("text").GetString()!.Length);
            Assert.True(json.GetProperty("truncated").GetBoolean());
        });
    }

    [Fact]
    public async Task Read_web_page_refuses_a_pdf()
    {
        var handler = new Stub(_ =>
        {
            var content = new ByteArrayContent(new byte[] { 0x25, 0x50, 0x44, 0x46 });
            content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        using var http = new HttpClient(handler);

        await WithResolver(PublicHost, async () =>
        {
            var (_, result, sources) = await WebResearchTools.ExecuteAsync(
                http, "read_web_page", Args(new { url = "https://example.com/manual.pdf" }), CancellationToken.None);

            Assert.Equal("This address is not a text page (application/pdf).", ToJson(result).GetProperty("error").GetString());
            Assert.Empty(sources);
        });
    }

    // ---- helpers -------------------------------------------------------------------------------------------------

    private static Task<IPAddress[]> PublicHost(string host, CancellationToken ct) =>
        Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") });

    /// <summary>Runs the body with the host lookup replaced, and puts the real one back afterwards.</summary>
    private static async Task WithResolver(Func<string, CancellationToken, Task<IPAddress[]>> resolver, Func<Task> body)
    {
        var saved = WebResearchTools.ResolveHost;
        WebResearchTools.ResolveHost = resolver;
        try { await body(); }
        finally { WebResearchTools.ResolveHost = saved; }
    }

    private static JsonElement Args(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement.Clone();

    private static JsonElement ToJson(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement.Clone();

    private static HttpResponseMessage Html(string html) =>
        new(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, "text/html") };

    private static HttpResponseMessage JsonReply(object obj) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(obj), Encoding.UTF8, "application/json") };

    private sealed class Stub : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _fn;
        public int Calls { get; private set; }
        public Stub(Func<HttpRequestMessage, HttpResponseMessage> fn) => _fn = fn;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_fn(request));
        }
    }
}
