using System.Text.Json;
using CloudSSD.Core;
using Microsoft.Data.Sqlite;

namespace CloudSSD.App.Gemini;

public sealed record ChatAttachment(string Kind, string Name, string PathOrValue, string? MimeType = null);

public sealed class GeminiChatMessage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Role { get; set; } = "user"; // user | model
    public string Text { get; set; } = "";
    public string? Mode { get; set; }
    public string? ModelUsed { get; set; }
    public List<ChatAttachment> Attachments { get; set; } = new();
    public List<string> ToolActions { get; set; } = new();
    public List<string> Sources { get; set; } = new();
    public string? GeneratedMediaPath { get; set; }
    public string? GeneratedMediaKind { get; set; } // image | video | music
    public string? CanvasContent { get; set; }
    /// <summary>Something the user should know about how this reply came about (another model answered, cut off…).</summary>
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class GeminiChatThread
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = "New Chat";
    public string? GemId { get; set; }
    public string? Model { get; set; }
    public string? LatestCanvas { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<GeminiChatMessage> Messages { get; set; } = new();
}

public sealed class GeminiGem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string Emoji { get; set; } = "💎";
    public string Instructions { get; set; } = "";
    public string? PreferredModel { get; set; }
    public string? CloudFolder { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class GeminiNote
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Title { get; set; } = "Untitled Note";
    public string Content { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class GeminiLibraryItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Kind { get; set; } = "image"; // image | video | music | canvas | note
    public string Title { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string MimeType { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string Model { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class GeminiScheduledTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Title { get; set; } = "";
    public string Prompt { get; set; } = "";
    public int IntervalMinutes { get; set; } = 60;
    public bool Enabled { get; set; } = true;
    public DateTimeOffset? LastRunAt { get; set; }
    public DateTimeOffset NextRunAt { get; set; } = DateTimeOffset.UtcNow.AddMinutes(60);
    public string? LastResult { get; set; }

    /// <summary>One line for the task list: whether it is on, how often, and when it runs next / ran last.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string StatusLine
    {
        get
        {
            var every = IntervalMinutes >= 1440 && IntervalMinutes % 1440 == 0 ? $"{IntervalMinutes / 1440} day(s)"
                : IntervalMinutes >= 60 && IntervalMinutes % 60 == 0 ? $"{IntervalMinutes / 60} hour(s)"
                : $"{IntervalMinutes} min";
            var last = LastRunAt.HasValue ? $" · last run {LastRunAt.Value.LocalDateTime:d MMM HH:mm}" : " · not run yet";
            return Enabled
                ? $"On · every {every} · next {NextRunAt.LocalDateTime:d MMM HH:mm}{last}"
                : $"Paused · every {every}{last}";
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string ToggleLabel => Enabled ? "Pause" : "Resume";
}

/// <summary>
/// SQLite persistence for Gemini Chat conversations, custom Gems, Notes, Media Library, and Scheduled Tasks.
/// </summary>
public sealed class GeminiChatStore
{
    private readonly string _cs;

    public GeminiChatStore(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        _cs = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = true }.ToString();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"
PRAGMA journal_mode=WAL;
CREATE TABLE IF NOT EXISTS gemini_threads(id TEXT PRIMARY KEY, title TEXT NOT NULL, json TEXT NOT NULL, updated TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS gemini_gems(id TEXT PRIMARY KEY, json TEXT NOT NULL, updated TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS gemini_notes(id TEXT PRIMARY KEY, json TEXT NOT NULL, updated TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS gemini_library(id TEXT PRIMARY KEY, json TEXT NOT NULL, created TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS gemini_tasks(id TEXT PRIMARY KEY, json TEXT NOT NULL, next_run TEXT NOT NULL);
";
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    // ---- Threads ----
    public List<GeminiChatThread> ListThreads() => QueryAll<GeminiChatThread>("SELECT json FROM gemini_threads ORDER BY updated DESC");

    public GeminiChatThread? GetThread(string id) => QueryOne<GeminiChatThread>("SELECT json FROM gemini_threads WHERE id=$i", id);

    public void SaveThread(GeminiChatThread thread)
    {
        thread.UpdatedAt = DateTimeOffset.UtcNow;
        ExecuteUpsert("INSERT INTO gemini_threads(id, title, json, updated) VALUES($i,$t,$j,$u) ON CONFLICT(id) DO UPDATE SET title=$t, json=$j, updated=$u",
            ("$i", thread.Id), ("$t", thread.Title), ("$j", JsonSerializer.Serialize(thread, JsonSettingsStore.Options)), ("$u", thread.UpdatedAt.ToString("o")));
    }

    public void DeleteThread(string id) => ExecuteDelete("DELETE FROM gemini_threads WHERE id=$i", id);

    // ---- Gems ----
    public List<GeminiGem> ListGems() => QueryAll<GeminiGem>("SELECT json FROM gemini_gems ORDER BY updated DESC");

    public void SaveGem(GeminiGem gem)
    {
        gem.UpdatedAt = DateTimeOffset.UtcNow;
        ExecuteUpsert("INSERT INTO gemini_gems(id, json, updated) VALUES($i,$j,$u) ON CONFLICT(id) DO UPDATE SET json=$j, updated=$u",
            ("$i", gem.Id), ("$j", JsonSerializer.Serialize(gem, JsonSettingsStore.Options)), ("$u", gem.UpdatedAt.ToString("o")));
    }

    public void DeleteGem(string id) => ExecuteDelete("DELETE FROM gemini_gems WHERE id=$i", id);

    // ---- Notes ----
    public List<GeminiNote> ListNotes() => QueryAll<GeminiNote>("SELECT json FROM gemini_notes ORDER BY updated DESC");

    public void SaveNote(GeminiNote note)
    {
        note.UpdatedAt = DateTimeOffset.UtcNow;
        ExecuteUpsert("INSERT INTO gemini_notes(id, json, updated) VALUES($i,$j,$u) ON CONFLICT(id) DO UPDATE SET json=$j, updated=$u",
            ("$i", note.Id), ("$j", JsonSerializer.Serialize(note, JsonSettingsStore.Options)), ("$u", note.UpdatedAt.ToString("o")));
    }

    public void DeleteNote(string id) => ExecuteDelete("DELETE FROM gemini_notes WHERE id=$i", id);

    // ---- Library ----
    public List<GeminiLibraryItem> ListLibrary() => QueryAll<GeminiLibraryItem>("SELECT json FROM gemini_library ORDER BY created DESC");

    public void SaveLibraryItem(GeminiLibraryItem item)
    {
        ExecuteUpsert("INSERT INTO gemini_library(id, json, created) VALUES($i,$j,$c) ON CONFLICT(id) DO UPDATE SET json=$j, created=$c",
            ("$i", item.Id), ("$j", JsonSerializer.Serialize(item, JsonSettingsStore.Options)), ("$c", item.CreatedAt.ToString("o")));
    }

    public void DeleteLibraryItem(string id) => ExecuteDelete("DELETE FROM gemini_library WHERE id=$i", id);

    // ---- Scheduled Tasks ----
    public List<GeminiScheduledTask> ListTasks() => QueryAll<GeminiScheduledTask>("SELECT json FROM gemini_tasks ORDER BY next_run ASC");

    public void SaveTask(GeminiScheduledTask task)
    {
        ExecuteUpsert("INSERT INTO gemini_tasks(id, json, next_run) VALUES($i,$j,$n) ON CONFLICT(id) DO UPDATE SET json=$j, next_run=$n",
            ("$i", task.Id), ("$j", JsonSerializer.Serialize(task, JsonSettingsStore.Options)), ("$n", task.NextRunAt.ToString("o")));
    }

    public void DeleteTask(string id) => ExecuteDelete("DELETE FROM gemini_tasks WHERE id=$i", id);

    private List<T> QueryAll<T>(string sql)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read())
        {
            try
            {
                if (JsonSerializer.Deserialize<T>(r.GetString(0), JsonSettingsStore.Options) is { } item)
                    list.Add(item);
            }
            catch (JsonException) { }
        }
        return list;
    }

    private T? QueryOne<T>(string sql, string id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$i", id);
        var raw = cmd.ExecuteScalar() as string;
        if (raw is null) return default;
        try { return JsonSerializer.Deserialize<T>(raw, JsonSettingsStore.Options); }
        catch (JsonException) { return default; }
    }

    private void ExecuteUpsert(string sql, params (string Key, string Value)[] args)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
        cmd.ExecuteNonQuery();
    }

    private void ExecuteDelete(string sql, string id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$i", id);
        cmd.ExecuteNonQuery();
    }
}
