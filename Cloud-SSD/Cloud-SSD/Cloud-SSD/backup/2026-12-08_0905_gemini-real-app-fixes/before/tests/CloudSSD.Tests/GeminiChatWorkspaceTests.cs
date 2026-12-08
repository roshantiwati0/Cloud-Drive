using System.Net;
using System.Text;
using System.Text.Json;
using CloudSSD.App;
using CloudSSD.App.Gemini;
using CloudSSD.Core;
using CloudSSD.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CloudSSD.Tests;

[Collection("Gemini")]   // these tests set the API key variable and the chat engine's time limits: never side by side
public sealed class GeminiChatWorkspaceTests
{
    [Fact]
    public void GeminiChatStore_persists_threads_gems_notes_library_and_tasks()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_gem_db_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var store = new GeminiChatStore(Path.Combine(temp, "cloudssd.db"));

            var thread = new GeminiChatThread { Title = "Drive Helper" };
            thread.Messages.Add(new GeminiChatMessage { Role = "user", Text = "Hello" });
            store.SaveThread(thread);
            Assert.Single(store.ListThreads());
            Assert.Equal("Drive Helper", store.GetThread(thread.Id)?.Title);

            var gem = new GeminiGem { Name = "Code Guru", Emoji = "💎", Instructions = "Review C#" };
            store.SaveGem(gem);
            Assert.Single(store.ListGems());

            var note = new GeminiNote { Title = "Plan", Content = "Mount Z: on startup" };
            store.SaveNote(note);
            Assert.Single(store.ListNotes());

            var lib = new GeminiLibraryItem { Kind = "image", Title = "Sunset", FilePath = @"C:\tmp\a.png", MimeType = "image/png" };
            store.SaveLibraryItem(lib);
            Assert.Single(store.ListLibrary());

            var task = new GeminiScheduledTask { Title = "Morning Check", Prompt = "Check Z:", IntervalMinutes = 120 };
            store.SaveTask(task);
            Assert.Single(store.ListTasks());

            store.DeleteThread(thread.Id);
            store.DeleteGem(gem.Id);
            store.DeleteNote(note.Id);
            store.DeleteLibraryItem(lib.Id);
            store.DeleteTask(task.Id);
            Assert.Empty(store.ListThreads());
            Assert.Empty(store.ListGems());
            Assert.Empty(store.ListNotes());
            Assert.Empty(store.ListLibrary());
            Assert.Empty(store.ListTasks());
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    [Fact]
    public async Task FetchAvailableModels_discovers_only_key_supported_generative_models()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_gem_models_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var handler = new StubHandler(req =>
            {
                Assert.Contains("/v1beta/models", req.RequestUri!.ToString());
                return JsonResp(new
                {
                    models = new object[]
                    {
                        new { name = "models/gemini-3-flash", displayName = "Gemini 3 Flash", description = "Fast chat", supportedGenerationMethods = new[] { "generateContent" } },
                        new { name = "models/gemini-3.1-flash-image", displayName = "Nano Banana", description = "Image generation", supportedGenerationMethods = new[] { "generateContent" } },
                        new { name = "models/text-embedding-004", displayName = "Embedding", description = "Embed", supportedGenerationMethods = new[] { "embedContent" } }
                    }
                });
            });

            await using var host = AppHost.Create(new AppPaths(temp));
            host.Settings.Gemini.ApiKey = "AIzaTestKey123";
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

            var models = await chat.FetchAvailableModelsAsync();
            Assert.Equal(2, models.Count);
            Assert.DoesNotContain(models, m => m.Id == "text-embedding-004");
            Assert.Contains(models, m => m.Id == "gemini-3-flash" && m.Category == "chat");
            Assert.Contains(models, m => m.Id == "gemini-3.1-flash-image" && m.Category == "image");
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    [Fact]
    public async Task CreateImage_saves_png_to_library_and_CreateVideo_reports_honestly_when_unavailable()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_gem_media_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            // Tiny valid 1x1 PNG bytes
            var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            var handler = new StubHandler(req =>
            {
                var u = req.RequestUri!.ToString();
                if (u.Contains("/v1beta/models?"))
                {
                    return JsonResp(new
                    {
                        models = new object[]
                        {
                            new { name = "models/gemini-3-flash", displayName = "Gemini 3 Flash", description = "Chat", supportedGenerationMethods = new[] { "generateContent" } },
                            new { name = "models/gemini-3.1-flash-image", displayName = "Nano Banana", description = "Image gen", supportedGenerationMethods = new[] { "generateContent" } }
                        }
                    });
                }
                if (u.Contains("gemini-3.1-flash-image:generateContent"))
                {
                    return JsonResp(new
                    {
                        candidates = new[]
                        {
                            new
                            {
                                content = new
                                {
                                    parts = new object[]
                                    {
                                        new { inlineData = new { mimeType = "image/png", data = Convert.ToBase64String(pngBytes) } }
                                    }
                                }
                            }
                        }
                    });
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            await using var host = AppHost.Create(new AppPaths(temp));
            host.Settings.Gemini.ApiKey = "AIzaTestKey123";
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

            var thread = new GeminiChatThread();
            var imgMsg = await chat.SendChatTurnAsync(thread, "Draw a cloud drive icon", [], GeminiChatMode.CreateImage, null);
            Assert.Equal("image", imgMsg.GeneratedMediaKind);
            Assert.NotNull(imgMsg.GeneratedMediaPath);
            Assert.True(File.Exists(imgMsg.GeneratedMediaPath));
            Assert.Single(host.GeminiStore.ListLibrary());
            Assert.Equal(1, host.Settings.Gemini.TotalMediaGenerated);

            // Key has no video model -> must report honestly instead of faking
            var vidMsg = await chat.SendChatTurnAsync(thread, "Make a 5s video", [], GeminiChatMode.CreateVideo, null);
            Assert.Null(vidMsg.GeneratedMediaPath);
            Assert.Contains("video generation", vidMsg.Text, StringComparison.OrdinalIgnoreCase);

            // Model classification + bidiGenerateContent-only exclusion + 404/503 chat failover
            var failoverHandler = new StubHandler(req =>
            {
                var u = req.RequestUri!.ToString();
                if (u.Contains("/v1beta/models?"))
                {
                    return JsonResp(new
                    {
                        models = new object[]
                        {
                            new { name = "models/gemini-4-live", displayName = "Gemini 4 Live", description = "WebSocket only", supportedGenerationMethods = new[] { "bidiGenerateContent" } },
                            new { name = "models/gemini-omni-1.2-flash", displayName = "Omni Video", description = "Video omni", supportedGenerationMethods = new[] { "generateContent" } },
                            new { name = "models/gemini-3.8-flash-tts", displayName = "TTS", description = "Speech", supportedGenerationMethods = new[] { "generateContent" } },
                            new { name = "models/gemini-4-hydrogen", displayName = "Hydrogen", description = "Chat", supportedGenerationMethods = new[] { "generateContent" } },
                            new { name = "models/gemini-3.8-flash", displayName = "Flash 3.8", description = "Fast chat", supportedGenerationMethods = new[] { "generateContent" } }
                        }
                    });
                }
                if (u.Contains("gemini-4-hydrogen:"))
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{\"error\":{\"message\":\"overloaded\"}}") };
                if (u.Contains("gemini-3.8-flash:"))
                {
                    return JsonResp(new
                    {
                        candidates = new[] { new { content = new { role = "model", parts = new[] { new { text = "Failover Flash OK" } } } } }
                    });
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var failoverChat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(failoverHandler));
            var discovered = await failoverChat.FetchAvailableModelsAsync();
            Assert.DoesNotContain(discovered, m => m.Id == "gemini-4-live");
            Assert.Contains(discovered, m => m.Id == "gemini-omni-1.2-flash" && m.Category == "video");
            Assert.Contains(discovered, m => m.Id == "gemini-3.8-flash-tts" && m.Category == "tts");

            var failoverReply = await failoverChat.SendChatTurnAsync(new GeminiChatThread(), "Ping", [], GeminiChatMode.Normal, null);
            Assert.Equal("gemini-3.8-flash", failoverReply.ModelUsed);
            Assert.Equal("Failover Flash OK", failoverReply.Text);
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    [Fact]
    public async Task CloudControl_executes_real_tools_and_Canvas_DeepResearch_and_Voice_work()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_gem_tools_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            int genTurn = 0;
            var handler = new StubHandler(req =>
            {
                var u = req.RequestUri!.ToString();
                if (u.Contains("/v1beta/models?"))
                {
                    return JsonResp(new
                    {
                        models = new object[]
                        {
                            new { name = "models/gemini-4-hydrogen", displayName = "Gemini 4 Hydrogen", description = "Chat", supportedGenerationMethods = new[] { "generateContent" } }
                        }
                    });
                }
                if (u.Contains("enerateContent"))
                {
                    var bodyStr = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                    if (bodyStr.Contains("audio/wav"))
                    {
                        return JsonResp(new
                        {
                            candidates = new[] { new { content = new { parts = new[] { new { text = "Z drive kholo aur space batao" } } } } }
                        });
                    }

                    genTurn++;
                    if (genTurn == 1)
                    {
                        return JsonResp(new
                        {
                            candidates = new[]
                            {
                                new
                                {
                                    content = new
                                    {
                                        role = "model",
                                        parts = new object[]
                                        {
                                            new { functionCall = new { name = "create_cloud_note", args = new { title = "Drive Audit", content = "All drives healthy" } } }
                                        }
                                    }
                                }
                            }
                        });
                    }
                    return JsonResp(new
                    {
                        candidates = new[]
                        {
                            new
                            {
                                content = new
                                {
                                    role = "model",
                                    parts = new[] { new { text = "Done! <canvas># Drive Audit\nAll drives healthy</canvas>" } }
                                },
                                groundingMetadata = new
                                {
                                    groundingChunks = new[] { new { web = new { title = "Cloud-SSD Docs", uri = "https://example.local/docs" } } }
                                }
                            }
                        },
                        usageMetadata = new { promptTokenCount = 42, candidatesTokenCount = 18 }
                    });
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            await using var host = AppHost.Create(new AppPaths(temp));
            host.Settings.Gemini.ApiKey = "AIzaTestKey123";
            var chat = new GeminiChatService(host, NullLogger<GeminiChatService>.Instance, () => new HttpClient(handler));

            var thread = new GeminiChatThread();
            var reply = await chat.SendChatTurnAsync(thread, "Save a note about my drives", [], GeminiChatMode.Canvas, null);
            Assert.Contains("create_cloud_note(Drive Audit)", reply.ToolActions);
            Assert.Single(host.GeminiStore.ListNotes());
            Assert.Equal("# Drive Audit\nAll drives healthy", reply.CanvasContent);
            // The document is in the canvas pane; the chat bubble keeps only what was said around it.
            Assert.Equal("Done!", reply.Text);
            Assert.Contains(reply.Sources, s => s.Contains("Cloud-SSD Docs"));
            Assert.Equal(42, host.Settings.Gemini.TotalPromptTokens);
            Assert.Equal(18, host.Settings.Gemini.TotalOutputTokens);

            var wav = Path.Combine(temp, "voice.wav");
            File.WriteAllBytes(wav, new byte[64]);
            var transcript = await chat.TranscribeAudioAsync(wav);
            Assert.Equal("Z drive kholo aur space batao", transcript);

            // CloudControl get_cloud_status & create_share_link direct execution
            var (_, statusObj) = await CloudControlTools.ExecuteAsync(host, "get_cloud_status", JsonDocument.Parse("{}").RootElement, CancellationToken.None);
            Assert.Contains("mobileBridgeUrl", JsonSerializer.Serialize(statusObj));

            // A link is only made for files in the user's own places (here: a folder the test declares as one).
            var shareDir = Path.Combine(Path.GetTempPath(), "cssd_gem_share_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(shareDir);
            lock (CloudControlTools.ExtraShareRootsForTests) CloudControlTools.ExtraShareRootsForTests.Add(shareDir);
            var sample = Path.Combine(shareDir, "report.txt");
            File.WriteAllText(sample, "cloud drive report");
            var (linkLabel, linkObj) = await CloudControlTools.ExecuteAsync(host, "create_share_link",
                JsonDocument.Parse(JsonSerializer.Serialize(new { file_path = sample, expire_hours = 12 })).RootElement, CancellationToken.None);
            Assert.Contains("report.txt", linkLabel);
            Assert.Contains("/v/", JsonSerializer.Serialize(linkObj));
            lock (CloudControlTools.ExtraShareRootsForTests) CloudControlTools.ExtraShareRootsForTests.Remove(shareDir);
            try { Directory.Delete(shareDir, true); } catch { }
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    [Fact]
    public async Task MainViewModel_hides_GeminiChat_until_ApiKey_is_configured()
    {
        var temp = Path.Combine(Path.GetTempPath(), "cssd_gem_tab_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var prevEnv = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
            Environment.SetEnvironmentVariable("GEMINI_API_KEY", null);
            try
            {
                await using var host = AppHost.Create(new AppPaths(temp));
                var main = new MainViewModel(host);

                // Before API key: Gemini Chat must NOT appear in sidebar Pages
                Assert.DoesNotContain(main.Pages, p => p is GeminiChatViewModel);

                // Once API key is added: Gemini Chat appears
                host.Settings.Gemini.ApiKey = "AIzaUnitTestKey";
                main.SyncGeminiTabVisibility();
                Assert.Contains(main.Pages, p => p is GeminiChatViewModel);

                // When API key is removed: Gemini Chat hides again
                host.Settings.Gemini.ApiKey = null;
                main.SyncGeminiTabVisibility();
                Assert.DoesNotContain(main.Pages, p => p is GeminiChatViewModel);
            }
            finally
            {
                Environment.SetEnvironmentVariable("GEMINI_API_KEY", prevEnv);
            }
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(fn(request));
    }

    private static HttpResponseMessage JsonResp(object obj) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(obj), Encoding.UTF8, "application/json")
        };
}
