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
            description = "Get live status of Cloud-SSD mounted drives (Z:, Y:, etc.), connected cloud accounts, background engine state, and mobile bridge.",
            parameters = new { type = "OBJECT", properties = new { } }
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
            description = "Get local SSD cache budget, disk free space, SmartOffload status, and cloud upload routing policy.",
            parameters = new { type = "OBJECT", properties = new { } }
        },
        new
        {
            name = "create_share_link",
            description = "Create a temporary Cloud-SSD Web Viewer & download link for a file on this PC or cloud drive.",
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
        }
    ];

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
                        hybridFastDrive = host.Hybrid.Status.Enabled ? host.Hybrid.Status.Letter + ":" : "off"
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

                    var matches = new List<object>();
                    foreach (var root in roots)
                    {
                        ct.ThrowIfCancellationRequested();
                        foreach (var f in EnumerateSafe(root, query, 25))
                            matches.Add(new { name = f.Name, size = ByteSize.Format(f.Length), path = f.FullName });
                        if (matches.Count >= 40) break;
                    }
                    return ($"search_cloud_files({query})", new { query, count = matches.Count, matches });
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
                .Any(s => candidate.StartsWith(s.Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
            if (!allowed && !candidate.StartsWith(host.Settings.Hybrid.RootOrDefault, StringComparison.OrdinalIgnoreCase))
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

    private static IEnumerable<FileInfo> EnumerateSafe(string root, string query, int max)
    {
        var list = new List<FileInfo>();
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0 && list.Count < max)
        {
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
