namespace CloudSSD.Core;

public sealed record UploadRoutingOption(string Mode, string Title, string Description);

/// <summary>
/// rclone union create policies that control which connected account receives new uploads.
/// Changes and deletes continue to target where the file already lives ("epmfs").
/// </summary>
public static class UploadRoutingModes
{
    public const string MostFreeSpace = "mfs";
    public const string LeastUsed = "lus";
    public const string PriorityOrder = "ff";
    public const string BalancedRandom = "rand";

    public static readonly IReadOnlyList<UploadRoutingOption> All =
    [
        new(MostFreeSpace, "Most free space (Recommended)", "Sends new uploads to the account with the most available storage."),
        new(LeastUsed, "Least used space", "Spreads new uploads to whichever account currently uses the fewest bytes."),
        new(PriorityOrder, "Priority order (fill first)", "Uploads to your #1 account until full or read-only, then falls back down your list."),
        new(BalancedRandom, "Balanced random", "Distributes uploads evenly across writable connected accounts.")
    ];

    public static string Normalize(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        LeastUsed => LeastUsed,
        PriorityOrder => PriorityOrder,
        BalancedRandom => BalancedRandom,
        _ => MostFreeSpace
    };
}

public sealed class UploadRoutingSettings
{
    public string Mode { get; set; } = UploadRoutingModes.MostFreeSpace;
    public List<string> PriorityRemotes { get; set; } = new();

    /// <summary>
    /// Orders <paramref name="remotes"/> with any listed in <see cref="PriorityRemotes"/> first (in priority order),
    /// followed by any remaining remotes in their original order.
    /// </summary>
    public static IReadOnlyList<string> OrderRemotes(IReadOnlyList<string> remotes, UploadRoutingSettings? routing)
    {
        if (routing?.PriorityRemotes is not { Count: > 0 } prio || remotes.Count <= 1)
            return remotes;

        var set = new HashSet<string>(remotes, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>(remotes.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in prio)
        {
            var match = remotes.FirstOrDefault(x => string.Equals(x, r, StringComparison.OrdinalIgnoreCase));
            if (match != null && seen.Add(match)) ordered.Add(match);
        }
        foreach (var r in remotes)
            if (set.Contains(r) && seen.Add(r)) ordered.Add(r);
        return ordered;
    }
}

/// <summary>Optional display and quota metadata for S3-compatible buckets connected as remotes.</summary>
public sealed class S3AccountMeta
{
    public string Provider { get; set; } = "S3";
    public string Bucket { get; set; } = "";
    public string? Endpoint { get; set; }
    public string? Region { get; set; }
    public long? QuotaBytes { get; set; }
}
