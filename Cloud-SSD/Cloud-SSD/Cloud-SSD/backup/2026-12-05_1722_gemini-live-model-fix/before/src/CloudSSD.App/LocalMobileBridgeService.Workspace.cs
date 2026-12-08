using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using CloudSSD.Core;
using CloudSSD.Mount;

namespace CloudSSD.App;

public sealed partial class LocalMobileBridgeService
{
    private static readonly HashSet<string> PhotoExts = new(StringComparer.OrdinalIgnoreCase)
    { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp", ".heic", ".svg", ".avif" };

    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
    { ".mp4", ".mkv", ".webm", ".avi", ".mov", ".m4v", ".3gp", ".wmv" };

    private static readonly HashSet<string> DocExts = new(StringComparer.OrdinalIgnoreCase)
    { ".pdf", ".doc", ".docx", ".txt", ".xls", ".xlsx", ".ppt", ".pptx", ".csv", ".md", ".rtf", ".json", ".log" };

    private DateTimeOffset _breakdownUpdatedAt = DateTimeOffset.MinValue;
    private object? _breakdownCache;
    private readonly SemaphoreSlim _breakdownLock = new(1, 1);

    private async Task<bool> TryHandleWorkspaceRouteAsync(
        string method,
        string path,
        Dictionary<string, string> q,
        Dictionary<string, string> headers,
        NetworkStream stream,
        CancellationToken ct)
    {
        if (path.Equals("/api/workspace/breakdown", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "GET") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use GET." }, ct); return true; }
            bool force = q.GetValueOrDefault("refresh") == "1";
            var snap = await GetStorageBreakdownAsync(force, ct);
            await SendJsonAsync(stream, 200, "OK", snap, ct);
            return true;
        }

        if (path.Equals("/api/workspace/meta", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "GET") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use GET." }, ct); return true; }
            var snap = _host.Workspace.Snapshot();
            await SendJsonAsync(stream, 200, "OK", new
            {
                starred = snap.Starred,
                folders = snap.Folders.Values.ToList(),
                recent = snap.Recent,
                archived = snap.Archived
            }, ct);
            return true;
        }

        if (path.Equals("/api/workspace/star", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }
            var body = await ReadSmallBodyAsync(stream, headers, 16 * 1024, ct);
            if (string.IsNullOrWhiteSpace(body)) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing body." }, ct); return true; }
            try
            {
                using var doc = JsonDocument.Parse(body);
                var r = doc.RootElement;
                var rawPath = r.TryGetProperty("path", out var p) ? p.GetString() : null;
                if (string.IsNullOrWhiteSpace(rawPath)) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing path." }, ct); return true; }

                string physicalPath = rawPath;
                if (rawPath.Contains(':'))
                {
                    try { physicalPath = Target(new Dictionary<string, string> { ["path"] = rawPath }).FullPath; }
                    catch (FsException) { }
                }
                var name = r.TryGetProperty("name", out var n) ? n.GetString() : null;
                bool isDir = r.TryGetProperty("isDir", out var d) && d.ValueKind == JsonValueKind.True;
                long sizeBytes = r.TryGetProperty("sizeBytes", out var s) && s.TryGetInt64(out var sb) ? sb : 0;
                var driveLabel = r.TryGetProperty("driveLabel", out var dl) ? dl.GetString() : null;
                bool starred = _host.Workspace.ToggleStar(physicalPath, name, isDir, sizeBytes, driveLabel);
                await SendJsonAsync(stream, 200, "OK", new { success = true, starred, path = physicalPath }, ct);
            }
            catch (JsonException) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Invalid JSON." }, ct); }
            return true;
        }

        if (path.Equals("/api/workspace/folder-style", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }
            var body = await ReadSmallBodyAsync(stream, headers, 16 * 1024, ct);
            if (string.IsNullOrWhiteSpace(body)) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing body." }, ct); return true; }
            try
            {
                using var doc = JsonDocument.Parse(body);
                var r = doc.RootElement;
                var rawPath = r.TryGetProperty("path", out var p) ? p.GetString() : null;
                if (string.IsNullOrWhiteSpace(rawPath)) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing folder path." }, ct); return true; }
                string physicalPath = rawPath;
                if (rawPath.Contains(':'))
                {
                    try { physicalPath = Target(new Dictionary<string, string> { ["path"] = rawPath }).FullPath; }
                    catch (FsException) { }
                }
                var color = r.TryGetProperty("color", out var c) ? c.GetString() : null;
                var iconKey = r.TryGetProperty("iconKey", out var i) ? i.GetString() : null;
                var entry = _host.Workspace.SetFolderStyle(physicalPath, color, iconKey);
                await SendJsonAsync(stream, 200, "OK", new { success = true, folder = entry }, ct);
            }
            catch (JsonException) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Invalid JSON." }, ct); }
            return true;
        }

        if (path.Equals("/api/workspace/recent", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }
            var body = await ReadSmallBodyAsync(stream, headers, 16 * 1024, ct);
            if (string.IsNullOrWhiteSpace(body)) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing body." }, ct); return true; }
            try
            {
                using var doc = JsonDocument.Parse(body);
                var r = doc.RootElement;
                var rawPath = r.TryGetProperty("path", out var p) ? p.GetString() : null;
                if (string.IsNullOrWhiteSpace(rawPath)) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing path." }, ct); return true; }
                string physicalPath = rawPath;
                if (rawPath.Contains(':'))
                {
                    try { physicalPath = Target(new Dictionary<string, string> { ["path"] = rawPath }).FullPath; }
                    catch (FsException) { }
                }
                var name = r.TryGetProperty("name", out var n) ? n.GetString() : null;
                bool isDir = r.TryGetProperty("isDir", out var d) && d.ValueKind == JsonValueKind.True;
                long sizeBytes = r.TryGetProperty("sizeBytes", out var s) && s.TryGetInt64(out var sb) ? sb : 0;
                var action = r.TryGetProperty("action", out var a) ? (a.GetString() ?? "Opened") : "Opened";
                _host.Workspace.RecordRecent(physicalPath, name, isDir, sizeBytes, action);
                await SendJsonAsync(stream, 200, "OK", new { success = true }, ct);
            }
            catch (JsonException) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Invalid JSON." }, ct); }
            return true;
        }

        if (path.Equals("/api/workspace/archive", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }
            var body = await ReadSmallBodyAsync(stream, headers, 16 * 1024, ct);
            if (string.IsNullOrWhiteSpace(body)) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing body." }, ct); return true; }
            try
            {
                using var doc = JsonDocument.Parse(body);
                var rawPath = doc.RootElement.TryGetProperty("path", out var p) ? p.GetString() : null;
                if (string.IsNullOrWhiteSpace(rawPath)) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing path." }, ct); return true; }
                var t = Target(new Dictionary<string, string> { ["path"] = rawPath });
                RequireEditable(t);
                var archived = _host.Workspace.ArchiveItem(t.FullPath);
                await SendJsonAsync(stream, 200, "OK", new { success = true, item = archived }, ct);
            }
            catch (FsException ex) { await SendJsonAsync(stream, ex.Status, "Error", new { error = ex.Message }, ct); }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException or JsonException)
            {
                await SendJsonAsync(stream, 400, "Bad Request", new { error = ex.Message }, ct);
            }
            return true;
        }

        if (path.Equals("/api/workspace/unarchive", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }
            var body = await ReadSmallBodyAsync(stream, headers, 16 * 1024, ct);
            if (string.IsNullOrWhiteSpace(body)) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing body." }, ct); return true; }
            try
            {
                using var doc = JsonDocument.Parse(body);
                var r = doc.RootElement;
                var id = r.TryGetProperty("id", out var i) ? i.GetString() : null;
                bool permanent = r.TryGetProperty("permanent", out var perm) && perm.ValueKind == JsonValueKind.True;
                if (string.IsNullOrWhiteSpace(id)) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing archived item id." }, ct); return true; }
                if (permanent)
                {
                    bool deleted = _host.Workspace.DeleteArchivedPermanently(id);
                    await SendJsonAsync(stream, deleted ? 200 : 404, deleted ? "OK" : "Not Found", new { success = deleted }, ct);
                }
                else
                {
                    var restored = _host.Workspace.RestoreArchived(id);
                    await SendJsonAsync(stream, 200, "OK", new { success = true, restoredPath = restored }, ct);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or JsonException)
            {
                await SendJsonAsync(stream, 400, "Bad Request", new { error = ex.Message }, ct);
            }
            return true;
        }

        return false;
    }

    public async Task<object> GetStorageBreakdownAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && _breakdownCache != null && (DateTimeOffset.UtcNow - _breakdownUpdatedAt) < TimeSpan.FromSeconds(45))
            return _breakdownCache;

        await _breakdownLock.WaitAsync(ct);
        try
        {
            if (!forceRefresh && _breakdownCache != null && (DateTimeOffset.UtcNow - _breakdownUpdatedAt) < TimeSpan.FromSeconds(45))
                return _breakdownCache;

            long photos = 0, videos = 0, docs = 0, other = 0;
            bool truncated = false;
            var sw = Stopwatch.StartNew();

            var rootsToScan = CloudRoots()
                .Where(r => !string.Equals(r.Id, AppHost.SingleMountId, StringComparison.OrdinalIgnoreCase) && Directory.Exists(r.Root))
                .Select(r => r.Root)
                .ToList();
            if (rootsToScan.Count == 0 && Directory.Exists(UploadDirectory))
                rootsToScan.Add(UploadDirectory);

            await Task.Run(() =>
            {
                var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = 4 };
                foreach (var root in rootsToScan)
                {
                    try
                    {
                        foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opt))
                        {
                            if (sw.Elapsed > TimeSpan.FromMilliseconds(2200) || ct.IsCancellationRequested) { truncated = true; break; }
                            var ext = f.Extension;
                            if (PhotoExts.Contains(ext)) photos += f.Length;
                            else if (VideoExts.Contains(ext)) videos += f.Length;
                            else if (DocExts.Contains(ext)) docs += f.Length;
                            else other += f.Length;
                        }
                    }
                    catch { }
                    if (truncated) break;
                }
            }, ct);

            var accounts = _host.Accounts.Values.Where(a => a.TotalBytes is not null).ToList();
            var unique = accounts.GroupBy(a => a.Email ?? a.Remote, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            long totalBytes = unique.Sum(a => a.TotalBytes ?? 0);
            long usedBytes = unique.Sum(a => a.UsedBytes ?? 0);
            long freeBytes = totalBytes > 0 ? Math.Max(0, totalBytes - usedBytes) : 0;

            _breakdownCache = new
            {
                photosBytes = photos,
                videosBytes = videos,
                documentsBytes = docs,
                otherBytes = other,
                totalBytes,
                usedBytes,
                freeBytes,
                accountCount = _host.Remotes.Count(r => !AppHost.IsGeneratedType(r.Type) && !string.IsNullOrWhiteSpace(r.Type)),
                truncated
            };
            _breakdownUpdatedAt = DateTimeOffset.UtcNow;
            return _breakdownCache;
        }
        finally
        {
            _breakdownLock.Release();
        }
    }
}
