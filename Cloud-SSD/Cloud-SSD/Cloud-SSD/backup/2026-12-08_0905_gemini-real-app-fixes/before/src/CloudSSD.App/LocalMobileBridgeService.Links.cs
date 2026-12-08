using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CloudSSD.Core;

namespace CloudSSD.App;

public sealed record ShareLinkDetails(
    string Id,
    string Name,
    string Path,
    string DirectUrl,
    string ViewerUrl,
    string EmbedUrl,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    int? MaxDownloads,
    int Downloads,
    bool Revoked,
    bool Usable,
    long? SizeBytes);

public sealed partial class LocalMobileBridgeService
{
    private static readonly HashSet<string> PreviewTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".json", ".xml", ".yaml", ".yml", ".csv", ".ini", ".cfg", ".conf",
        ".cs", ".js", ".ts", ".jsx", ".tsx", ".py", ".go", ".rs", ".java", ".html", ".css", ".scss",
        ".sh", ".ps1", ".bat", ".cmd", ".sql", ".env", ".gitignore"
    };

    /// <summary>Creates a share link and returns full metadata including both direct download (/s/) and web viewer (/v/) URLs.</summary>
    public ShareLinkDetails? CreateShareLinkDetails(string path, TimeSpan lifetime, int? maxDownloads)
    {
        var link = Shares.CreateLink(path, lifetime, maxDownloads);
        return link is null ? null : ToDetails(link);
    }

    public IReadOnlyList<ShareLinkDetails> GetShareLinksSnapshot() =>
        Shares.Links().Select(ToDetails).ToList();

    private ShareLinkDetails ToDetails(ShareLink l)
    {
        long? size = null;
        try
        {
            var fi = new FileInfo(l.Path);
            if (fi.Exists) size = fi.Length;
        }
        catch { }

        var now = DateTimeOffset.UtcNow;
        bool usable = !l.Revoked && l.ExpiresAt > now && (l.MaxDownloads is null || l.Downloads < l.MaxDownloads.Value) && size != null;
        return new ShareLinkDetails(
            l.Id,
            l.Name,
            l.Path,
            $"{LocalUrl}s/{l.Id}",
            $"{LocalUrl}v/{l.Id}",
            $"{LocalUrl}v/{l.Id}/embed",
            l.CreatedAt,
            l.ExpiresAt,
            l.MaxDownloads,
            l.Downloads,
            l.Revoked,
            usable,
            size);
    }

    private async Task<bool> TryHandleLinksRouteAsync(
        string method,
        string path,
        Dictionary<string, string> queryParams,
        Dictionary<string, string> headers,
        NetworkStream stream,
        CancellationToken ct)
    {
        if (path.Equals("/api/links", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "GET") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use GET." }, ct); return true; }
            await SendJsonAsync(stream, 200, "OK", new { links = GetShareLinksSnapshot() }, ct);
            return true;
        }

        if (path.Equals("/api/links/create", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }

            string? rawPath = queryParams.GetValueOrDefault("path");
            double hours = double.TryParse(queryParams.GetValueOrDefault("hours"), System.Globalization.CultureInfo.InvariantCulture, out var hq) ? hq : 24;
            int? maxDownloads = int.TryParse(queryParams.GetValueOrDefault("maxDownloads"), out var mdq) && mdq > 0 ? mdq : null;

            var bodyText = await ReadSmallBodyAsync(stream, headers, 16 * 1024, ct);
            if (!string.IsNullOrWhiteSpace(bodyText))
            {
                try
                {
                    using var doc = JsonDocument.Parse(bodyText);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("path", out var pProp) && pProp.ValueKind == JsonValueKind.String)
                        rawPath = pProp.GetString();
                    if (root.TryGetProperty("hours", out var hProp) && hProp.TryGetDouble(out var hb))
                        hours = hb;
                    if (root.TryGetProperty("maxDownloads", out var mProp))
                    {
                        if (mProp.ValueKind == JsonValueKind.Null) maxDownloads = null;
                        else if (mProp.TryGetInt32(out var mb)) maxDownloads = mb > 0 ? mb : null;
                    }
                }
                catch (JsonException)
                {
                    await SendJsonAsync(stream, 400, "Bad Request", new { error = "Invalid JSON payload." }, ct);
                    return true;
                }
            }

            if (string.IsNullOrWhiteSpace(rawPath))
            {
                await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing file path." }, ct);
                return true;
            }
            if (hours is <= 0 or > 24 * 365) hours = 24;

            string? resolved;
            try
            {
                resolved = ResolveShareableFilePath(rawPath);
            }
            catch (FsException fex)
            {
                await SendJsonAsync(stream, fex.Status, "Error", new { error = fex.Message }, ct);
                return true;
            }

            if (resolved is null || !File.Exists(resolved))
            {
                await SendJsonAsync(stream, 404, "Not Found", new { error = "File not found." }, ct);
                return true;
            }

            var created = CreateShareLinkDetails(resolved, TimeSpan.FromHours(hours), maxDownloads);
            if (created is null)
            {
                await SendJsonAsync(stream, 400, "Bad Request", new { error = "Could not create share link." }, ct);
                return true;
            }
            _host.Workspace.RecordActivity("SHARE_CREATED", created.Name, created.Path, $"Expires {hours:0.#}h", created.SizeBytes);
            await SendJsonAsync(stream, 201, "Created", new { success = true, link = created }, ct);
            return true;
        }

        if (path.Equals("/api/links/revoke", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "POST") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use POST." }, ct); return true; }
            string? id = queryParams.GetValueOrDefault("id");
            var bodyText = await ReadSmallBodyAsync(stream, headers, 4 * 1024, ct);
            if (!string.IsNullOrWhiteSpace(bodyText))
            {
                try
                {
                    using var doc = JsonDocument.Parse(bodyText);
                    if (doc.RootElement.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String)
                        id = idProp.GetString();
                }
                catch (JsonException) { }
            }
            if (string.IsNullOrWhiteSpace(id))
            {
                await SendJsonAsync(stream, 400, "Bad Request", new { error = "Missing share link id." }, ct);
                return true;
            }
            bool revoked = Shares.RevokeLink(id.Trim());
            if (!revoked)
            {
                await SendJsonAsync(stream, 404, "Not Found", new { error = "Share link not found." }, ct);
                return true;
            }
            _host.Workspace.RecordActivity("SHARE_REVOKED", id.Trim(), "", "Revoked share link");
            await SendJsonAsync(stream, 200, "OK", new { success = true, id = id.Trim() }, ct);
            return true;
        }

        return false;
    }

    private string? ResolveShareableFilePath(string raw)
    {
        raw = raw.Trim();
        // Virtual mobile path: "<rootId>:<rel>" (e.g. "cloudssd:Photos/img.jpg" or "disk_c:...")
        if (raw.Length > 2 && raw[1] != ':' && raw.Contains(':'))
        {
            bool disk = raw.StartsWith(DiskRootPrefix, StringComparison.OrdinalIgnoreCase);
            var t = ResolveCloudPath(disk ? DiskRoots() : BrowseRoots(), raw);
            if (disk && !IsInsideAny(CleanPath(t.FullPath), SharedRoots()))
                throw new FsException(403, "This place is not shared with connected devices.");
            return t.FullPath;
        }

        // Physical Windows path: allow only if inside mounted cloud roots, shared PC roots, or UploadDirectory
        var full = CleanPath(raw);
        var allowed = CloudRoots().Select(r => r.Root).Concat(SharedRoots()).Append(UploadDirectory);
        if (!IsInsideAny(full, allowed))
            throw new FsException(403, "Outside shared cloud or upload folders.");
        return full;
    }

    /// <summary>/v/&lt;id&gt; and /v/&lt;id&gt;/embed: rich HTML5 media & document web viewer for any active share link.</summary>
    private async Task HandleShareViewerAsync(string path, NetRoute route, NetworkStream stream, CancellationToken ct)
    {
        var tail = path.Length > 3 ? path[3..].Trim('/') : "";
        bool embed = tail.EndsWith("/embed", StringComparison.OrdinalIgnoreCase);
        var id = embed ? tail[..^6].Trim('/') : tail;

        var link = route == NetRoute.Other || id.Length == 0 ? null : Shares.UsableLink(id);
        var fi = link is null ? null : new FileInfo(link.Path);
        if (link is null || fi is null || !fi.Exists)
        {
            var errHtml = """
                <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
                <title>Link Unavailable · Cloud-SSD</title>
                <style>body{margin:0;background:#0b0f17;color:#e5e7eb;font-family:system-ui,-apple-system,sans-serif;display:grid;place-items:center;min-height:100vh}
                .card{background:#121826;border:1px solid #243044;border-radius:16px;padding:32px;max-width:420px;text-align:center}
                h1{margin:0 0 8px;font-size:20px}p{margin:0;color:#94a3b8;font-size:14px;line-height:1.5}</style></head>
                <body><div class="card"><h1>Link Expired or Removed</h1><p>This Cloud-SSD share link is no longer active or was revoked by its owner.</p></div></body></html>
                """;
            await SendResponseAsync(stream, 404, "Not Found", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(errHtml), ct);
            return;
        }

        string ext = fi.Extension.ToLowerInvariant();
        string inlineUrl = $"/s/{Uri.EscapeDataString(link.Id)}?inline=1";
        string dlUrl = $"/s/{Uri.EscapeDataString(link.Id)}?dl=1";
        string safeName = WebUtility.HtmlEncode(link.Name);
        string sizeText = WebUtility.HtmlEncode(ByteSize.Format(fi.Length));

        string previewHtml;
        if (ext is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".bmp" or ".svg")
        {
            previewHtml = $"<img class=\"media-img\" src=\"{inlineUrl}\" alt=\"{safeName}\" />";
        }
        else if (ext is ".mp4" or ".webm" or ".mov" or ".mkv" or ".m4v")
        {
            previewHtml = $"<video class=\"media-video\" controls playsinline preload=\"metadata\" src=\"{inlineUrl}\"></video>";
        }
        else if (ext is ".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" or ".opus")
        {
            previewHtml = $"<div class=\"audio-box\"><div class=\"audio-icon\">♪</div><div class=\"audio-title\">{safeName}</div><audio controls src=\"{inlineUrl}\"></audio></div>";
        }
        else if (ext == ".pdf")
        {
            previewHtml = $"<iframe class=\"media-pdf\" src=\"{inlineUrl}\" title=\"{safeName}\"></iframe>";
        }
        else if (PreviewTextExtensions.Contains(ext) && fi.Length <= 512 * 1024)
        {
            string textSnippet = "";
            try
            {
                using var fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                int take = (int)Math.Min(128 * 1024, fi.Length);
                var buf = new byte[take];
                int read = await fs.ReadAsync(buf, ct);
                textSnippet = Encoding.UTF8.GetString(buf, 0, read) + (fi.Length > take ? "\n\n… (truncated for web preview — click Download for full file)" : "");
            }
            catch { textSnippet = "Unable to preview this text file."; }
            previewHtml = $"<pre class=\"code-preview\"><code>{WebUtility.HtmlEncode(textSnippet)}</code></pre>";
        }
        else
        {
            previewHtml = $"<div class=\"file-fallback\"><div class=\"file-ext\">{WebUtility.HtmlEncode(ext.TrimStart('.').ToUpperInvariant() is { Length: > 0 } ex ? ex : "FILE")}</div><div class=\"file-name\">{safeName}</div><div class=\"file-size\">{sizeText}</div><a class=\"btn-primary\" href=\"{dlUrl}\">Download File</a></div>";
        }

        if (embed)
        {
            var embedDoc = $$"""
                <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
                <title>{{safeName}} · Cloud-SSD</title>
                <style>*{box-sizing:border-box}html,body{margin:0;width:100%;height:100%;background:#090d14;color:#e5e7eb;font-family:system-ui,-apple-system,sans-serif;display:flex;align-items:center;justify-content:center;overflow:hidden}
                .media-img,.media-video{max-width:100%;max-height:100%;object-fit:contain}.media-pdf{width:100%;height:100%;border:0}
                .code-preview{margin:0;padding:18px;width:100%;height:100%;overflow:auto;font-size:13px;line-height:1.5;background:#0e1420}
                .audio-box,.file-fallback{text-align:center;padding:24px}.btn-primary{display:inline-block;margin-top:14px;padding:10px 18px;background:#3b82f6;color:#fff;text-decoration:none;border-radius:10px;font-weight:600}</style>
                </head><body>{{previewHtml}}</body></html>
                """;
            await SendResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(embedDoc), ct);
            return;
        }

        var rem = link.ExpiresAt - DateTimeOffset.UtcNow;
        string expLabel = rem.TotalDays >= 1 ? $"{(int)rem.TotalDays}d {rem.Hours}h left"
            : rem.TotalHours >= 1 ? $"{(int)rem.TotalHours}h {rem.Minutes}m left"
            : $"{Math.Max(1, (int)rem.TotalMinutes)}m left";
        string dlCounter = link.MaxDownloads is { } max ? $"{link.Downloads} / {max} downloads" : $"{link.Downloads} downloads";
        string safeViewerUrl = WebUtility.HtmlEncode($"{LocalUrl}v/{link.Id}");
        string safeEmbedTag = WebUtility.HtmlEncode($"<iframe src=\"{LocalUrl}v/{link.Id}/embed\" width=\"800\" height=\"500\" style=\"border:0;border-radius:12px\" allowfullscreen></iframe>");

        var fullDoc = $$"""
            <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>{{safeName}} · Cloud-SSD Shared File</title>
            <style>
            *{box-sizing:border-box}
            body{margin:0;background:#0b0f17;color:#f1f5f9;font-family:system-ui,-apple-system,Segoe UI,sans-serif;min-height:100vh;display:flex;flex-direction:column}
            header{display:flex;flex-wrap:wrap;align-items:center;gap:12px;justify-content:space-between;padding:14px 20px;background:#121826;border-bottom:1px solid #222d40}
            .brand{display:flex;align-items:center;gap:10px;min-width:0}
            .badge{background:linear-gradient(135deg,#3b82f6,#6366f1);color:#fff;font-weight:700;font-size:12px;padding:5px 10px;border-radius:8px;flex-shrink:0}
            .title{font-weight:600;font-size:16px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;max-width:42vw}
            .meta{display:flex;flex-wrap:wrap;gap:8px;font-size:12px;color:#94a3b8;align-items:center}
            .pill{background:#1a2232;border:1px solid #28354b;padding:4px 9px;border-radius:999px}
            .actions{display:flex;gap:8px;flex-wrap:wrap}
            .btn,.btn-primary{border:1px solid #2b384e;background:#1a2232;color:#e2e8f0;padding:8px 14px;border-radius:10px;font-size:13px;font-weight:600;cursor:pointer;text-decoration:none;display:inline-flex;align-items:center;gap:6px}
            .btn-primary{background:#3b82f6;border-color:#3b82f6;color:#fff}
            .btn:hover{background:#222c3f}.btn-primary:hover{background:#2563eb}
            main{flex:1;display:flex;align-items:center;justify-content:center;padding:20px;min-height:0}
            .stage{width:100%;max-width:1100px;height:calc(100vh - 140px);min-height:320px;background:#0e1420;border:1px solid #1e293b;border-radius:16px;display:flex;align-items:center;justify-content:center;overflow:hidden;padding:12px}
            .media-img,.media-video{max-width:100%;max-height:100%;border-radius:8px;object-fit:contain}
            .media-pdf{width:100%;height:100%;border:0;border-radius:8px;background:#fff}
            .code-preview{width:100%;height:100%;margin:0;padding:16px;overflow:auto;font-family:ui-monospace,Consolas,monospace;font-size:13px;line-height:1.55;color:#cbd5e1;text-align:left}
            .audio-box,.file-fallback{text-align:center;padding:32px}
            .audio-icon,.file-ext{display:inline-grid;place-items:center;width:68px;height:68px;border-radius:18px;background:#1e293b;color:#60a5fa;font-size:22px;font-weight:700;margin-bottom:14px}
            .audio-title,.file-name{font-size:18px;font-weight:600;margin-bottom:6px}.file-size{color:#94a3b8;font-size:13px;margin-bottom:16px}
            #embed-panel{display:none;max-width:1100px;width:100%;margin:0 auto 14px;background:#121826;border:1px solid #243044;border-radius:12px;padding:10px 14px;font-size:12px}
            #embed-panel input{width:100%;margin-top:6px;background:#0b0f17;color:#93c5fd;border:1px solid #263246;border-radius:8px;padding:7px 10px;font-family:monospace}
            </style></head><body>
            <header>
              <div class="brand">
                <span class="badge">Cloud-SSD</span>
                <div>
                  <div class="title">{{safeName}}</div>
                  <div class="meta"><span class="pill">{{sizeText}}</span><span class="pill">{{WebUtility.HtmlEncode(expLabel)}}</span><span class="pill">{{WebUtility.HtmlEncode(dlCounter)}}</span></div>
                </div>
              </div>
              <div class="actions">
                <button class="btn" onclick="copyUrl('{{safeViewerUrl}}', this)">Copy Link</button>
                <button class="btn" onclick="toggleEmbed()">Embed</button>
                <a class="btn-primary" href="{{dlUrl}}">Download</a>
              </div>
            </header>
            <div id="embed-panel">
              <div style="color:#94a3b8">Embed this file on any HTML page on your home network / tailnet:</div>
              <input readonly value="{{safeEmbedTag}}" onclick="this.select();document.execCommand('copy')" />
            </div>
            <main><div class="stage">{{previewHtml}}</div></main>
            <script>
            function copyUrl(u, btn){if(navigator.clipboard)navigator.clipboard.writeText(u);btn.textContent='Copied!';setTimeout(()=>btn.textContent='Copy Link',1600);}
            function toggleEmbed(){var p=document.getElementById('embed-panel');p.style.display=p.style.display==='block'?'none':'block';}
            </script></body></html>
            """;
        await SendResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(fullDoc), ct);
    }
}
