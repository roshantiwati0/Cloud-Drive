using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CloudSSD.Core;

namespace CloudSSD.App;

public sealed partial class LocalMobileBridgeService
{
    private static readonly Regex MultipartBoundaryRegex = new(@"boundary=""?([^"";\s]+)""?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DispositionFilenameRegex = new(@"filename\*?=(?:UTF-8'')?""?([^"";\r\n]+)""?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Handles authenticated external developer uploads (`POST /api/v1/uploads`) using scoped `cssd_live_` bearer tokens
    /// (or paired device tokens with Uploads permission). Streams directly to a hidden `.cssd-part` file with zero full-file RAM buffering.
    /// </summary>
    private async Task<bool> TryHandlePublicUploadRouteAsync(
        string method,
        string path,
        Dictionary<string, string> q,
        Dictionary<string, string> headers,
        NetworkStream stream,
        string clientIp,
        string? bearerOrToken,
        Caller? pairedCaller,
        CancellationToken ct)
    {
        if (!path.Equals("/api/v1/uploads", StringComparison.OrdinalIgnoreCase)) return false;
        if (method != "POST")
        {
            await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct);
            return true;
        }

        // Authenticate via scoped API key OR paired caller with upload rights
        var apiKey = _host.ApiKeys.ValidateBearer(bearerOrToken, "files:upload");
        if (apiKey is null)
        {
            if (pairedCaller is null || !_host.Settings.MobileBridge.AllowUploads)
            {
                await DrainBrieflyAsync(stream, ct);
                await SendJsonAsync(stream, 401, "Unauthorized", new { error = "Valid Bearer API key (scope: files:upload) or paired upload permission required." }, ct);
                return true;
            }
        }

        // Resolve target directory: explicit ?path=<root:sub> OR first writable mounted cloud root OR UploadDirectory fallback
        string folder;
        string? explicitRootId = null;
        string spaceCheckDir;
        try
        {
            var requestedPath = q.GetValueOrDefault("path") ?? q.GetValueOrDefault("folder");
            if (!string.IsNullOrWhiteSpace(requestedPath))
            {
                var target = Target(new Dictionary<string, string> { ["path"] = requestedPath });
                RequireCreatable(target);
                Directory.CreateDirectory(target.FullPath);
                folder = target.FullPath;
                explicitRootId = target.Root.Id;
                spaceCheckDir = target.Root.CacheDir ?? target.FullPath;
            }
            else
            {
                var firstCloud = CloudRoots().FirstOrDefault(r => !r.ReadOnly
                    && !string.Equals(r.Id, AppHost.SingleMountId, StringComparison.OrdinalIgnoreCase)
                    && Directory.Exists(r.Root));
                if (firstCloud != null)
                {
                    folder = firstCloud.Root;
                    explicitRootId = firstCloud.Id;
                    spaceCheckDir = firstCloud.CacheDir ?? firstCloud.Root;
                }
                else
                {
                    Directory.CreateDirectory(UploadDirectory);
                    folder = UploadDirectory;
                    spaceCheckDir = UploadDirectory;
                }
            }
        }
        catch (FsException ex)
        {
            await DrainBrieflyAsync(stream, ct);
            await SendJsonAsync(stream, ex.Status, "Error", new { error = ex.Message }, ct);
            return true;
        }

        bool overwrite = q.GetValueOrDefault("overwrite") == "1" || q.GetValueOrDefault("overwrite") == "true";
        var contentType = headers.GetValueOrDefault("Content-Type") ?? "";
        var boundaryMatch = MultipartBoundaryRegex.Match(contentType);

        if (headers.TryGetValue("Expect", out var expectHeader) &&
            expectHeader.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), ct);
            await stream.FlushAsync(ct);
        }

        try
        {
            string savedName;
            long savedBytes;
            if (boundaryMatch.Success)
            {
                var fallbackName = q.GetValueOrDefault("filename") ?? $"upload-{DateTime.UtcNow:yyyyMMdd-HHmmss}.bin";
                (savedName, savedBytes) = await ReceiveMultipartFileAsync(
                    headers, stream, clientIp, folder, fallbackName, boundaryMatch.Groups[1].Value, overwrite, spaceCheckDir, apiKey, ct);
            }
            else
            {
                var rawName = q.GetValueOrDefault("filename") ?? headers.GetValueOrDefault("X-File-Name") ?? "";
                var fileName = SanitizeUploadFileName(rawName);
                if (string.IsNullOrEmpty(fileName))
                {
                    await DrainBrieflyAsync(stream, ct);
                    await SendJsonAsync(stream, 400, "Bad Request", new { error = "Provide ?filename=<name> query parameter, X-File-Name header, or multipart/form-data file upload." }, ct);
                    return true;
                }
                if (!overwrite) fileName = EnsureUniqueName(folder, fileName);
                savedBytes = await ReceiveFileAsync(headers, stream, clientIp, folder, fileName, overwrite, null, spaceCheckDir, ct);
                savedName = fileName;
            }

            string? virtualPath = explicitRootId != null ? $"{explicitRootId}:{savedName}" : null;
            var destFull = Path.Combine(folder, savedName);
            _host.Workspace.RecordRecent(destFull, savedName, isDir: false, savedBytes, "Uploaded");
            await SendJsonAsync(stream, 201, "Created", new
            {
                success = true,
                file = savedName,
                bytes = savedBytes,
                virtualPath,
                destination = Path.Combine(folder, savedName),
                keyId = apiKey?.Id,
                keyName = apiKey?.Name
            }, ct);
        }
        catch (FsException fex)
        {
            await DrainBrieflyAsync(stream, ct);
            await SendJsonAsync(stream, fex.Status, "Error", new { error = fex.Message }, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await DrainBrieflyAsync(stream, ct);
            await SendJsonAsync(stream, 500, "Error", new { error = ex.Message }, ct);
        }
        return true;
    }

    private async Task<(string FileName, long Bytes)> ReceiveMultipartFileAsync(
        Dictionary<string, string> headers,
        NetworkStream stream,
        string clientIp,
        string folder,
        string fallbackName,
        string boundary,
        bool overwrite,
        string spaceCheckedOn,
        ApiKeyRecord? apiKey,
        CancellationToken ct)
    {
        long contentLength = -1;
        if (headers.TryGetValue("Content-Length", out var clStr) && !long.TryParse(clStr, out contentLength)) contentLength = -1;
        bool chunked = headers.TryGetValue("Transfer-Encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase);
        if (contentLength < 0 && !chunked) throw new FsException(411, "Multipart upload requires Content-Length or Transfer-Encoding: chunked.");

        long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(spaceCheckedOn))!).AvailableFreeSpace;
        long budget = free - CacheReserveBytes;
        if (budget <= 0 || contentLength > budget)
            throw new FsException(507, $"Not enough free space on disk ({ByteSize.Format(Math.Max(0, free))} free).");

        Stream body = chunked ? new ChunkedBodyStream(stream) : stream;
        long maxRead = chunked ? budget : contentLength;
        long totalRead = 0;

        // 1. Read up to header terminator \r\n\r\n inside first 16 KB
        byte[] headerBuf = new byte[16 * 1024];
        int headerFilled = 0;
        int bodyOffset = -1;
        while (headerFilled < headerBuf.Length && totalRead < maxRead)
        {
            int toRead = (int)Math.Min(headerBuf.Length - headerFilled, maxRead - totalRead);
            int r = await ReadUploadBodyAsync(body, headerBuf.AsMemory(headerFilled, toRead), ct);
            if (r == 0) break;
            headerFilled += r;
            totalRead += r;

            int sep = IndexOfBytes(headerBuf.AsSpan(0, headerFilled), "\r\n\r\n"u8);
            if (sep >= 0)
            {
                bodyOffset = sep + 4;
                break;
            }
        }
        if (bodyOffset < 0) throw new FsException(400, "Malformed multipart/form-data header.");

        var partHeaders = Encoding.UTF8.GetString(headerBuf, 0, bodyOffset - 4);
        var mFile = DispositionFilenameRegex.Match(partHeaders);
        string rawName = mFile.Success ? Uri.UnescapeDataString(mFile.Groups[1].Value) : fallbackName;
        string finalName = SanitizeUploadFileName(rawName);
        if (string.IsNullOrEmpty(finalName)) finalName = SanitizeUploadFileName(fallbackName);
        if (!overwrite) finalName = EnsureUniqueName(folder, finalName);

        string dest = Path.Combine(folder, finalName);
        string part = Path.Combine(folder, $"{finalName}.{Guid.NewGuid():N}"[..Math.Min(finalName.Length + 9, 200)] + PartSuffix);

        byte[] marker = Encoding.UTF8.GetBytes("\r\n--" + boundary);
        int windowLen = Math.Max(64 * 1024, marker.Length * 4);
        byte[] work = new byte[windowLen + marker.Length];
        int buffered = headerFilled - bodyOffset;
        if (buffered > 0) Array.Copy(headerBuf, bodyOffset, work, 0, buffered);

        long written = 0;
        bool reachedBoundary = false;
        var sw = Stopwatch.StartNew();
        using var activity = BeginTransfer(DeviceActivityKind.Upload, finalName, contentLength > 0 ? contentLength : 0);

        try
        {
            await using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 64 * 1024, useAsync: true))
            {
                while (!reachedBoundary)
                {
                    if (buffered > 0)
                    {
                        int hit = IndexOfBytes(work.AsSpan(0, buffered), marker);
                        if (hit >= 0)
                        {
                            if (hit > 0)
                            {
                                await file.WriteAsync(work.AsMemory(0, hit), ct);
                                written += hit;
                                TrackBytes(hit, fromDevice: true);
                            }
                            reachedBoundary = true;
                            break;
                        }
                    }

                    if (totalRead >= maxRead)
                    {
                        // Flush whatever remains when EOF reached cleanly
                        if (buffered > 0)
                        {
                            await file.WriteAsync(work.AsMemory(0, buffered), ct);
                            written += buffered;
                            TrackBytes(buffered, fromDevice: true);
                        }
                        break;
                    }

                    // Keep tail marker.Length bytes inside buffer so boundary split across reads is still matched cleanly
                    if (buffered > marker.Length)
                    {
                        int flush = buffered - marker.Length;
                        await file.WriteAsync(work.AsMemory(0, flush), ct);
                        written += flush;
                        TrackBytes(flush, fromDevice: true);
                        Array.Copy(work, flush, work, 0, marker.Length);
                        buffered = marker.Length;
                    }

                    int spaceLeft = (int)Math.Min(work.Length - buffered, maxRead - totalRead);
                    if (spaceLeft <= 0) break;
                    int n = await ReadUploadBodyAsync(body, work.AsMemory(buffered, spaceLeft), ct);
                    if (n == 0)
                    {
                        if (buffered > 0)
                        {
                            await file.WriteAsync(work.AsMemory(0, buffered), ct);
                            written += buffered;
                            TrackBytes(buffered, fromDevice: true);
                        }
                        break;
                    }
                    buffered += n;
                    totalRead += n;
                }
            }

            // Drain remainder of final boundary trailer (\r\n--\r\n trailer <= 4 KB) if Content-Length wasn't fully consumed
            if (!chunked && totalRead < contentLength)
            {
                var drain = new byte[Math.Min(4096, (int)(contentLength - totalRead))];
                while (totalRead < contentLength)
                {
                    int n = await stream.ReadAsync(drain.AsMemory(0, (int)Math.Min(drain.Length, contentLength - totalRead)), ct);
                    if (n == 0) break;
                    totalRead += n;
                }
            }

            File.Move(part, dest, overwrite);
            double speed = written / (1024.0 * 1024.0) / Math.Max(0.01, sw.Elapsed.TotalSeconds);
            RecordTransfer(finalName, dest, written, "upload", apiKey?.Name ?? ResolveDeviceName(clientIp), clientIp, speed, "Completed");
            return (finalName, written);
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }

    private static int IndexOfBytes(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return -1;
        return haystack.IndexOf(needle);
    }

    private static string SanitizeUploadFileName(string raw)
    {
        var baseName = Path.GetFileName(raw.Trim());
        if (string.IsNullOrWhiteSpace(baseName)) return "";
        var clean = new string(baseName.Select(c => c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsControl(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return clean is "" or "." or ".." ? "" : clean;
    }

    private static string EnsureUniqueName(string folder, string fileName)
    {
        if (!File.Exists(Path.Combine(folder, fileName))) return fileName;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int i = 2; i < 10000; i++)
        {
            var cand = $"{stem} ({i}){ext}";
            if (!File.Exists(Path.Combine(folder, cand))) return cand;
        }
        return $"{stem}_{Guid.NewGuid():N}{ext}";
    }

    /// <summary>Handles /api/keys* and /api/config* routes (protected by PcControl / CLI key).</summary>
    private async Task<bool> TryHandlePublicKeysAndConfigRouteAsync(
        string method,
        string path,
        Dictionary<string, string> q,
        Dictionary<string, string> headers,
        NetworkStream stream,
        CancellationToken ct)
    {
        if (path.Equals("/api/keys", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "GET") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use GET." }, ct); return true; }
            var list = _host.ApiKeys.List().Select(k => new
            {
                id = k.Id,
                name = k.Name,
                prefix = k.Prefix,
                scopes = k.Scopes,
                createdAt = k.CreatedAt,
                expiresAt = k.ExpiresAt,
                lastUsedAt = k.LastUsedAt,
                revoked = k.Revoked
            }).ToList();
            await SendJsonAsync(stream, 200, "OK", new { keys = list }, ct);
            return true;
        }

        if (path.Equals("/api/keys/create", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }
            string? name = q.GetValueOrDefault("name");
            List<string>? scopes = null;
            int? days = int.TryParse(q.GetValueOrDefault("days"), out var d) && d > 0 ? d : null;

            var body = await ReadSmallBodyAsync(stream, headers, 8 * 1024, ct);
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("name", out var nProp) && nProp.ValueKind == JsonValueKind.String) name = nProp.GetString();
                    if (root.TryGetProperty("days", out var dProp) && dProp.TryGetInt32(out var dv) && dv > 0) days = dv;
                    if (root.TryGetProperty("scopes", out var sProp) && sProp.ValueKind == JsonValueKind.Array)
                        scopes = sProp.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToList();
                }
                catch (JsonException) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Invalid JSON." }, ct); return true; }
            }

            var (rec, token) = _host.ApiKeys.CreateKey(name ?? "API Key", scopes, days is { } dl ? TimeSpan.FromDays(dl) : null);
            await SendJsonAsync(stream, 201, "Created", new
            {
                success = true,
                token,
                key = new
                {
                    id = rec.Id,
                    name = rec.Name,
                    prefix = rec.Prefix,
                    scopes = rec.Scopes,
                    createdAt = rec.CreatedAt,
                    expiresAt = rec.ExpiresAt
                }
            }, ct);
            return true;
        }

        if (path.Equals("/api/keys/revoke", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }
            string? id = q.GetValueOrDefault("id");
            var body = await ReadSmallBodyAsync(stream, headers, 4 * 1024, ct);
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("id", out var iProp) && iProp.ValueKind == JsonValueKind.String) id = iProp.GetString();
                }
                catch (JsonException) { }
            }
            if (string.IsNullOrWhiteSpace(id)) { await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing key id." }, ct); return true; }
            bool ok = _host.ApiKeys.Revoke(id.Trim());
            await SendJsonAsync(stream, ok ? 200 : 404, ok ? "OK" : "Not Found", new { success = ok, id = id.Trim() }, ct);
            return true;
        }

        if (path.Equals("/api/config/backup", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }
            var destDir = Path.Combine(_host.Paths.DataRoot, "Backups", "Config");
            Directory.CreateDirectory(destDir);
            var outZip = Path.Combine(destDir, $"cloudssd-config-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            var manifest = ConfigBackupService.Export(_host.Paths, outZip, _host);
            await SendJsonAsync(stream, 200, "OK", new { success = true, path = outZip, files = manifest.Files }, ct);
            return true;
        }

        return false;
    }
}
