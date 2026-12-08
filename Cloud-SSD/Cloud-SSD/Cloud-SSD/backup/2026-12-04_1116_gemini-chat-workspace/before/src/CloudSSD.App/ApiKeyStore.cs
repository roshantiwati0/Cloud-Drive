using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudSSD.Core;

namespace CloudSSD.App;

public sealed class ApiKeyRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string KeyHash { get; set; } = "";
    public List<string> Scopes { get; set; } = ["files:upload", "files:read"];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public bool Revoked { get; set; }
}

/// <summary>
/// Manages scoped external developer bearer tokens ("cssd_live_...").
/// Only SHA-256 hashes and prefixes are stored on disk; plaintext tokens are returned once at creation.
/// </summary>
public sealed class ApiKeyStore
{
    public const string TokenPrefix = "cssd_live_";

    private readonly string _file;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _lock = new();
    private List<ApiKeyRecord> _keys;
    private string? _lastDiskSnapshot;

    public ApiKeyStore(string file, Func<DateTimeOffset>? now = null)
    {
        _file = file;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _keys = Load(out _lastDiskSnapshot);
    }

    public (ApiKeyRecord Record, string PlaintextToken) CreateKey(string name, IReadOnlyList<string>? scopes = null, TimeSpan? lifetime = null)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? "External API Key" : name.Trim();
        if (cleanName.Length > 60) cleanName = cleanName[..60];

        var normalizedScopes = (scopes is { Count: > 0 } ? scopes : ["files:upload", "files:read"])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim().ToLowerInvariant())
            .Distinct()
            .ToList();
        if (normalizedScopes.Count == 0) normalizedScopes.Add("files:upload");

        var secretHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var token = TokenPrefix + secretHex;
        var now = _now();
        var rec = new ApiKeyRecord
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
            Name = cleanName,
            Prefix = token[..Math.Min(token.Length, TokenPrefix.Length + 6)],
            KeyHash = Hash(token),
            Scopes = normalizedScopes,
            CreatedAt = now,
            ExpiresAt = lifetime is { } life && life > TimeSpan.Zero ? now + life : null,
            Revoked = false
        };

        lock (_lock)
        {
            SyncFromDiskLocked();
            _keys.Insert(0, rec);
            Save();
        }
        return (rec, token);
    }

    public IReadOnlyList<ApiKeyRecord> List()
    {
        lock (_lock)
        {
            SyncFromDiskLocked();
            return _keys.Select(Clone).ToList();
        }
    }

    public ApiKeyRecord? ValidateBearer(string? token, string? requiredScope = null)
    {
        if (string.IsNullOrWhiteSpace(token) || !token.StartsWith(TokenPrefix, StringComparison.Ordinal))
            return null;

        var incomingHash = Encoding.ASCII.GetBytes(Hash(token.Trim()));
        var now = _now();
        lock (_lock)
        {
            SyncFromDiskLocked();
            foreach (var k in _keys)
            {
                if (k.Revoked) continue;
                if (k.ExpiresAt is { } exp && exp <= now) continue;
                var storedHash = Encoding.ASCII.GetBytes(k.KeyHash);
                if (storedHash.Length != incomingHash.Length) continue;
                if (!CryptographicOperations.FixedTimeEquals(storedHash, incomingHash)) continue;
                if (!string.IsNullOrEmpty(requiredScope) &&
                    !k.Scopes.Contains(requiredScope, StringComparer.OrdinalIgnoreCase) &&
                    !k.Scopes.Contains("*", StringComparer.Ordinal))
                    return null;

                k.LastUsedAt = now;
                Save();
                return Clone(k);
            }
        }
        return null;
    }

    public bool Revoke(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (_lock)
        {
            SyncFromDiskLocked();
            var match = _keys.FirstOrDefault(k => string.Equals(k.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is null || match.Revoked) return false;
            match.Revoked = true;
            Save();
            return true;
        }
    }

    private void SyncFromDiskLocked()
    {
        if (!File.Exists(_file))
        {
            if (_lastDiskSnapshot != null)
            {
                _keys = [];
                _lastDiskSnapshot = null;
            }
            return;
        }

        var loaded = Load(out var raw);
        if (raw != null && !string.Equals(raw, _lastDiskSnapshot, StringComparison.Ordinal))
        {
            _keys = loaded;
            _lastDiskSnapshot = raw;
        }
    }

    private List<ApiKeyRecord> Load(out string? rawSnapshot)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (!File.Exists(_file))
                {
                    rawSnapshot = null;
                    return [];
                }
                var raw = File.ReadAllText(_file);
                rawSnapshot = raw;
                return JsonSerializer.Deserialize<List<ApiKeyRecord>>(raw, JsonSettingsStore.Options) ?? [];
            }
            catch (IOException) when (attempt == 0)
            {
                Thread.Sleep(10);
            }
            catch
            {
                rawSnapshot = null;
                return [];
            }
        }
        rawSnapshot = null;
        return [];
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var json = JsonSerializer.Serialize(_keys, JsonSettingsStore.Options);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _file, overwrite: true);
            _lastDiskSnapshot = json;
        }
        catch { }
    }

    private static string Hash(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();

    private static ApiKeyRecord Clone(ApiKeyRecord k) => new()
    {
        Id = k.Id,
        Name = k.Name,
        Prefix = k.Prefix,
        KeyHash = k.KeyHash,
        Scopes = [.. k.Scopes],
        CreatedAt = k.CreatedAt,
        ExpiresAt = k.ExpiresAt,
        LastUsedAt = k.LastUsedAt,
        Revoked = k.Revoked
    };
}
