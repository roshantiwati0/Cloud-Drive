using System.Diagnostics;
using System.Text.Json;
using CloudSSD.Core;

namespace CloudSSD.App.Gemini;

/// <summary>
/// Gemini function-calling declarations and real executors for Cloud Control: lets Gemini inspect mounted drives,
/// list/search cloud files, inspect cache &amp; quota, create share links, and save notes.
/// </summary>
public static class CloudControlTools
{
    public static object[] FunctionDeclarations =>
    [
        new
        {
            name = "get_cloud_status",
            description = "Get live status of Cloud-SSD mounted drives (Z:, Y:, etc.), connected cloud accounts, background engine state, and mobile bridge."
        },
        new
        {
            name = "list_cloud_folder",
            description = "List files and subfolders inside a mounted Cloud-SSD drive folder (e.g. Z:\\ or Z:\\Documents).",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    path = new { type = "STRING", description = "Folder path on a mounted Cloud-SSD drive (e.g. Z:\\ or Y:\\)" }
                },
                required = new[] { "path" }
            }
        },
        new
        {
            name = "search_cloud_files",
            description = "Search for files by partial filename across mounted Cloud-SSD drives.",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    query = new { type = "STRING", description = "Filename substring to search for" },
                    drive = new { type = "STRING", description = "Optional drive letter like Z or Y" }
                },
                required = new[] { "query" }
            }
        },
        new
        {
            name = "get_storage_and_cache_stats",
            description = "Get local SSD cache budget, disk free space, SmartOffload status, and cloud upload routing policy."
        },
        new
        {
            name = "create_share_link",
            description = "Create a temporary Cloud-SSD Web Viewer & download link for a file on a Cloud-SSD drive or in the user's own folders (Documents, Downloads, Desktop, Pictures, Videos, Music). Other places on the PC are refused.",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    file_path = new { type = "STRING", description = "Full file path to share" },
                    expire_hours = new { type = "INTEGER", description = "Hours until link expires (1-168, default 24)" }
                },
                required = new[] { "file_path" }
            }
        },
        new
        {
            name = "create_cloud_note",
            description = "Save a new note into Cloud-SSD's Gemini Notebook so the user can open or attach it later.",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    title = new { type = "STRING", description = "Short note title" },
                    content = new { type = "STRING", description = "Note body content" }
                },
                required = new[] { "title", "content" }
            }
        },
        new
        {
            name = "remember_about_user",
            description = "Save one lasting fact about the user (name, work, preferences, language) to their Personal Intelligence memory, so later chats know it. Not for one-off details or secrets.",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    fact = new { type = "STRING", description = "The fact, as one short sentence" }
                },
                required = new[] { "fact" }
            }
        }
    ];

    /// <summary>How long a file search may walk a drive. A cloud drive is asked folder by folder, and each folder
    /// not seen before is a request to Google: without a limit one question could walk the whole drive for minutes
    /// (and spend the request budget the drive itself needs, see RULE.md "Speed Lock").</summary>
    internal static TimeSpan SearchBudget { get; set; } = TimeSpan.FromSeconds(8);
    internal const int SearchMaxFolders = 3000;
    private const int MemoryMaxChars = 4000;

    /// <summary>Extra folders a share link may point into. Only for tests.</summary>
    internal static List<string> ExtraShareRootsForTests { get; } = new();

    public static async Task<(string SummaryLabel, object ResultPayload)> ExecuteAsync(
        AppHost host,
        string name,
        JsonElement args,
        CancellationToken ct)
    {
        return await Task.Run<(string, object)>(() =>
        {
            switch (name)
            {
                case "get_cloud_status":
                {
                    var mounts = host.Mounts.Sessions.Select(s => new
                    {
                        id = s.Id,
                        name = s.Definition.DisplayName,
                        letter = s.DriveLetter + ":",
                        state = s.State.ToString(),
                        root = s.Root
                    }).ToList();
                    var accounts = host.Accounts.Values.Select(a => new
                    {
                        email = a.Email,
                        used = a.UsedBytes.HasValue ? ByteSize.Format(a.UsedBytes.Value) : "unknown",
                        total = a.TotalBytes.HasValue ? ByteSize.Format(a.TotalBytes.Value) : "unknown"
                    }).ToList();
                    return ("get_cloud_status", new
                    {
                        mountedCount = mounts.Count,
                        mounts,
                        accounts,
                        backgroundEngineRunning = BackgroundEngineHost.IsEngineRunning(),
                        mobileBridgeUrl = host.MobileBridge.LocalUrl,
                        hybridFastDrive = host.Hybrid.Status.Enabled ? host.Hybrid.Status.Letter.TrimEnd(':') + ":" : "off"
                    });
                }

                case "list_cloud_folder":
                {
                    var raw = args.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
                    if (!TryResolveMountedPath(host, raw, out var resolved, out var err))
                        return ($"list_cloud_folder({raw})", new { error = err });
                    if (!Directory.Exists(resolved))
                        return ($"list_cloud_folder({resolved})", new { error = $"Folder not found: {resolved}" });

                    var entries = new DirectoryInfo(resolved).EnumerateFileSystemInfos().Take(60).Select(e => new
                    {
                        name = e.Name,
                        isFolder = (e.Attributes & FileAttributes.Directory) != 0,
                        size = e is FileInfo fi ? ByteSize.Format(fi.Length) : null,
                        path = e.FullName
                    }).ToList();
                    return ($"list_cloud_folder({resolved})", new { path = resolved, count = entries.Count, entries });
                }

                case "search_cloud_files":
                {
                    var query = args.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "";
                    var drive = args.TryGetProperty("drive", out var d) ? (d.GetString() ?? "").TrimEnd(':', '\\') : "";
                    if (string.IsNullOrWhiteSpace(query))
                        return ("search_cloud_files", new { error = "Empty search query." });

                    var roots = host.Mounts.Sessions
                        .Where(s => s.State == MountState.Mounted && Directory.Exists(s.Root))
                        .Where(s => string.IsNullOrEmpty(drive) || char.ToUpperInvariant(s.DriveLetter) == char.ToUpperInvariant(drive[0]))
                        .Select(s => s.Root)
                        .ToList();

                    if (roots.Count == 0)
                        return ($"search_cloud_files({query})", new { error = "No cloud drive is connected right now." });

                    var matches = new List<object>();
                    var clock = Stopwatch.StartNew();
                    var foldersLeft = SearchMaxFolders;
                    var stoppedEarly = false;
                    foreach (var root in roots)
                    {
                        ct.ThrowIfCancellationRequested();
                        foreach (var f in EnumerateSafe(root, query, 25, clock, ref foldersLeft, ref stoppedEarly, ct))
                            matches.Add(new { name = f.Name, size = ByteSize.Format(f.Length), path = f.FullName });
                        if (matches.Count >= 40 || stoppedEarly) break;
                    }
                    return ($"search_cloud_files({query})", new
                    {
                        query,
                        count = matches.Count,
                        matches,
                        // Said to the model so it does not tell the user "there is no such file" after a partial look.
                        searchedEverything = !stoppedEarly,
                        note = stoppedEarly
                            ? "The search stopped at its time limit before looking in every folder. Tell the user it was a partial search and suggest naming the folder (then use list_cloud_folder)."
                            : null
                    });
                }

                case "get_storage_and_cache_stats":
                {
                    var cacheRoot = host.Paths.CacheRootFor(host.Settings);
                    var (free, total) = Directory.Exists(cacheRoot) ? DiskInfo.FreeSpace(cacheRoot) : (0L, 0L);
                    return ("get_storage_and_cache_stats", new
                    {
                        cacheRoot,
                        cacheBudget = ByteSize.Format(host.Settings.Cache.BudgetBytes),
                        diskFree = ByteSize.Format(free),
                        diskTotal = ByteSize.Format(total),
                        smartOffloadEnabled = host.Settings.SmartOffload.Enabled,
                        uploadRoutingPolicy = host.Settings.UploadRouting.Mode
                    });
                }

                case "create_share_link":
                {
                    var filePath = args.TryGetProperty("file_path", out var fp) ? fp.GetString() ?? "" : "";
                    var hours = args.TryGetProperty("expire_hours", out var eh) && eh.ValueKind == JsonValueKind.Number
                        ? Math.Clamp(eh.GetInt32(), 1, 168) : 24;
                    if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                        return ("create_share_link", new { error = $"File not found: {filePath}" });
                    if (!IsShareable(host, filePath, out var whyNot))
                        return ("create_share_link(refused)", new { error = whyNot });

                    var link = host.MobileBridge.CreateShareLinkDetails(filePath, TimeSpan.FromHours(hours), null);
                    if (link == null)
                        return ("create_share_link", new { error = "Could not create share link." });
                    return ($"create_share_link({link.Name})", new
                    {
                        viewerUrl = link.ViewerUrl,
                        directUrl = link.DirectUrl,
                        expiresAt = link.ExpiresAt.ToString("g")
                    });
                }

                case "create_cloud_note":
                {
                    var title = args.TryGetProperty("title", out var t) ? t.GetString() ?? "AI Note" : "AI Note";
                    var content = args.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
                    var note = new GeminiNote { Title = title, Content = content };
                    host.GeminiStore.SaveNote(note);
                    host.NotifyStateChanged();
                    return ($"create_cloud_note({title})", new { id = note.Id, title = note.Title, saved = true });
                }

                case "remember_about_user":
                {
                    var fact = (args.TryGetProperty("fact", out var f) ? f.GetString() ?? "" : "").Trim();
                    if (fact.Length == 0)
                        return ("remember_about_user", new { error = "Nothing to remember." });
                    var g = host.Settings.Gemini;
                    if (!g.PersonalIntelligenceEnabled)
                        return ("remember_about_user(off)", new { error = "The user has switched Personal Intelligence off. Do not save anything." });
                    if (fact.Length > 300) fact = fact[..300];

                    var current = g.PersonalIntelligence ?? "";
                    if (current.Contains(fact, StringComparison.OrdinalIgnoreCase))
                        return ("remember_about_user(known)", new { saved = true, alreadyKnown = true });
                    var updated = current.Length == 0 ? fact : current.TrimEnd() + "\n" + fact;
                    if (updated.Length > MemoryMaxChars)
                        return ("remember_about_user(full)", new { error = "The memory is full. Ask the user to tidy it under Personal Intelligence." });
                    g.PersonalIntelligence = updated;
                    host.SaveSettings();
                    host.NotifyStateChanged();
                    return ($"remember_about_user({(fact.Length > 40 ? fact[..40] + "…" : fact)})", new { saved = true });
                }

                default:
                    return (name, new { error = $"Unknown Cloud Control tool: {name}" });
            }
        }, ct);
    }

    internal static bool TryResolveMountedPath(AppHost host, string input, out string fullPath, out string error)
    {
        fullPath = "";
        error = "";
        if (string.IsNullOrWhiteSpace(input))
        {
            var first = host.Mounts.Sessions.FirstOrDefault(s => s.State == MountState.Mounted);
            if (first == null)
            {
                error = "No cloud drives are mounted right now.";
                return false;
            }
            fullPath = first.Root;
            return true;
        }
        try
        {
            var normalized = input.Length == 2 && input[1] == ':' ? input + "\\" : input;
            var candidate = Path.GetFullPath(normalized);
            var allowed = host.Mounts.Sessions.Where(s => s.State == MountState.Mounted)
                .Any(s => IsUnder(candidate, s.Root));
            if (!allowed && !IsUnder(candidate, host.Settings.Hybrid.RootOrDefault))
            {
                error = "Access limited to mounted Cloud-SSD drives (Z:, Y:, etc.).";
                return false;
            }
            fullPath = candidate;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or inside it (a folder "Fast" does not cover "FastOther").</summary>
    internal static bool IsUnder(string path, string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return false;
        var r = root.TrimEnd('\\', '/');
        if (r.Length == 0) return false;
        return path.Equals(r, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the assistant may make a link to this file. The model decides the path, and what it reads (an attached
    /// document, a web page in Deep Research, a scheduled task running with nobody watching) can tell it what to ask
    /// for, so "any file on the PC" would include the app's own settings and the cloud accounts' secrets. Allowed:
    /// the cloud drives, the fast drive, and the user's own document folders.
    /// </summary>
    internal static bool IsShareable(AppHost host, string filePath, out string whyNot)
    {
        whyNot = "";
        string full;
        try { full = Path.GetFullPath(filePath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            whyNot = "That is not a valid file path.";
            return false;
        }

        var roots = host.Mounts.Sessions.Where(s => s.State == MountState.Mounted).Select(s => s.Root).ToList();
        if (host.Hybrid.Status.Enabled) roots.Add(host.Settings.Hybrid.RootOrDefault);
        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.DesktopDirectory,
                     Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic
                 })
        {
            var p = Environment.GetFolderPath(folder);
            if (!string.IsNullOrEmpty(p)) roots.Add(p);
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile)) roots.Add(Path.Combine(profile, "Downloads"));
        lock (ExtraShareRootsForTests) roots.AddRange(ExtraShareRootsForTests);

        if (roots.Any(r => IsUnder(full, r)) && !IsUnder(full, host.Paths.DataRoot))
            return true;
        whyNot = "For safety the assistant only makes links for files on a Cloud-SSD drive or in Documents, Downloads, Desktop, Pictures, Videos or Music. The user can share any other file themselves from the app.";
        return false;
    }

    private static List<FileInfo> EnumerateSafe(string root, string query, int max, Stopwatch clock, ref int foldersLeft, ref bool stoppedEarly, CancellationToken ct)
    {
        var list = new List<FileInfo>();
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0 && list.Count < max)
        {
            ct.ThrowIfCancellationRequested();
            if (clock.Elapsed > SearchBudget || foldersLeft <= 0)
            {
                stoppedEarly = true;
                break;
            }
            foldersLeft--;
            var dir = stack.Pop();
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    if (Path.GetFileName(f).Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        list.Add(new FileInfo(f));
                        if (list.Count >= max) break;
                    }
                }
                foreach (var sub in Directory.EnumerateDirectories(dir))
                    stack.Push(sub);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }
}
