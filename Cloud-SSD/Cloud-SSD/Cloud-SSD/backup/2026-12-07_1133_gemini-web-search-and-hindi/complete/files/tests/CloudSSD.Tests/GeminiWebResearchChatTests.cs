using System.Net;
using System.Text;
using System.Text.Json;
using CloudSSD.App;
using CloudSSD.App.Gemini;
using CloudSSD.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace CloudSSD.Tests;

/// <summary>
/// Deep Research on a key for which Google refuses its own web search (seen live on a free key: 429 on every model):
/// the model is given the app's own search and page-reading tools instead.
/// </summary>
[Collection("WebResearch")]   // replaces WebResearchTools.ResolveHost
public sealed class GeminiWebResearchChatTests
{
    [Fact]
    public async Task Deep_research_searches_and_reads_the_web_itself_when_googles_search_is_refused()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_webres_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var savedResolver = WebResearchTools.ResolveHost;
        WebResearchTools.ResolveHost = (_, _) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") });
        try
        {
            await using var host = AppHost.Create(new AppPaths(temp));
            host.Settings.Gemini.ApiKey = "AIzaResearchKey";

            var geminiBodies = new List<string>();
            var gemini = new Stub(async (req, ct) =>
            {
                var u = req.RequestUri!.ToString();
                if (u.Contains("/v1beta/models?"))
                    return Text("{\"models\":[{\"name\":\"models/gemini-9-flash-lite\",\"displayName\":\"Nine Lite\",\"supportedGenerationMethods\":[\"generateContent\"]}]}", "application/json");
                var body = await req.Content!.ReadAsStringAsync(ct);
                int n;
                lock (geminiBodies) { geminiBodies.Add(body); n = geminiBodies.Count(b => !b.Contains("google_search")); }
                if (body.Contains("google_search"))
                    return new HttpResponseMessage((HttpStatusCode)429) { Content = new StringContent("{\"error\":{\"code\":429,\"message\":\"You exceeded your current quota.\"}}") };
                // Without Google's search: first a search, then one page, then the answer. The next question the same.
                return ((n - 1) % 3) switch
                {
                    0 => Sse(Call("web_search", new { query = "rclone latest version" })),
                    1 => Sse(Call("read_web_page", new { url = "https://rclone.org/downloads/" })),
                    _ => Sse("{\"candidates\":[{\"content\":{\"role\":\"model\",\"parts\":[{\"text\":\"The current release is v9.9.9.\"}]},\"finishReason\":\"STOP\"}]}")
                };
            });

            var webAsked = new List<string>();
            var web = new Stub((req, _) =>
            {
                var u = req.RequestUri!.ToString();
                lock (webAsked) webAsked.Add(u);
                if (u.Contains("duckduckgo.com"))
                    return Task.FromResult(Text("<html><body><div class=\"result\"><a rel=\"nofollow\" class=\"result__a\" href=\"//duckduckgo.com/l/?uddg=https%3A%2F%2Frclone.org%2Fdownloads%2F&amp;rut=x\">Rclone downloads</a>" +
                                                "<a class=\"result__snippet\" href=\"#\">Download the latest release.</a></div></body></html>", "text/html"));
                if (u.StartsWith("https://rclone.org/"))
                    return Task.FromResult(Text("<html><head><title>Rclone downloads</title></head><body><h1>Downloads</h1><p>Release v9.9.9 is the current stable version.</p></body></html>", "text/html"));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(gemini), () => new HttpClient(web));

            var reply = await chat.SendChatTurnAsync(new GeminiChatThread(), "What is the current rclone version?", [], GeminiChatMode.DeepResearch, null);

            Assert.Equal("The current release is v9.9.9.", reply.Text);
            Assert.Equal(2, reply.ToolActions.Count);
            Assert.StartsWith("web_search(", reply.ToolActions[0]);
            Assert.StartsWith("read_web_page(", reply.ToolActions[1]);
            Assert.Contains("https://rclone.org/downloads/", reply.Sources);          // the page that was read is the source
            Assert.Contains("searched the web itself", reply.Note);
            Assert.Equal(4, geminiBodies.Count);                                       // refused once, then three rounds
            Assert.Contains("google_search", geminiBodies[0]);
            Assert.Contains("\"web_search\"", geminiBodies[1]);                         // the app's own tools are offered
            Assert.Contains("v9.9.9", geminiBodies[3]);                                // the page text went back to the model
            Assert.False(chat.IsCoolingOff("gemini-9-flash-lite"));
            Assert.Contains(webAsked, u => u.Contains("duckduckgo.com"));
            Assert.Contains(webAsked, u => u == "https://rclone.org/downloads/");

            // The next research question does not ask Google for its search again: straight to the app's own tools.
            var second = await chat.SendChatTurnAsync(new GeminiChatThread(), "And again?", [], GeminiChatMode.DeepResearch, null);
            Assert.Equal("The current release is v9.9.9.", second.Text);
            Assert.Equal(7, geminiBodies.Count);
            Assert.DoesNotContain(geminiBodies.Skip(4), b => b.Contains("google_search"));

            // An ordinary chat never gets the web tools (a web page must not be able to steer the drive tools).
            var normal = await chat.SendChatTurnAsync(new GeminiChatThread(), "Hello", [], GeminiChatMode.Normal, null);
            Assert.NotNull(normal);
            Assert.Contains("Search the public web", geminiBodies[1]);
            Assert.DoesNotContain("Search the public web", geminiBodies[7]);   // the first request of the ordinary chat
        }
        finally
        {
            WebResearchTools.ResolveHost = savedResolver;
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public void Gemini_page_texts_exist_in_both_languages_and_are_actually_translated()
    {
        var hinglish = CloudSSD.Desktop.LocalizationManager.GeminiTextsHinglish;
        var hindi = CloudSSD.Desktop.LocalizationManager.GeminiTextsHindi;
        Assert.Equal(hinglish.Keys.OrderBy(k => k, StringComparer.Ordinal), hindi.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.True(hinglish.Count >= 60, $"only {hinglish.Count} texts");
        Assert.All(hinglish, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value)));
        Assert.All(hindi, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value)));
        // Most of the page must really change (names like "Gemini" may stay).
        Assert.True(hindi.Count(kv => kv.Key != kv.Value) > hindi.Count * 0.8);
        Assert.True(hinglish.Count(kv => kv.Key != kv.Value) > hinglish.Count * 0.6);
        Assert.Contains("Send", hinglish.Keys.Concat(["Send"]));   // keys are the on-screen English texts
    }

    private static string Call(string name, object args) =>
        JsonSerializer.Serialize(new
        {
            candidates = new[] { new { content = new { role = "model", parts = new[] { new { functionCall = new { name, args } } } }, finishReason = "STOP" } }
        });

    private static HttpResponseMessage Sse(params string[] chunks)
    {
        var sb = new StringBuilder();
        foreach (var c in chunks) sb.Append("data: ").Append(c).Append("\n\n");
        return Text(sb.ToString(), "text/event-stream");
    }

    private static HttpResponseMessage Text(string body, string type) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, type) };

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = await fn(request, cancellationToken);
            resp.RequestMessage ??= request;
            return resp;
        }
    }
}
