using System.Net.Sockets;
using System.Text.Json;
using CloudSSD.Core;
using CloudSSD.Mount;

namespace CloudSSD.App;

public sealed partial class LocalMobileBridgeService
{
    private async Task<bool> TryHandleStorageRouteAsync(
        string method,
        string path,
        Dictionary<string, string> queryParams,
        Dictionary<string, string> headers,
        NetworkStream stream,
        Caller caller,
        CancellationToken ct)
    {
        if (path.Equals("/api/storage/quota", StringComparison.OrdinalIgnoreCase))
        {
            if (method != "GET") { await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use GET." }, ct); return true; }
            if (queryParams.GetValueOrDefault("refresh") == "1")
                await _host.RefreshAccountsAsync(ct, TimeSpan.Zero);

            await SendJsonAsync(stream, 200, "OK", BuildQuotaSnapshot(), ct);
            return true;
        }

        if (path.Equals("/api/storage/routing", StringComparison.OrdinalIgnoreCase))
        {
            if (method == "GET")
            {
                await SendJsonAsync(stream, 200, "OK", BuildRoutingSnapshot(), ct);
                return true;
            }
            if (method != "POST")
            {
                await SendJsonAsync(stream, 405, "Method Not Allowed", new { error = "Use GET or POST." }, ct);
                return true;
            }

            string? reqMode = queryParams.GetValueOrDefault("mode");
            List<string>? reqPriority = null;
            string? moveRemote = queryParams.GetValueOrDefault("move");
            string? moveDir = queryParams.GetValueOrDefault("dir");

            var bodyText = await ReadSmallBodyAsync(stream, headers, 16 * 1024, ct);
            if (!string.IsNullOrWhiteSpace(bodyText))
            {
                try
                {
                    using var doc = JsonDocument.Parse(bodyText);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("mode", out var mProp) && mProp.ValueKind == JsonValueKind.String)
                        reqMode = mProp.GetString();
                    if (root.TryGetProperty("priorityRemotes", out var pProp) && pProp.ValueKind == JsonValueKind.Array)
                    {
                        reqPriority = pProp.EnumerateArray()
                            .Where(x => x.ValueKind == JsonValueKind.String)
                            .Select(x => x.GetString() ?? "")
                            .Where(s => !string.IsNullOrWhiteSpace(s))
                            .ToList();
                    }
                    if (root.TryGetProperty("move", out var mvProp) && mvProp.ValueKind == JsonValueKind.String)
                        moveRemote = mvProp.GetString();
                    if (root.TryGetProperty("dir", out var dirProp) && dirProp.ValueKind == JsonValueKind.String)
                        moveDir = dirProp.GetString();
                }
                catch (JsonException)
                {
                    await SendJsonAsync(stream, 400, "Bad Request", new { error = "Invalid JSON payload." }, ct);
                    return true;
                }
            }

            if (reqMode != null && !UploadRoutingModes.All.Any(o => string.Equals(o.Mode, reqMode.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                await SendJsonAsync(stream, 400, "Bad Request", new { error = $"Invalid upload routing mode '{reqMode}'. Use mfs, lus, ff, or rand." }, ct);
                return true;
            }

            if (!string.IsNullOrWhiteSpace(moveRemote) && reqPriority is null)
            {
                reqPriority = MoveRemoteInPriority(moveRemote.Trim(), string.Equals(moveDir, "down", StringComparison.OrdinalIgnoreCase) ? 1 : -1);
            }

            await _host.SetUploadRoutingAsync(reqMode, reqPriority, waitForMount: false, ct);
            await SendJsonAsync(stream, 200, "OK", new
            {
                success = true,
                mode = _host.Settings.UploadRouting.Mode,
                priorityRemotes = _host.Settings.UploadRouting.PriorityRemotes,
                routing = BuildRoutingSnapshot()
            }, ct);
            return true;
        }

        return false;
    }

    private List<string> MoveRemoteInPriority(string remote, int delta)
    {
        var realRemotes = _host.Remotes.Where(r => !AppHost.IsGeneratedType(r.Type) && !string.IsNullOrWhiteSpace(r.Type)).Select(r => r.Name).ToList();
        var current = UploadRoutingSettings.OrderRemotes(realRemotes, _host.Settings.UploadRouting).ToList();
        var idx = current.FindIndex(r => string.Equals(r, remote, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            var next = Math.Clamp(idx + delta, 0, current.Count - 1);
            if (next != idx)
            {
                var item = current[idx];
                current.RemoveAt(idx);
                current.Insert(next, item);
            }
        }
        return current;
    }

    public object BuildRoutingSnapshot()
    {
        var routing = _host.Settings.UploadRouting;
        var mode = UploadRoutingModes.Normalize(routing.Mode);
        var realRemotes = _host.Remotes.Where(r => !AppHost.IsGeneratedType(r.Type) && !string.IsNullOrWhiteSpace(r.Type)).ToList();
        var orderedNames = UploadRoutingSettings.OrderRemotes(realRemotes.Select(r => r.Name).ToList(), routing);
        return new
        {
            mode,
            priorityRemotes = orderedNames,
            options = UploadRoutingModes.All.Select(o => new { mode = o.Mode, title = o.Title, description = o.Description, active = o.Mode == mode }).ToList(),
            orderedAccounts = orderedNames.Select((name, idx) => new { remote = name, name = _host.AccountName(name), priority = idx + 1 }).ToList()
        };
    }

    public object BuildQuotaSnapshot()
    {
        var realRemotes = _host.Remotes.Where(r => !AppHost.IsGeneratedType(r.Type) && !string.IsNullOrWhiteSpace(r.Type)).ToList();
        var orderedNames = UploadRoutingSettings.OrderRemotes(realRemotes.Select(r => r.Name).ToList(), _host.Settings.UploadRouting);
        var priorityMap = orderedNames.Select((n, i) => (n, i + 1)).ToDictionary(x => x.n, x => x.Item2, StringComparer.OrdinalIgnoreCase);

        var accounts = new List<object>();
        var distinctForTotals = new List<CloudAccountInfo>();
        var seenEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in realRemotes.OrderBy(r => priorityMap.GetValueOrDefault(r.Name, int.MaxValue)))
        {
            var info = _host.Accounts.GetValueOrDefault(r.Name);
            var provider = Providers.ProviderRegistry.ForBackend(r.Type)?.DisplayName ?? r.Type;
            var name = _host.AccountName(r.Name);
            long? used = info?.UsedBytes;
            long? total = info?.TotalBytes;
            long? free = info?.FreeBytes;
            double? pct = total > 0 && used is { } u ? Math.Round(Math.Clamp(u * 100.0 / total.Value, 0, 100), 1) : null;
            string health = info is { Reachable: false } ? "error"
                : pct is null ? "muted"
                : pct >= 90 ? "error"
                : pct >= 70 ? "warn"
                : "ok";

            accounts.Add(new
            {
                remote = r.Name,
                name,
                provider,
                backend = r.Type,
                displayName = info?.DisplayName,
                usedBytes = used,
                totalBytes = total,
                freeBytes = free,
                usedPercent = pct,
                health,
                reachable = info?.Reachable,
                priority = priorityMap.GetValueOrDefault(r.Name, 0)
            });

            if (info is { TotalBytes: not null })
            {
                var dedupeKey = info.Email ?? info.Remote;
                if (seenEmails.Add(dedupeKey)) distinctForTotals.Add(info);
            }
        }

        long totalUsed = distinctForTotals.Sum(a => a.UsedBytes ?? 0);
        long totalCap = distinctForTotals.Sum(a => a.TotalBytes ?? 0);
        long totalFree = distinctForTotals.Sum(a => a.FreeBytes ?? Math.Max(0, (a.TotalBytes ?? 0) - (a.UsedBytes ?? 0)));
        double? totalPct = totalCap > 0 ? Math.Round(Math.Clamp(totalUsed * 100.0 / totalCap, 0, 100), 1) : null;

        return new
        {
            refreshedAt = _host.AccountsRefreshedAt == default ? (DateTime?)null : _host.AccountsRefreshedAt,
            totalUsedBytes = totalCap > 0 ? totalUsed : (long?)null,
            totalCapacityBytes = totalCap > 0 ? totalCap : (long?)null,
            totalFreeBytes = totalCap > 0 ? totalFree : (long?)null,
            usedPercent = totalPct,
            health = totalPct is null ? "muted" : totalPct >= 90 ? "error" : totalPct >= 70 ? "warn" : "ok",
            routing = BuildRoutingSnapshot(),
            accounts
        };
    }
}
