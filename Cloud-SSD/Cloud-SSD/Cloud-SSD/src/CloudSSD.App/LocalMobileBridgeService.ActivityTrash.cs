using System.IO.Compression;
using System.Net.Sockets;
using System.Text.Json;
using CloudSSD.Core;

namespace CloudSSD.App;

public sealed partial class LocalMobileBridgeService
{
    private const int MaxBatchZipEntries = 5000;

    /// <summary>
    /// /api/fs/batch-zip: packages multiple selected files and folders into a ZIP archive and streams it cleanly.
    /// Accepts ?paths=id1|id2 (or JSON body { paths: [...], name: "files.zip" }).
    /// </summary>
    private async Task HandleFsBatchZipAsync(
        Dictionary<string, string> q,
        Dictionary<string, string> headers,
        NetworkStream stream,
        string clientIp,
        CancellationToken ct)
    {
        var rawPaths = new List<string>();
        string zipName = q.GetValueOrDefault("name") ?? "cloudssd-selection.zip";

        var pathsParam = q.GetValueOrDefault("paths");
        if (!string.IsNullOrWhiteSpace(pathsParam))
        {
            if (pathsParam.TrimStart().StartsWith('['))
            {
                try
                {
                    using var doc = JsonDocument.Parse(pathsParam);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        rawPaths.AddRange(doc.RootElement.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? ""));
                }
                catch (JsonException) { throw new FsException(400, "Invalid paths list."); }
            }
            else
            {
                rawPaths.AddRange(pathsParam.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
        }

        var bodyText = await ReadSmallBodyAsync(stream, headers, 64 * 1024, ct);
        if (!string.IsNullOrWhiteSpace(bodyText))
        {
            try
            {
                using var doc = JsonDocument.Parse(bodyText);
                var root = doc.RootElement;
                if (root.TryGetProperty("paths", out var pProp) && pProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in pProp.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                            rawPaths.Add(item.GetString()!);
                }
                if (root.TryGetProperty("name", out var nProp) && nProp.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(nProp.GetString()))
                    zipName = nProp.GetString()!;
            }
            catch (JsonException) { throw new FsException(400, "Invalid JSON payload."); }
        }

        var cleanPaths = rawPaths.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (cleanPaths.Count == 0) throw new FsException(400, "Select at least one file or folder.");

        var resolved = cleanPaths.Select(p => Target(new Dictionary<string, string> { ["path"] = p })).ToList();
        zipName = SafeZipName(zipName);

        var tempZip = Path.Combine(Path.GetTempPath(), $"cssd_zip_{Guid.NewGuid():N}.zip");
        try
        {
            await Task.Run(() =>
            {
                using var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create);
                var usedEntryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int count = 0;

                string ReserveEntryName(string candidate)
                {
                    candidate = candidate.Replace('\\', '/').TrimStart('/');
                    if (usedEntryNames.Add(candidate)) return candidate;
                    var dir = Path.GetDirectoryName(candidate)?.Replace('\\', '/') ?? "";
                    var stem = Path.GetFileNameWithoutExtension(candidate);
                    var ext = Path.GetExtension(candidate);
                    for (int n = 2; n < 10000; n++)
                    {
                        var next = (string.IsNullOrEmpty(dir) ? "" : dir + "/") + $"{stem} ({n}){ext}";
                        if (usedEntryNames.Add(next)) return next;
                    }
                    return candidate;
                }

                void AddFile(FileInfo file, string entryPath)
                {
                    if (file.Name.EndsWith(PartSuffix, StringComparison.OrdinalIgnoreCase)) return;
                    if (count >= MaxBatchZipEntries) throw new FsException(413, $"Selection exceeds {MaxBatchZipEntries} files.");
                    count++;
                    var finalName = ReserveEntryName(entryPath);
                    var entry = zip.CreateEntry(finalName, CompressionLevel.Fastest);
                    using var dst = entry.Open();
                    using var src = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    src.CopyTo(dst, 128 * 1024);
                }

                void AddDirectory(DirectoryInfo dir, string prefix)
                {
                    var opt = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
                    foreach (var child in dir.EnumerateFileSystemInfos("*", opt))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (child is FileInfo f) AddFile(f, $"{prefix}/{f.Name}");
                        else if (child is DirectoryInfo sub) AddDirectory(sub, $"{prefix}/{sub.Name}");
                    }
                }

                foreach (var target in resolved)
                {
                    ct.ThrowIfCancellationRequested();
                    var info = Existing(target);
                    if (info is FileInfo f) AddFile(f, f.Name);
                    else if (info is DirectoryInfo d) AddDirectory(d, d.Name);
                }
            }, ct);

            await SendFileAsync(new FileInfo(tempZip) is var zfi ? zfi : throw new FsException(500, "Failed to build archive."),
                headers, stream, clientIp, "application/zip", $"attachment; filename=\"{zipName}\"", "download", ct);
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }

    private static string SafeZipName(string raw)
    {
        var clean = new string(raw.Trim().Select(c => c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : c).ToArray());
        if (string.IsNullOrWhiteSpace(clean)) clean = "cloudssd-selection.zip";
        if (!clean.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) clean += ".zip";
        return clean;
    }

    private async Task<bool> TryHandleActivityTrashRouteAsync(
        string method,
        string path,
        Dictionary<string, string> queryParams,
        Dictionary<string, string> headers,
        NetworkStream stream,
        CancellationToken ct)
    {
        if (path.Equals("/api/activity/logs", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "GET") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use GET." }, ct); return true; }
            int limit = int.TryParse(queryParams.GetValueOrDefault("limit"), out var l) ? Math.Clamp(l, 1, 200) : 50;
            var filterDev = queryParams.GetValueOrDefault("deviceId")?.Trim();

            var devices = _host.Settings.MobileBridge.PairedDevices;
            var devNames = devices.ToDictionary(d => d.Id, d => d.Name, StringComparer.OrdinalIgnoreCase);
            var ids = !string.IsNullOrEmpty(filterDev) ? [filterDev] : devices.Select(d => d.Id).ToList();

            var entries = new List<(DateTimeOffset At, string DeviceId, AccessLogEntry Entry)>();
            foreach (var did in ids)
                foreach (var e in AccessLog.Read(did, limit))
                    entries.Add((e.At, did, e));

            var merged = _host.Workspace.ListActivities(limit).Select(a => (a.At, (object)new
            {
                at = a.At,
                deviceId = "workspace",
                deviceName = "PC Workspace",
                category = a.Action,
                route = a.Detail,
                target = a.TargetName,
                path = a.Path,
                bytes = a.Bytes,
                allowed = true
            })).Concat(entries.Select(x => (x.At, (object)new
            {
                at = x.At,
                deviceId = x.DeviceId,
                deviceName = devNames.GetValueOrDefault(x.DeviceId, x.DeviceId),
                category = x.Entry.Category,
                route = x.Entry.Route,
                target = x.Entry.Target,
                path = x.Entry.Target,
                bytes = (long?)null,
                allowed = x.Entry.Allowed
            })))
            .OrderByDescending(x => x.At)
            .Take(limit)
            .Select(x => x.Item2)
            .ToList();

            await SendJsonAsync(stream, 200, "OK", new { logs = merged }, ct);
            return true;
        }

        if (path.Equals("/api/trash/list", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "GET") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use GET." }, ct); return true; }
            var filterDev = queryParams.GetValueOrDefault("deviceId")?.Trim();
            var devices = _host.Settings.MobileBridge.PairedDevices;
            var ids = !string.IsNullOrEmpty(filterDev) ? [filterDev] : devices.Select(d => d.Id).ToList();

            var items = new List<object>();
            foreach (var did in ids)
            {
                foreach (var d in DeleteLog.ForDevice(did))
                {
                    bool inBin = !string.IsNullOrWhiteSpace(d.Bin) && DeleteLog.InBin(d);
                    items.Add(new
                    {
                        id = d.Id,
                        at = d.At,
                        deviceId = d.DeviceId,
                        deviceName = d.DeviceName,
                        name = d.Name,
                        where = d.Where,
                        folder = d.Folder,
                        bin = d.Bin,
                        inBin,
                        originalPath = d.OriginalPath
                    });
                }
            }

            var (binBytes, binItems) = RecycleBin.Size();
            await SendJsonAsync(stream, 200, "OK", new
            {
                recycleBinBytes = binBytes,
                recycleBinItems = binItems,
                items
            }, ct);
            return true;
        }

        if (path.Equals("/api/trash/restore", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }
            string? id = queryParams.GetValueOrDefault("id");
            var body = await ReadSmallBodyAsync(stream, headers, 4 * 1024, ct);
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("id", out var p) && p.ValueKind == JsonValueKind.String) id = p.GetString();
                }
                catch (JsonException) { }
            }
            if (string.IsNullOrWhiteSpace(id))
            {
                await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing deleted item id." }, ct);
                return true;
            }
            try
            {
                var restoredPath = DeleteLog.Restore(id.Trim());
                await SendJsonAsync(stream, 200, "OK", new { success = true, restoredPath }, ct);
            }
            catch (InvalidOperationException ex)
            {
                await SendJsonAsync(stream, 404, "Not Found", new { success = false, error = ex.Message }, ct);
            }
            return true;
        }

        if (path.Equals("/api/trash/empty", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }
            bool ok = await Task.Run(RecycleBin.Empty, ct);
            await SendJsonAsync(stream, 200, "OK", new { success = ok }, ct);
            return true;
        }

        return false;
    }
}
