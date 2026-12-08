using System.Text.Json;
using CloudSSD.Core;

namespace CloudSSD.App;

public sealed class StarredEntry
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsDir { get; set; }
    public long SizeBytes { get; set; }
    public string DriveLabel { get; set; } = "";
    public DateTimeOffset StarredAt { get; set; }
}

public sealed class FolderStyleEntry
{
    public string Path { get; set; } = "";
    public string Color { get; set; } = "#3B82F6";
    public string IconKey { get; set; } = "folder";
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class RecentEntry
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsDir { get; set; }
    public long SizeBytes { get; set; }
    public string Action { get; set; } = "Opened";
    public DateTimeOffset OpenedAt { get; set; }
}

public sealed class ArchivedEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public string ArchivePath { get; set; } = "";
    public bool IsDir { get; set; }
    public long SizeBytes { get; set; }
    public DateTimeOffset ArchivedAt { get; set; }
}

public sealed class WorkspaceActivityEntry
{
    public string Id { get; set; } = "";
    public string Action { get; set; } = "";
    public string TargetName { get; set; } = "";
    public string Path { get; set; } = "";
    public string Detail { get; set; } = "";
    public long? Bytes { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class WorkspaceMetaData
{
    public List<StarredEntry> Starred { get; set; } = [];
    public Dictionary<string, FolderStyleEntry> Folders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<RecentEntry> Recent { get; set; } = [];
    public List<ArchivedEntry> Archived { get; set; } = [];
}

/// <summary>
/// Persists 9Drive-style workspace metadata: Starred items, custom folder colors &amp; icons,
/// Recent opened/modified items, Archived items, and unified Workspace Activity audit log.
/// </summary>
public sealed class WorkspaceMetaStore
{
    public const string DefaultFolderColor = "#3B82F6";
    public const string DefaultFolderIcon = "folder";

    public static readonly string[] PresetColors =
    [
        "#3B82F6", "#84CC16", "#22D3EE", "#FACC15",
        "#F97316", "#EF4444", "#A855F7", "#14B8A6"
    ];

    public static readonly (string Key, string Label, string Glyph)[] PresetIcons =
    [
        ("folder", "Folder", "\uE8B7"),
        ("folder-open", "Folder Open", "\uE838"),
        ("briefcase", "Work", "\uE821"),
        ("archive", "Archive", "\uF012"),
        ("cloud", "Cloud", "\uE753"),
        ("hard-drive", "Drive", "\uEDA2"),
        ("database", "Database", "\uF259"),
        ("image", "Photos", "\uEB9F"),
        ("video", "Videos", "\uE714"),
        ("music", "Music", "\uEC4F"),
        ("code", "Code", "\uE943"),
        ("book", "Docs", "\uE82D"),
        ("shield", "Private", "\uEA18"),
        ("star", "Favorites", "\uE734"),
        ("rocket", "Projects", "\uF577"),
        ("users", "Shared", "\uE716")
    ];

    private readonly string _metaFile;
    private readonly string _activityFile;
    private readonly string _archiveDir;
    private readonly object _lock = new();
    private WorkspaceMetaData _meta;
    private List<WorkspaceActivityEntry> _activities;
    private string? _lastMetaJson;

    public WorkspaceMetaStore(string dataRoot)
    {
        _metaFile = Path.Combine(dataRoot, "workspace-meta.json");
        _activityFile = Path.Combine(dataRoot, "activity-journal.json");
        _archiveDir = Path.Combine(dataRoot, "archive");
        _meta = LoadJson(_metaFile, () => new WorkspaceMetaData(), out _lastMetaJson);
        _activities = LoadJson(_activityFile, () => new List<WorkspaceActivityEntry>(), out _);
    }

    public event Action? Changed;

    private static string NormPath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        try { return Path.GetFullPath(raw.Trim()).TrimEnd('\\', '/'); }
        catch { return raw.Trim().TrimEnd('\\', '/'); }
    }

    private void SyncMetaLocked()
    {
        if (!File.Exists(_metaFile)) return;
        try
        {
            var raw = File.ReadAllText(_metaFile);
            if (!string.Equals(raw, _lastMetaJson, StringComparison.Ordinal))
            {
                var loaded = JsonSerializer.Deserialize<WorkspaceMetaData>(raw, JsonSettingsStore.Options);
                if (loaded != null)
                {
                    loaded.Folders = new Dictionary<string, FolderStyleEntry>(loaded.Folders ?? [], StringComparer.OrdinalIgnoreCase);
                    _meta = loaded;
                    _lastMetaJson = raw;
                }
            }
        }
        catch { }
    }

    private void SaveMetaLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_metaFile)!);
            var json = JsonSerializer.Serialize(_meta, JsonSettingsStore.Options);
            var tmp = _metaFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _metaFile, overwrite: true);
            _lastMetaJson = json;
        }
        catch { }
    }

    private void SaveActivityLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_activityFile)!);
            var json = JsonSerializer.Serialize(_activities, JsonSettingsStore.Options);
            var tmp = _activityFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _activityFile, overwrite: true);
        }
        catch { }
    }

    private static T LoadJson<T>(string file, Func<T> fallback, out string? rawSnapshot)
    {
        try
        {
            if (!File.Exists(file)) { rawSnapshot = null; return fallback(); }
            rawSnapshot = File.ReadAllText(file);
            return JsonSerializer.Deserialize<T>(rawSnapshot, JsonSettingsStore.Options) ?? fallback();
        }
        catch { rawSnapshot = null; return fallback(); }
    }

    public WorkspaceMetaData Snapshot()
    {
        lock (_lock)
        {
            SyncMetaLocked();
            return new WorkspaceMetaData
            {
                Starred = _meta.Starred.Select(s => new StarredEntry
                {
                    Path = s.Path, Name = s.Name, IsDir = s.IsDir, SizeBytes = s.SizeBytes,
                    DriveLabel = s.DriveLabel, StarredAt = s.StarredAt
                }).ToList(),
                Folders = _meta.Folders.ToDictionary(kv => kv.Key, kv => new FolderStyleEntry
                {
                    Path = kv.Value.Path, Color = kv.Value.Color, IconKey = kv.Value.IconKey, UpdatedAt = kv.Value.UpdatedAt
                }, StringComparer.OrdinalIgnoreCase),
                Recent = _meta.Recent.Select(r => new RecentEntry
                {
                    Path = r.Path, Name = r.Name, IsDir = r.IsDir, SizeBytes = r.SizeBytes,
                    Action = r.Action, OpenedAt = r.OpenedAt
                }).ToList(),
                Archived = _meta.Archived.Select(a => new ArchivedEntry
                {
                    Id = a.Id, Name = a.Name, OriginalPath = a.OriginalPath, ArchivePath = a.ArchivePath,
                    IsDir = a.IsDir, SizeBytes = a.SizeBytes, ArchivedAt = a.ArchivedAt
                }).ToList()
            };
        }
    }

    public bool IsStarred(string path)
    {
        var np = NormPath(path);
        if (np.Length == 0) return false;
        lock (_lock)
        {
            SyncMetaLocked();
            return _meta.Starred.Any(s => string.Equals(NormPath(s.Path), np, StringComparison.OrdinalIgnoreCase));
        }
    }

    public bool ToggleStar(string path, string? name = null, bool isDir = false, long sizeBytes = 0, string? driveLabel = null)
    {
        var np = NormPath(path);
        if (np.Length == 0) return false;
        bool nowStarred;
        string itemName;
        lock (_lock)
        {
            SyncMetaLocked();
            var idx = _meta.Starred.FindIndex(s => string.Equals(NormPath(s.Path), np, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                itemName = _meta.Starred[idx].Name;
                _meta.Starred.RemoveAt(idx);
                nowStarred = false;
            }
            else
            {
                itemName = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(np) : name.Trim();
                if (string.IsNullOrEmpty(itemName)) itemName = np;
                _meta.Starred.Insert(0, new StarredEntry
                {
                    Path = np,
                    Name = itemName,
                    IsDir = isDir,
                    SizeBytes = sizeBytes,
                    DriveLabel = driveLabel ?? "",
                    StarredAt = DateTimeOffset.UtcNow
                });
                nowStarred = true;
            }
            SaveMetaLocked();
            RecordActivityLocked(nowStarred ? "STAR_ADDED" : "STAR_REMOVED", itemName, np, nowStarred ? "Pinned to Starred" : "Removed from Starred", sizeBytes > 0 ? sizeBytes : null);
        }
        Changed?.Invoke();
        return nowStarred;
    }

    public FolderStyleEntry GetFolderStyle(string folderPath)
    {
        var np = NormPath(folderPath);
        lock (_lock)
        {
            SyncMetaLocked();
            if (_meta.Folders.TryGetValue(np, out var entry))
                return new FolderStyleEntry { Path = entry.Path, Color = entry.Color, IconKey = entry.IconKey, UpdatedAt = entry.UpdatedAt };
        }
        return new FolderStyleEntry { Path = np, Color = DefaultFolderColor, IconKey = DefaultFolderIcon, UpdatedAt = DateTimeOffset.MinValue };
    }

    public FolderStyleEntry SetFolderStyle(string folderPath, string? color, string? iconKey)
    {
        var np = NormPath(folderPath);
        var cleanColor = string.IsNullOrWhiteSpace(color) || !color.Trim().StartsWith('#') ? DefaultFolderColor : color.Trim().ToUpperInvariant();
        var cleanIcon = string.IsNullOrWhiteSpace(iconKey) ? DefaultFolderIcon : iconKey.Trim().ToLowerInvariant();
        FolderStyleEntry saved;
        lock (_lock)
        {
            SyncMetaLocked();
            saved = new FolderStyleEntry
            {
                Path = np,
                Color = cleanColor,
                IconKey = cleanIcon,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _meta.Folders[np] = saved;
            SaveMetaLocked();
            RecordActivityLocked("FOLDER_STYLED", Path.GetFileName(np), np, $"Color {cleanColor}, icon {cleanIcon}");
        }
        Changed?.Invoke();
        return saved;
    }

    public void RecordRecent(string path, string? name = null, bool isDir = false, long sizeBytes = 0, string action = "Opened")
    {
        var np = NormPath(path);
        if (np.Length == 0) return;
        var itemName = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(np) : name.Trim();
        lock (_lock)
        {
            SyncMetaLocked();
            _meta.Recent.RemoveAll(r => string.Equals(NormPath(r.Path), np, StringComparison.OrdinalIgnoreCase));
            _meta.Recent.Insert(0, new RecentEntry
            {
                Path = np,
                Name = itemName,
                IsDir = isDir,
                SizeBytes = sizeBytes,
                Action = action,
                OpenedAt = DateTimeOffset.UtcNow
            });
            if (_meta.Recent.Count > 60) _meta.Recent.RemoveRange(60, _meta.Recent.Count - 60);
            SaveMetaLocked();
            RecordActivityLocked(action.ToUpperInvariant().Replace(' ', '_'), itemName, np, action, sizeBytes > 0 ? sizeBytes : null);
        }
        Changed?.Invoke();
    }

    public ArchivedEntry ArchiveItem(string fullPath)
    {
        var np = NormPath(fullPath);
        bool isDir = Directory.Exists(np);
        bool isFile = !isDir && File.Exists(np);
        if (!isDir && !isFile) throw new FileNotFoundException("File or folder not found.", np);

        long size = 0;
        if (isFile) size = new FileInfo(np).Length;
        else
        {
            try { size = new DirectoryInfo(np).EnumerateFiles("*", SearchOption.AllDirectories).Take(1000).Sum(f => f.Length); }
            catch { }
        }

        var id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        var name = Path.GetFileName(np);
        Directory.CreateDirectory(_archiveDir);
        var archiveDest = Path.Combine(_archiveDir, $"{id}_{name}");

        if (isFile)
        {
            try { File.Move(np, archiveDest); }
            catch (IOException)
            {
                File.Copy(np, archiveDest, overwrite: true);
                File.Delete(np);
            }
        }
        else
        {
            try { Directory.Move(np, archiveDest); }
            catch (IOException)
            {
                CopyDirectory(np, archiveDest);
                Directory.Delete(np, recursive: true);
            }
        }

        var rec = new ArchivedEntry
        {
            Id = id,
            Name = name,
            OriginalPath = np,
            ArchivePath = archiveDest,
            IsDir = isDir,
            SizeBytes = size,
            ArchivedAt = DateTimeOffset.UtcNow
        };
        lock (_lock)
        {
            SyncMetaLocked();
            _meta.Archived.Insert(0, rec);
            SaveMetaLocked();
            RecordActivityLocked("FILE_ARCHIVED", name, np, "Moved to Archived", size > 0 ? size : null);
        }
        Changed?.Invoke();
        return rec;
    }

    public string RestoreArchived(string id)
    {
        ArchivedEntry? rec;
        lock (_lock)
        {
            SyncMetaLocked();
            rec = _meta.Archived.FirstOrDefault(a => string.Equals(a.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        if (rec is null) throw new InvalidOperationException("Archived item not found.");

        var parent = Path.GetDirectoryName(rec.OriginalPath);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        var target = rec.OriginalPath;
        if (File.Exists(target) || Directory.Exists(target))
        {
            var stem = Path.GetFileNameWithoutExtension(rec.Name);
            var ext = rec.IsDir ? "" : Path.GetExtension(rec.Name);
            target = Path.Combine(parent ?? _archiveDir, $"{stem} (restored){ext}");
        }

        if (rec.IsDir && Directory.Exists(rec.ArchivePath))
        {
            try { Directory.Move(rec.ArchivePath, target); }
            catch (IOException)
            {
                CopyDirectory(rec.ArchivePath, target);
                Directory.Delete(rec.ArchivePath, recursive: true);
            }
        }
        else if (File.Exists(rec.ArchivePath))
        {
            try { File.Move(rec.ArchivePath, target); }
            catch (IOException)
            {
                File.Copy(rec.ArchivePath, target, overwrite: true);
                File.Delete(rec.ArchivePath);
            }
        }

        lock (_lock)
        {
            SyncMetaLocked();
            _meta.Archived.RemoveAll(a => string.Equals(a.Id, rec.Id, StringComparison.OrdinalIgnoreCase));
            SaveMetaLocked();
            RecordActivityLocked("ARCHIVE_RESTORED", rec.Name, target, "Restored from Archive", rec.SizeBytes > 0 ? rec.SizeBytes : null);
        }
        Changed?.Invoke();
        return target;
    }

    public bool DeleteArchivedPermanently(string id)
    {
        ArchivedEntry? rec;
        lock (_lock)
        {
            SyncMetaLocked();
            rec = _meta.Archived.FirstOrDefault(a => string.Equals(a.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (rec is null) return false;
            _meta.Archived.RemoveAll(a => string.Equals(a.Id, rec.Id, StringComparison.OrdinalIgnoreCase));
            SaveMetaLocked();
        }
        try
        {
            if (rec.IsDir && Directory.Exists(rec.ArchivePath)) Directory.Delete(rec.ArchivePath, recursive: true);
            else if (File.Exists(rec.ArchivePath)) File.Delete(rec.ArchivePath);
        }
        catch { }
        RecordActivity("ARCHIVE_DELETED", rec.Name, rec.OriginalPath, "Deleted permanently from Archive", rec.SizeBytes > 0 ? rec.SizeBytes : null);
        Changed?.Invoke();
        return true;
    }

    public void RecordActivity(string action, string targetName, string path = "", string detail = "", long? bytes = null)
    {
        lock (_lock)
        {
            RecordActivityLocked(action, targetName, path, detail, bytes);
        }
        Changed?.Invoke();
    }

    private void RecordActivityLocked(string action, string targetName, string path, string detail, long? bytes = null)
    {
        _activities.Insert(0, new WorkspaceActivityEntry
        {
            Id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(5)).ToLowerInvariant(),
            Action = action,
            TargetName = targetName,
            Path = path,
            Detail = detail,
            Bytes = bytes,
            At = DateTimeOffset.UtcNow
        });
        if (_activities.Count > 500) _activities.RemoveRange(500, _activities.Count - 500);
        SaveActivityLocked();
    }

    public IReadOnlyList<WorkspaceActivityEntry> ListActivities(int limit = 100)
    {
        lock (_lock)
        {
            return _activities.Take(Math.Clamp(limit, 1, 500)).ToList();
        }
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var f in Directory.EnumerateFiles(sourceDir))
            File.Copy(f, Path.Combine(destDir, Path.GetFileName(f)), overwrite: true);
        foreach (var d in Directory.EnumerateDirectories(sourceDir))
            CopyDirectory(d, Path.Combine(destDir, Path.GetFileName(d)));
    }
}
