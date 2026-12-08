using System.Text.Json;
using CloudSSD.App;
using CloudSSD.Core;

namespace CloudSSD.Cli;

/// <summary>CLI commands for multi-cloud quotas, upload routing policies, share links, and API keys.</summary>
public static class DriveExtrasCli
{
    public static async Task<int> QuotaAsync(AppPaths paths, TextWriter o, TextWriter err, CancellationToken ct)
    {
        var r = await AppLink.GetAsync(paths, "/api/storage/quota", TimeSpan.FromSeconds(15), ct);
        if (!r.Ok || r.Json is not { } json)
        {
            err.WriteLine(Ansi.Yellow(r.Message));
            return 1;
        }

        if (json.TryGetProperty("totalCapacityBytes", out var cap) && cap.ValueKind == JsonValueKind.Number &&
            json.TryGetProperty("totalUsedBytes", out var used) && used.ValueKind == JsonValueKind.Number)
        {
            var pct = json.TryGetProperty("usedPercent", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0;
            o.WriteLine(Ansi.Bold($"Total Cloud Quota: {ByteSize.Format(used.GetInt64())} / {ByteSize.Format(cap.GetInt64())} ({pct:0.#}%)"));
        }
        else
        {
            o.WriteLine(Ansi.Bold("Connected Cloud Account Quotas"));
        }

        if (json.TryGetProperty("accounts", out var accs) && accs.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in accs.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) ? n.GetString() : "?";
                var prov = a.TryGetProperty("provider", out var pr) ? pr.GetString() : "";
                var prio = a.TryGetProperty("priority", out var pri) && pri.ValueKind == JsonValueKind.Number ? pri.GetInt32() : 0;
                var total = a.TryGetProperty("totalBytes", out var tb) && tb.ValueKind == JsonValueKind.Number ? tb.GetInt64() : (long?)null;
                var uBytes = a.TryGetProperty("usedBytes", out var ub) && ub.ValueKind == JsonValueKind.Number ? ub.GetInt64() : (long?)null;
                var pct = a.TryGetProperty("usedPercent", out var pc) && pc.ValueKind == JsonValueKind.Number ? $"{pc.GetDouble():0.#}%" : "—";
                var capText = total > 0 && uBytes != null ? $"{ByteSize.Format(uBytes.Value)} / {ByteSize.Format(total.Value)} ({pct})" : "Quota unknown";
                o.WriteLine($"  #{prio}  {Ansi.Bold(name ?? "")} ({prov}) — {capText}");
            }
        }
        return 0;
    }

    public static async Task<int> RoutingAsync(string[] args, AppPaths paths, TextWriter o, TextWriter err, CancellationToken ct)
    {
        if (args.Length >= 2)
        {
            var mode = args[1].Trim().ToLowerInvariant();
            if (!UploadRoutingModes.All.Any(m => m.Mode == mode))
            {
                err.WriteLine("Invalid routing mode. Choose one of: mfs (Most free space), lus (Least used), ff (Priority order), rand (Balanced random).");
                return 64;
            }
            var post = await AppLink.PostJsonAsync(paths, "/api/storage/routing", new { mode }, TimeSpan.FromSeconds(30), ct);
            if (post.Ok)
            {
                var opt = UploadRoutingModes.All.First(x => x.Mode == mode);
                o.WriteLine(Ansi.Green(Ansi.Tick) + $" Upload routing set to '{opt.Mode}' ({opt.Title}).");
                return 0;
            }
            // Fallback offline update when bridge isn't running
            var store = new JsonSettingsStore(paths.SettingsFile);
            var settings = store.Load();
            settings.UploadRouting.Mode = mode;
            store.Save(settings);
            o.WriteLine(Ansi.Green(Ansi.Tick) + $" Upload routing saved offline to '{mode}' (will apply when drives mount).");
            return 0;
        }

        var r = await AppLink.GetAsync(paths, "/api/storage/routing", TimeSpan.FromSeconds(10), ct);
        string active = UploadRoutingModes.Normalize(new JsonSettingsStore(paths.SettingsFile).Load().UploadRouting.Mode);
        if (r.Ok && r.Json is { } json && json.TryGetProperty("mode", out var mProp)) active = mProp.GetString() ?? active;
        o.WriteLine(Ansi.Bold("Upload Routing Policy:"));
        foreach (var opt in UploadRoutingModes.All)
        {
            var mark = opt.Mode == active ? Ansi.Green("● ") : "  ";
            o.WriteLine($"  {mark}{opt.Mode,-5} {opt.Title} — {Ansi.Gray(opt.Description)}");
        }
        return 0;
    }

    public static async Task<int> ShareAsync(string[] args, AppPaths paths, TextWriter o, TextWriter err, CancellationToken ct)
    {
        if (args.Length < 2 || args[1].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            var r = await AppLink.GetAsync(paths, "/api/links", TimeSpan.FromSeconds(10), ct);
            if (!r.Ok || r.Json is not { } json) { err.WriteLine(Ansi.Yellow(r.Message)); return 1; }
            var links = json.GetProperty("links");
            o.WriteLine(Ansi.Bold($"Share Links ({links.GetArrayLength()}):"));
            foreach (var l in links.EnumerateArray())
            {
                var id = l.GetProperty("id").GetString();
                var name = l.GetProperty("name").GetString();
                var usable = l.GetProperty("usable").GetBoolean();
                var viewer = l.GetProperty("viewerUrl").GetString();
                o.WriteLine($"  {(usable ? Ansi.Green("●") : Ansi.Gray("○"))} [{id}] {name} → {viewer}");
            }
            return 0;
        }

        if (args[1].Equals("revoke", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length < 3) { err.WriteLine("Usage: cpx share revoke <id>"); return 64; }
            var r = await AppLink.PostJsonAsync(paths, "/api/links/revoke", new { id = args[2] }, TimeSpan.FromSeconds(10), ct);
            o.WriteLine(r.Ok ? Ansi.Green(Ansi.Tick) + $" Revoked {args[2]}." : Ansi.Yellow(r.Message));
            return r.Ok ? 0 : 1;
        }

        var fullPath = Path.GetFullPath(Files.Place(args[1]));
        double hours = args.Length >= 3 && double.TryParse(args[2], out var h) && h > 0 ? h : 24;
        var created = await AppLink.PostJsonAsync(paths, "/api/links/create", new { path = fullPath, hours }, TimeSpan.FromSeconds(15), ct);
        if (!created.Ok || created.Json is not { } cj || !cj.TryGetProperty("link", out var ln))
        {
            err.WriteLine(Ansi.Yellow(created.Message));
            return 1;
        }
        o.WriteLine(Ansi.Green(Ansi.Tick) + $" Share link created for {ln.GetProperty("name").GetString()}:");
        o.WriteLine($"  Web Viewer : {ln.GetProperty("viewerUrl").GetString()}");
        o.WriteLine($"  Direct URL : {ln.GetProperty("directUrl").GetString()}");
        return 0;
    }

    public static int ApiKeys(string[] args, AppPaths paths, TextWriter o, TextWriter err)
    {
        var store = new ApiKeyStore(Path.Combine(paths.DataRoot, "api-keys.json"));
        var sub = args.Length >= 2 ? args[1].ToLowerInvariant() : "list";

        if (sub == "list")
        {
            var keys = store.List();
            o.WriteLine(Ansi.Bold($"Developer API Keys ({keys.Count}):"));
            foreach (var k in keys)
            {
                var st = k.Revoked ? Ansi.Gray("revoked") : Ansi.Green("active");
                o.WriteLine($"  [{k.Id}] {k.Prefix}...  {k.Name}  ({st}, scopes: {string.Join(",", k.Scopes)})");
            }
            return 0;
        }

        if (sub == "create")
        {
            var label = args.Length >= 3 ? string.Join(' ', args[2..]) : "CLI Key";
            var (rec, token) = store.CreateKey(label, ["files:upload", "files:read"]);
            o.WriteLine(Ansi.Green(Ansi.Tick) + $" Created API key '{rec.Name}' (id: {rec.Id}). Copy the token now:");
            o.WriteLine($"  {token}");
            return 0;
        }

        if (sub == "revoke")
        {
            if (args.Length < 3) { err.WriteLine("Usage: cpx apikeys revoke <id>"); return 64; }
            bool ok = store.Revoke(args[2]);
            o.WriteLine(ok ? Ansi.Green(Ansi.Tick) + $" Revoked {args[2]}." : Ansi.Yellow($"API key '{args[2]}' not found or already revoked."));
            return ok ? 0 : 1;
        }

        err.WriteLine("Usage: cpx apikeys <list|create [name]|revoke <id>>");
        return 64;
    }
}
