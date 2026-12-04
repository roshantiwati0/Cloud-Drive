using System.IO.Compression;
using System.Text.Json;
using CloudSSD.Core;

namespace CloudSSD.App;

public sealed record ConfigBackupManifest(DateTimeOffset CreatedAt, string AppVersion, IReadOnlyList<string> Files);

public sealed record ConfigRestoreResult(bool Success, string Message, string? SafetyBackupPath, IReadOnlyList<string> RestoredFiles);

/// <summary>
/// Exports and restores a portable ZIP backup of Cloud-SSD configuration files (settings, API key metadata,
/// and exported game library JSON), creating a safety backup before overwriting existing files.
/// Safely handles live running instances without locking SQLite/LiteDB files.
/// </summary>
public static class ConfigBackupService
{
    public static readonly string[] SupportedEntries = ["settings.json", "api-keys.json"];

    public static ConfigBackupManifest Export(AppPaths paths, string destinationZipPath, AppHost? host = null)
    {
        if (string.IsNullOrWhiteSpace(destinationZipPath))
            throw new ArgumentException("Destination backup zip path is required.");

        var parent = Path.GetDirectoryName(Path.GetFullPath(destinationZipPath));
        if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);

        var tempZip = destinationZipPath + ".tmp";
        if (File.Exists(tempZip)) File.Delete(tempZip);

        var included = new List<string>();
        var candidateFiles = new (string EntryName, string SourcePath)[]
        {
            ("settings.json", paths.SettingsFile),
            ("api-keys.json", Path.Combine(paths.DataRoot, "api-keys.json"))
        };

        using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create))
        {
            foreach (var (entryName, srcPath) in candidateFiles)
            {
                if (!File.Exists(srcPath)) continue;
                var bytes = ReadSharedBytes(srcPath);
                var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                using var es = entry.Open();
                es.Write(bytes, 0, bytes.Length);
                included.Add(entryName);
            }

            if (host != null)
            {
                var gamesEntry = zip.CreateEntry("games.json", CompressionLevel.Optimal);
                using var gs = gamesEntry.Open();
                JsonSerializer.Serialize(gs, host.Library.All(), JsonSettingsStore.Options);
                included.Add("games.json");
            }

            var manifest = new ConfigBackupManifest(
                DateTimeOffset.UtcNow,
                typeof(ConfigBackupService).Assembly.GetName().Version?.ToString() ?? "1.0",
                included);
            var mEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
            using var ms = mEntry.Open();
            JsonSerializer.Serialize(ms, manifest, JsonSettingsStore.Options);
        }

        File.Move(tempZip, destinationZipPath, overwrite: true);
        return new ConfigBackupManifest(DateTimeOffset.UtcNow, typeof(ConfigBackupService).Assembly.GetName().Version?.ToString() ?? "1.0", included);
    }

    public static ConfigRestoreResult Restore(AppPaths paths, string backupZipPath)
    {
        if (string.IsNullOrWhiteSpace(backupZipPath) || !File.Exists(backupZipPath))
            return new ConfigRestoreResult(false, "Backup archive not found.", null, []);

        var allowed = SupportedEntries.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var staged = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var zip = ZipFile.OpenRead(backupZipPath);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (!allowed.Contains(name)) continue;
                using var src = entry.Open();
                using var ms = new MemoryStream();
                src.CopyTo(ms);
                var bytes = ms.ToArray();
                // Validate well-formed JSON before touching live config files
                using var _ = JsonDocument.Parse(bytes);
                staged[name] = bytes;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException)
        {
            return new ConfigRestoreResult(false, "Backup archive is invalid or corrupted: " + ex.Message, null, []);
        }

        if (staged.Count == 0)
            return new ConfigRestoreResult(false, "Backup archive contains no restorable Cloud-SSD configuration files.", null, []);

        // Save pre-restore safety snapshot
        string? safetyPath = null;
        try
        {
            var safetyDir = Path.Combine(paths.DataRoot, "Backups", "Config");
            Directory.CreateDirectory(safetyDir);
            safetyPath = Path.Combine(safetyDir, $"config-safety-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            Export(paths, safetyPath);
        }
        catch { safetyPath = null; }

        Directory.CreateDirectory(paths.DataRoot);
        var destMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["settings.json"] = paths.SettingsFile,
            ["api-keys.json"] = Path.Combine(paths.DataRoot, "api-keys.json")
        };

        var restored = new List<string>();
        foreach (var (name, bytes) in staged)
        {
            if (!destMap.TryGetValue(name, out var target)) continue;
            var tmp = target + ".restore.tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, target, overwrite: true);
            restored.Add(name);
        }

        return new ConfigRestoreResult(
            true,
            $"Restored {restored.Count} configuration file(s): {string.Join(", ", restored)}.",
            safetyPath,
            restored);
    }

    private static byte[] ReadSharedBytes(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }
}
