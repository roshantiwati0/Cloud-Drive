using System.Net;
using System.Text;
using System.Text.Json;
using CloudSSD.App;
using CloudSSD.App.Gemini;
using CloudSSD.Core;
using CloudSSD.Desktop.Controls;
using CloudSSD.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CloudSSD.Tests;

/// <summary>
/// What the 6 Dec 2026 audit of the Gemini chat found and fixed. Each test is one of the faults: all of them were
/// in the code while the older tests passed.
/// </summary>
[Collection("Gemini")]
public sealed class GeminiChatAuditTests
{
    // ---- the answer arrives as a stream; the key is not in the address ------------------------------------------

    [Fact]
    public async Task Chat_answer_is_streamed_piece_by_piece_and_the_key_travels_in_a_header()
    {
        await WithHost(async host =>
        {
            string? keyHeader = null;
            string? chatUrl = null;
            var handler = new Stub(req =>
            {
                var u = req.RequestUri!.ToString();
                if (u.Contains("/v1beta/models?")) return Models(("gemini-9-flash-lite", "generateContent"));
                chatUrl = u;
                keyHeader = req.Headers.TryGetValues("x-goog-api-key", out var v) ? v.First() : null;
                return Sse(
                    TextChunk("Namaste, "),
                    TextChunk("aapki drive "),
                    TextChunk("theek hai.", finish: "STOP", usage: new { promptTokenCount = 10, candidatesTokenCount = 6, thoughtsTokenCount = 30 }));
            });
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

            var seen = new List<string>();
            var hooks = new GeminiTurnHooks { OnTextDelta = t => { lock (seen) seen.Add(t); } };
            var thread = new GeminiChatThread();
            var reply = await chat.SendChatTurnAsync(thread, "Drive kaisi hai?", [], GeminiChatMode.Normal, null, default, hooks);

            Assert.Equal("Namaste, aapki drive theek hai.", reply.Text);
            Assert.Contains("Namaste, ", seen);
            Assert.Contains("Namaste, aapki drive ", seen);
            Assert.Contains(":streamGenerateContent", chatUrl);
            Assert.Equal("AIzaAuditKey", keyHeader);
            Assert.DoesNotContain("AIzaAuditKey", chatUrl);
            // Thinking is paid for like output: it is counted.
            Assert.Equal(36, host.Settings.Gemini.TotalOutputTokens);
            Assert.Equal("gemini-9-flash-lite", host.Settings.Gemini.LastWorkingChatModel);
        });
    }

    // ---- a model that accepts the request and then says nothing -------------------------------------------------

    [Fact]
    public async Task A_model_that_never_answers_is_left_after_a_short_wait_and_not_asked_again()
    {
        var oldFirst = GeminiChatService.FirstChoiceWait;
        GeminiChatService.FirstChoiceWait = TimeSpan.FromMilliseconds(300);
        try
        {
            await WithHost(async host =>
            {
                var silentCalls = 0;
                var handler = new Stub(async (req, ct) =>
                {
                    var u = req.RequestUri!.ToString();
                    if (u.Contains("/v1beta/models?"))
                        return Models(("gemini-9-pro", "generateContent"), ("gemini-9-flash-lite", "generateContent"));
                    if (u.Contains("gemini-9-pro:"))
                    {
                        Interlocked.Increment(ref silentCalls);
                        await Task.Delay(Timeout.Infinite, ct);   // what three models did on the user's key
                    }
                    return Sse(TextChunk("Backup here.", finish: "STOP"));
                });
                host.Settings.Gemini.Model = "gemini-9-pro";
                var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

                var thread = new GeminiChatThread();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var reply = await chat.SendChatTurnAsync(thread, "Hello", [], GeminiChatMode.Normal, "gemini-9-pro");
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
                Assert.Equal("gemini-9-flash-lite", reply.ModelUsed);
                Assert.Equal("Backup here.", reply.Text);
                Assert.Contains("gemini-9-pro did not answer", reply.Note);
                Assert.True(chat.IsCoolingOff("gemini-9-pro"));

                // The next message does not wait on the silent model again.
                var second = await chat.SendChatTurnAsync(thread, "Again", [], GeminiChatMode.Normal, "gemini-9-pro");
                Assert.Equal("gemini-9-flash-lite", second.ModelUsed);
                Assert.Equal(1, silentCalls);
            });
        }
        finally { GeminiChatService.FirstChoiceWait = oldFirst; }
    }

    // ---- web search refused for the key (seen live: 429 on every model of a free key) ------------------------------

    [Fact]
    public async Task Web_search_refused_for_the_key_still_gets_an_answer_and_the_model_is_not_blamed()
    {
        await WithHost(async host =>
        {
            var bodies = new List<string>();
            var handler = new Stub(async (req, ct) =>
            {
                var u = req.RequestUri!.ToString();
                if (u.Contains("/v1beta/models?")) return Models(("gemini-9-flash-lite", "generateContent"), ("gemini-9-pro", "generateContent"));
                var body = await req.Content!.ReadAsStringAsync(ct);
                lock (bodies) bodies.Add(u + " " + body);
                if (body.Contains("google_search"))
                    return new HttpResponseMessage((HttpStatusCode)429)
                    {
                        Content = new StringContent("{\"error\":{\"code\":429,\"message\":\"You exceeded your current quota, please check your plan and billing details.\",\"status\":\"RESOURCE_EXHAUSTED\"}}")
                    };
                return Sse(TextChunk("Report without the web.", finish: "STOP"));
            });
            host.Settings.Gemini.Model = "gemini-9-flash-lite";
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

            var reply = await chat.SendChatTurnAsync(new GeminiChatThread(), "Research this", [], GeminiChatMode.DeepResearch, null);
            Assert.Equal("Report without the web.", reply.Text);
            Assert.Equal("gemini-9-flash-lite", reply.ModelUsed);
            Assert.Contains("refused web search", reply.Note);
            Assert.Equal(2, bodies.Count);                               // with search, then the same model without
            Assert.All(bodies, b => Assert.Contains("gemini-9-flash-lite:", b));
            Assert.False(chat.IsCoolingOff("gemini-9-flash-lite"));      // ordinary chat must not lose its model over this
        });
    }

    // ---- the internet connection fails ---------------------------------------------------------------------------

    [Fact]
    public async Task A_dropped_connection_is_called_that_and_no_model_is_set_aside_for_it()
    {
        await WithHost(async host =>
        {
            var down = true;
            var sends = 0;
            var handler = new Stub(req =>
            {
                var u = req.RequestUri!.ToString();
                if (u.Contains("/v1beta/models?"))
                    return Models(("gemini-9-a-lite", "generateContent"), ("gemini-9-b-lite", "generateContent"), ("gemini-9-c-lite", "generateContent"),
                                  ("gemini-9-image", "generateContent"));
                Interlocked.Increment(ref sends);
                if (down) throw new HttpRequestException("No such host is known.");
                return Sse(TextChunk("Back online.", finish: "STOP"));
            });
            host.Settings.Gemini.Model = "gemini-9-a-lite";
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

            var thread = new GeminiChatThread();
            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => chat.SendChatTurnAsync(thread, "Hello", [], GeminiChatMode.Normal, null));
            Assert.Contains("Could not get through to Google", ex.Message);
            Assert.Contains("internet connection", ex.Message);
            Assert.Equal(2, sends);                                      // one more try, not the whole list
            Assert.False(chat.IsCoolingOff("gemini-9-a-lite"));
            Assert.Empty(thread.Messages);

            // Creating a picture with the line down: a plain sentence, not a raw error.
            var picture = await chat.SendChatTurnAsync(new GeminiChatThread(), "A blue cloud", [], GeminiChatMode.CreateImage, null);
            Assert.Null(picture.GeneratedMediaPath);
            Assert.Contains("Could not get through to Google to create the image", picture.Text);
            Assert.False(chat.IsCoolingOff("gemini-9-image"));

            // When the line is back the first choice answers straight away.
            down = false;
            var reply = await chat.SendChatTurnAsync(thread, "Hello", [], GeminiChatMode.Normal, null);
            Assert.Equal("gemini-9-a-lite", reply.ModelUsed);
            Assert.Null(reply.Note);
        });
    }

    [Fact]
    public async Task A_large_message_gets_time_to_be_sent_and_a_slow_line_is_not_blamed_on_the_model()
    {
        // 170 KB took over a minute to leave the user's PC while the drives were uploading (measured).
        Assert.True(GeminiChatService.UploadAllowance(170 * 1024) > TimeSpan.FromSeconds(40));
        Assert.True(GeminiChatService.UploadAllowance(2 * 1024) < TimeSpan.FromSeconds(1));       // a typed question: no extra wait
        Assert.Equal(TimeSpan.FromMinutes(4), GeminiChatService.UploadAllowance(50 * 1024 * 1024));

        var oldFirst = GeminiChatService.FirstChoiceWait;
        var oldBackup = GeminiChatService.BackupWait;
        var oldSpeed = GeminiChatService.SlowestUploadBytesPerSecond;
        GeminiChatService.FirstChoiceWait = TimeSpan.FromMilliseconds(250);
        GeminiChatService.BackupWait = TimeSpan.FromMilliseconds(250);
        GeminiChatService.SlowestUploadBytesPerSecond = 1e9;      // the test does not really wait for an upload
        try
        {
            await WithHost(async host =>
            {
                var sends = 0;
                var handler = new Stub(async (req, ct) =>
                {
                    if (req.RequestUri!.ToString().Contains("/v1beta/models?"))
                        return Models(("gemini-9-a-lite", "generateContent"), ("gemini-9-b-lite", "generateContent"), ("gemini-9-c-lite", "generateContent"));
                    Interlocked.Increment(ref sends);
                    await Task.Delay(Timeout.Infinite, ct);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                });
                host.Settings.Gemini.Model = "gemini-9-a-lite";
                var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

                var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
                    chat.SendChatTurnAsync(new GeminiChatThread(), new string('x', 90_000), [], GeminiChatMode.Normal, null));
                Assert.Contains("took too long", ex.Message);
                Assert.Contains("internet connection", ex.Message);
                Assert.Equal(2, sends);
                Assert.False(chat.IsCoolingOff("gemini-9-a-lite"));
                Assert.False(chat.IsCoolingOff("gemini-9-b-lite"));
            });
        }
        finally
        {
            GeminiChatService.FirstChoiceWait = oldFirst;
            GeminiChatService.BackupWait = oldBackup;
            GeminiChatService.SlowestUploadBytesPerSecond = oldSpeed;
        }
    }

    // ---- a question that got no answer ---------------------------------------------------------------------------

    [Fact]
    public async Task A_failed_message_is_not_left_in_the_conversation()
    {
        await WithHost(async host =>
        {
            var handler = new Stub(req =>
                req.RequestUri!.ToString().Contains("/v1beta/models?")
                    ? Models(("gemini-9-flash-lite", "generateContent"))
                    : new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":{\"code\":400,\"message\":\"bad request\"}}") });
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

            var thread = new GeminiChatThread();
            var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
                chat.SendChatTurnAsync(thread, "This will fail", [], GeminiChatMode.Normal, null));
            Assert.Contains("bad request", ex.Message);
            Assert.Empty(thread.Messages);
            Assert.Equal("New Chat", thread.Title);
            Assert.Empty(host.GeminiStore.ListThreads());
        });
    }

    [Fact]
    public async Task An_answer_with_no_text_says_why_instead_of_a_blank()
    {
        await WithHost(async host =>
        {
            var handler = new Stub(req =>
                req.RequestUri!.ToString().Contains("/v1beta/models?")
                    ? Models(("gemini-9-flash-lite", "generateContent"))
                    : Sse(JsonSerializer.Serialize(new { candidates = new[] { new { finishReason = "MAX_TOKENS" } } })));
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

            var reply = await chat.SendChatTurnAsync(new GeminiChatThread(), "Long question", [], GeminiChatMode.Normal, null);
            Assert.Contains("answer length", reply.Text);
        });
    }

    // ---- which listed models are chat models ---------------------------------------------------------------------

    [Theory]
    [InlineData("gemini-4-hydrogen", "chat")]
    [InlineData("gemini-flash-lite-latest", "chat")]
    [InlineData("gemma-4-31b-it", "chat")]
    [InlineData("gemini-robotics-er-2-preview", "special")]
    [InlineData("gemini-2.5-computer-use-preview-10-2025", "special")]
    [InlineData("antigravity-preview-latest", "special")]
    [InlineData("deep-research-preview-04-2026", "special")]
    [InlineData("gemini-3.5-transcribe", "transcribe")]
    [InlineData("gemini-3.8-flash-tts", "tts")]
    [InlineData("gemini-3.1-flash-image", "image")]
    [InlineData("lyria-3.5", "music")]
    [InlineData("gemini-omni-1.2-flash", "video")]
    public void Models_are_sorted_by_what_they_are_for(string id, string expected)
    {
        Assert.Equal(expected, GeminiChatService.ClassifyModelCategory(id, "", ["generateContent"]));
    }

    [Fact]
    public async Task Only_chat_models_are_asked_chat_questions_even_when_another_kind_is_picked()
    {
        await WithHost(async host =>
        {
            var handler = new Stub(req => Models(
                ("gemini-9-image", "generateContent"),
                ("gemini-robotics-er-9", "generateContent"),
                ("gemini-9-pro", "generateContent"),
                ("gemini-9-flash-lite", "generateContent")));
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));
            await chat.FetchAvailableModelsAsync();

            var asked = chat.ResolveChatCandidates("gemini-9-image");
            Assert.DoesNotContain("gemini-9-image", asked);
            Assert.DoesNotContain("gemini-robotics-er-9", asked);
            Assert.Contains("gemini-9-pro", asked);
            // The saved model was not on this key's list: the quickest listed chat model took its place.
            Assert.Equal("gemini-9-flash-lite", host.Settings.Gemini.Model);
        });
    }

    // ---- canvas --------------------------------------------------------------------------------------------------

    [Fact]
    public void Canvas_answer_is_split_into_chat_text_and_canvas_text()
    {
        Assert.Equal(("Here is the page.", "<h1>Hi</h1>"), GeminiChatService.SplitCanvas("Here is the page.\n<canvas>\n<h1>Hi</h1>\n</canvas>"));
        // Cut off before the closing tag: what arrived is still the canvas.
        Assert.Equal(("Start", "half a docu"), GeminiChatService.SplitCanvas("Start <canvas>half a docu"));
        // Nothing but a canvas.
        Assert.Equal(("The canvas is updated.", "body"), GeminiChatService.SplitCanvas("<canvas>body</canvas>"));
        // No tags at all: the answer is the canvas, and the chat shows it as it is.
        Assert.Equal(("plain", "plain"), GeminiChatService.SplitCanvas("plain"));
    }

    [Fact]
    public async Task Canvas_mode_sends_the_canvas_as_the_user_edited_it()
    {
        await WithHost(async host =>
        {
            string body = "";
            var handler = new Stub(req =>
            {
                if (req.RequestUri!.ToString().Contains("/v1beta/models?")) return Models(("gemini-9-flash-lite", "generateContent"));
                body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return Sse(TextChunk("Done <canvas>v2</canvas>", finish: "STOP"));
            });
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

            var hooks = new GeminiTurnHooks { CanvasText = "my-hand-edited-line-7781" };
            await chat.SendChatTurnAsync(new GeminiChatThread(), "Make it shorter", [], GeminiChatMode.Canvas, null, default, hooks);
            Assert.Contains("my-hand-edited-line-7781", body);
        });
    }

    // ---- attachments in a long chat ------------------------------------------------------------------------------

    [Fact]
    public async Task Old_attachments_are_named_not_sent_again_and_an_oversize_file_is_said_out_loud()
    {
        await WithHost(async host =>
        {
            var bodies = new List<string>();
            var handler = new Stub(req =>
            {
                if (req.RequestUri!.ToString().Contains("/v1beta/models?")) return Models(("gemini-9-flash-lite", "generateContent"));
                bodies.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return Sse(TextChunk("ok", finish: "STOP"));
            });
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

            var dir = host.Paths.DataRoot;
            var thread = new GeminiChatThread();
            for (var i = 1; i <= 3; i++)
            {
                var file = Path.Combine(dir, $"note{i}.txt");
                File.WriteAllText(file, $"marker-content-{i}");
                await chat.SendChatTurnAsync(thread, $"Question {i}", [new ChatAttachment("file", $"note{i}.txt", file)], GeminiChatMode.Normal, null);
            }
            var last = bodies[^1];
            Assert.DoesNotContain("marker-content-1", last);
            Assert.Contains("Attached earlier in this chat: note1.txt", last);
            Assert.Contains("marker-content-2", last);
            Assert.Contains("marker-content-3", last);

            // 13 MB of zeros: over the 12 MB limit for sending a file inside a message.
            var big = Path.Combine(dir, "big.bin");
            using (var fs = File.Create(big)) fs.SetLength(13 * 1024 * 1024);
            await chat.SendChatTurnAsync(new GeminiChatThread(), "What is this?", [new ChatAttachment("file", "big.bin", big)], GeminiChatMode.Normal, null);
            Assert.Contains("over the 12 MB limit", bodies[^1]);
        });
    }

    // ---- video: comes back as a job to wait for and a link to download ------------------------------------------

    [Fact]
    public async Task Video_is_waited_for_downloaded_from_its_link_and_saved_as_mp4()
    {
        var oldPoll = GeminiChatService.OperationPollInterval;
        GeminiChatService.OperationPollInterval = TimeSpan.FromMilliseconds(20);
        try
        {
            await WithHost(async host =>
            {
                var video = Enumerable.Range(0, 400).Select(i => (byte)(i % 251)).ToArray();
                var polls = 0;
                string? downloadKey = null;
                var handler = new Stub(req =>
                {
                    var u = req.RequestUri!.ToString();
                    if (u.Contains("/v1beta/models?")) return Models(("veo-9-fast", "predictLongRunning"), ("gemini-9-flash-lite", "generateContent"));
                    if (u.Contains("veo-9-fast:predictLongRunning")) return Json(new { name = "operations/op-77" });
                    if (u.Contains("/operations/op-77"))
                    {
                        polls++;
                        return polls < 3
                            ? Json(new { name = "operations/op-77", done = false })
                            : Json(new
                            {
                                name = "operations/op-77",
                                done = true,
                                response = new { generateVideoResponse = new { generatedSamples = new[] { new { video = new { uri = "https://generativelanguage.googleapis.com/v1beta/files/abc:download?alt=media" } } } } }
                            });
                    }
                    if (u.Contains("/files/abc:download"))
                    {
                        downloadKey = req.Headers.TryGetValues("x-goog-api-key", out var v) ? v.First() : null;
                        var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(video) };
                        resp.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
                        return resp;
                    }
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                });
                var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

                var reply = await chat.SendChatTurnAsync(new GeminiChatThread(), "A cloud drifting", [], GeminiChatMode.CreateVideo, null);
                Assert.Equal("video", reply.GeneratedMediaKind);
                Assert.EndsWith(".mp4", reply.GeneratedMediaPath);
                Assert.Equal(video, File.ReadAllBytes(reply.GeneratedMediaPath!));
                Assert.Equal(3, polls);
                Assert.Equal("AIzaAuditKey", downloadKey);
                Assert.Single(host.GeminiStore.ListLibrary());
            });
        }
        finally { GeminiChatService.OperationPollInterval = oldPoll; }
    }

    [Fact]
    public async Task No_quota_on_the_plan_is_said_plainly_and_the_next_model_of_that_kind_is_tried()
    {
        await WithHost(async host =>
        {
            var tried = new List<string>();
            var handler = new Stub(req =>
            {
                var u = req.RequestUri!.ToString();
                if (u.Contains("/v1beta/models?")) return Models(("gemini-9-image", "generateContent"), ("gemini-9-pro-image", "generateContent"), ("gemini-9-flash-lite", "generateContent"));
                tried.Add(u);
                return new HttpResponseMessage((HttpStatusCode)429)
                {
                    Content = new StringContent("{\"error\":{\"code\":429,\"message\":\"You exceeded your current quota. Quota exceeded for metric: generate_content_free_tier_requests, limit: 0, model: x\",\"status\":\"RESOURCE_EXHAUSTED\"}}")
                };
            });
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

            var thread = new GeminiChatThread();
            var reply = await chat.SendChatTurnAsync(thread, "A blue cloud", [], GeminiChatMode.CreateImage, null);
            Assert.Null(reply.GeneratedMediaPath);
            Assert.Contains("quota 0", reply.Text);
            Assert.Equal(2, tried.Count);
            Assert.Equal(2, thread.Messages.Count);   // the question and the honest answer are both kept
        });
    }

    [Fact]
    public void Raw_sound_samples_get_a_wav_header_so_they_can_be_played()
    {
        var wav = GeminiChatService.WrapPcmAsWav(new byte[4800], 24000, 1);
        Assert.Equal(44 + 4800, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(24000, BitConverter.ToInt32(wav, 24));
        Assert.Equal(16, BitConverter.ToInt16(wav, 34));
        Assert.Equal(4800, BitConverter.ToInt32(wav, 40));
    }

    // ---- the assistant's tools -----------------------------------------------------------------------------------

    [Fact]
    public async Task Share_link_is_refused_for_the_apps_own_files_and_other_places_on_the_pc()
    {
        await WithHost(async host =>
        {
            // The app's own settings (where the keys are): never, even though the file exists.
            host.SaveSettings();
            var (label, result) = await CloudControlTools.ExecuteAsync(host, "create_share_link",
                Args(new { file_path = host.Paths.SettingsFile }), CancellationToken.None);
            Assert.Equal("create_share_link(refused)", label);
            Assert.Contains("For safety", JsonSerializer.Serialize(result));

            // A file in Windows' own folder: not one of the user's document folders.
            var hosts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
            if (File.Exists(hosts))
            {
                (label, _) = await CloudControlTools.ExecuteAsync(host, "create_share_link", Args(new { file_path = hosts }), CancellationToken.None);
                Assert.Equal("create_share_link(refused)", label);
            }

            Assert.True(CloudControlTools.IsUnder(@"C:\Fast\a.txt", @"C:\Fast"));
            Assert.True(CloudControlTools.IsUnder(@"C:\Fast", @"C:\Fast\"));
            Assert.False(CloudControlTools.IsUnder(@"C:\FastOther\a.txt", @"C:\Fast"));
        });
    }

    [Fact]
    public async Task Remember_about_user_adds_to_the_memory_once_and_respects_the_off_switch()
    {
        await WithHost(async host =>
        {
            var g = host.Settings.Gemini;
            g.PersonalIntelligence = "Likes short answers";

            var (_, r1) = await CloudControlTools.ExecuteAsync(host, "remember_about_user", Args(new { fact = "Speaks Hinglish" }), CancellationToken.None);
            Assert.Contains("\"saved\":true", JsonSerializer.Serialize(r1));
            Assert.Equal("Likes short answers\nSpeaks Hinglish", g.PersonalIntelligence);

            // The same fact again changes nothing.
            await CloudControlTools.ExecuteAsync(host, "remember_about_user", Args(new { fact = "speaks hinglish" }), CancellationToken.None);
            Assert.Equal("Likes short answers\nSpeaks Hinglish", g.PersonalIntelligence);

            g.PersonalIntelligenceEnabled = false;
            var (label, _) = await CloudControlTools.ExecuteAsync(host, "remember_about_user", Args(new { fact = "Lives in Pune" }), CancellationToken.None);
            Assert.Equal("remember_about_user(off)", label);
            Assert.DoesNotContain("Pune", g.PersonalIntelligence);
        });
    }

    [Fact]
    public async Task File_search_without_a_connected_drive_says_so()
    {
        await WithHost(async host =>
        {
            var (_, result) = await CloudControlTools.ExecuteAsync(host, "search_cloud_files", Args(new { query = "report" }), CancellationToken.None);
            Assert.Contains("No cloud drive is connected", JsonSerializer.Serialize(result));
        });
    }

    // ---- the key on disk -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Api_key_is_kept_encrypted_and_a_plain_one_from_an_older_build_is_moved()
    {
        var temp = NewTemp();
        var prevEnv = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        Environment.SetEnvironmentVariable("GEMINI_API_KEY", null);
        try
        {
            await using (var host = AppHost.Create(new AppPaths(temp)))
            {
                host.Gemini.SetApiKey("AIzaSecretOne");
                host.SaveSettings();
                Assert.Null(host.Settings.Gemini.ApiKey);
                Assert.Equal("AIzaSecretOne", host.Gemini.GetEffectiveApiKey());
                Assert.DoesNotContain("AIzaSecretOne", File.ReadAllText(host.Paths.SettingsFile));

                // What an older build left behind.
                host.Settings.Gemini.ApiKeyProtected = null;
                host.Settings.Gemini.ApiKey = "AIzaPlainOld";
                host.SaveSettings();
                Assert.Contains("AIzaPlainOld", File.ReadAllText(host.Paths.SettingsFile));
            }

            await using (var host = AppHost.Create(new AppPaths(temp)))
            {
                Assert.Null(host.Settings.Gemini.ApiKey);
                Assert.Equal("AIzaPlainOld", host.Gemini.GetStoredApiKey());
                Assert.DoesNotContain("AIzaPlainOld", File.ReadAllText(host.Paths.SettingsFile));

                host.Gemini.SetApiKey(null);
                Assert.False(host.Gemini.IsConfigured);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GEMINI_API_KEY", prevEnv);
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    // ---- what the user sees and hears ----------------------------------------------------------------------------

    [Fact]
    public void Markdown_answer_is_shown_formatted_not_as_raw_marks() => OnSta(() =>
    {
        var inlines = MarkdownText.Build("## Plan\n* **Fast** drive is `Z:`\nSee https://example.com/docs.\n```\ncode here\n```");
        var text = string.Concat(inlines.Select(PlainText));
        Assert.DoesNotContain("**", text);
        Assert.DoesNotContain("##", text);
        Assert.DoesNotContain("```", text);
        Assert.Contains("Plan", text);
        Assert.Contains("•", text);
        Assert.Contains("code here", text);

        var all = inlines.SelectMany(Flatten).ToList();
        Assert.Contains(all, i => i is System.Windows.Documents.Bold);
        var link = Assert.Single(all.OfType<System.Windows.Documents.Hyperlink>());
        Assert.Equal("https://example.com/docs", link.NavigateUri.AbsoluteUri);   // the full stop is not part of the address

        // Only web addresses become links: an answer can contain any text.
        Assert.Empty(MarkdownText.Build("[open](file:///C:/Windows/System32/calc.exe)").SelectMany(Flatten).OfType<System.Windows.Documents.Hyperlink>());
    });

    [Fact]
    public void Read_aloud_text_has_no_formatting_marks_or_addresses()
    {
        var spoken = VoiceAndCameraService.ForSpeech("## Result\n* **Z:** is `ready`\nMore at https://example.com/x");
        Assert.DoesNotContain("*", spoken);
        Assert.DoesNotContain("#", spoken);
        Assert.DoesNotContain("`", spoken);
        Assert.DoesNotContain("http", spoken);
        Assert.Contains("Z: is ready", spoken);
    }

    [Fact]
    public async Task Camera_photo_taken_in_the_windows_camera_app_is_handed_over()
    {
        var folder = NewTemp();
        using var service = new VoiceAndCameraService();
        try
        {
            var got = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(service.WatchForNextCameraPhoto(p => got.TrySetResult(p), TimeSpan.FromSeconds(20), folder));

            File.WriteAllText(Path.Combine(folder, "notes.txt"), "not a photo");
            var photo = Path.Combine(folder, "WIN_20261206_18_00_00_Pro.jpg");
            File.WriteAllBytes(photo, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 });

            var first = await Task.WhenAny(got.Task, Task.Delay(TimeSpan.FromSeconds(15)));
            Assert.True(first == got.Task, "the new photo was not noticed");
            Assert.Equal(photo, await got.Task);
        }
        finally
        {
            service.StopCameraWatch();
            try { Directory.Delete(folder, true); } catch { }
        }
    }

    [Fact]
    public void Scheduled_task_line_says_whether_it_is_on_and_when_it_runs()
    {
        var task = new GeminiScheduledTask { Title = "Morning", IntervalMinutes = 120, Enabled = true };
        Assert.StartsWith("On · every 2 hour(s) · next ", task.StatusLine);
        Assert.Contains("not run yet", task.StatusLine);
        Assert.Equal("Pause", task.ToggleLabel);

        task.Enabled = false;
        Assert.StartsWith("Paused", task.StatusLine);
        Assert.Equal("Resume", task.ToggleLabel);

        // The two display lines are not written into the database.
        Assert.DoesNotContain("StatusLine", JsonSerializer.Serialize(task, JsonSettingsStore.Options));
    }

    // ---- helpers -------------------------------------------------------------------------------------------------

    private static string NewTemp()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_gem_audit_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        return temp;
    }

    private static async Task WithHost(Func<AppHost, Task> body)
    {
        var temp = NewTemp();
        try
        {
            await using var host = AppHost.Create(new AppPaths(temp));
            host.Settings.Gemini.ApiKey = "AIzaAuditKey";
            await body(host);
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    private static JsonElement Args(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement.Clone();

    private static HttpResponseMessage Json(object obj) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(obj), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Models(params (string Id, string Method)[] models) =>
        Json(new
        {
            models = models.Select(m => new
            {
                name = "models/" + m.Id,
                displayName = m.Id,
                description = "",
                supportedGenerationMethods = new[] { m.Method }
            })
        });

    private static string TextChunk(string text, string? finish = null, object? usage = null) =>
        JsonSerializer.Serialize(new
        {
            candidates = new[] { new { content = new { role = "model", parts = new[] { new { text } } }, finishReason = finish } },
            usageMetadata = usage
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });

    /// <summary>An answer the way Google streams it: one "data:" line per piece, a blank line between.</summary>
    private static HttpResponseMessage Sse(params string[] chunks)
    {
        var sb = new StringBuilder();
        foreach (var c in chunks) sb.Append("data: ").Append(c).Append("\r\n\r\n");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sb.ToString(), Encoding.UTF8, "text/event-stream") };
    }

    private sealed class Stub : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _fn;
        public Stub(Func<HttpRequestMessage, HttpResponseMessage> fn) => _fn = (r, _) => Task.FromResult(fn(r));
        public Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) => _fn = fn;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => _fn(request, cancellationToken);
    }

    private static IEnumerable<System.Windows.Documents.Inline> Flatten(System.Windows.Documents.Inline inline)
    {
        yield return inline;
        if (inline is System.Windows.Documents.Span span)
            foreach (var child in span.Inlines.SelectMany(Flatten))
                yield return child;
    }

    private static string PlainText(System.Windows.Documents.Inline inline) => inline switch
    {
        System.Windows.Documents.Run run => run.Text,
        System.Windows.Documents.Span span => string.Concat(span.Inlines.Select(PlainText)),
        System.Windows.Documents.LineBreak => "\n",
        _ => ""
    };

    private static void OnSta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
