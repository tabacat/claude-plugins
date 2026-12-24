using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Aiflow.Core;
using Microsoft.Data.Sqlite;

namespace Aiflow.Service.Search;

/// <summary>
/// One text of the index. <paramref name="Kind"/>: <c>title</c>, <c>text</c>, <c>amendment</c>, <c>report</c> or
/// <c>message</c>. <paramref name="N"/>: its number inside its source; source and number are the <c>ref</c> of a hit.
/// </summary>
public sealed record SearchRow(int N, string Kind, bool Agent, string? At, string Body);

/// <summary>A source of the index: a session, or the task itself (<see cref="SearchSources.HeadId"/>).</summary>
public sealed record SearchSource(string Id, string Task, string Role, string? StartedAt);

/// <summary>What the index knows about a project: how many of its sessions are in it and how many are left.</summary>
public sealed record SearchProject(string Key, string Root, string Name, int Done, int Left);

/// <summary>
/// The search index of the chats, <c>&lt;home&gt;/search.db</c> (SQLite FTS5, WAL). It keeps the text of sessions whose files
/// are gone, so it is a file of its own beside <see cref="SessionStore"/>. Only the service writes it; <c>aiflow search</c>
/// opens it read only. A corrupt file is moved aside (<c>search.db.bad</c>) and created again; a database of a newer schema
/// is left alone.
/// </summary>
public sealed class SearchStore : IDisposable
{
    /// <summary>The schema version in <c>PRAGMA user_version</c>.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The file name in the aiflow home.</summary>
    public const string FileName = "search.db";

    /// <summary>The role of a coordinator chat; such a source has no task.</summary>
    public const string CoordinatorRole = "coordinator";

    private const int Corrupt = 11; // SQLITE_CORRUPT
    private const int NotADatabase = 26; // SQLITE_NOTADB

    private readonly SqliteConnection _db;

    private SearchStore(SqliteConnection db) => _db = db;

    /// <summary>The path of the index in <paramref name="home"/>.</summary>
    public static string PathIn(string home) => Path.Combine(home, FileName);

    /// <summary>
    /// Opens or creates the index of <paramref name="home"/>. Null: there is no search (a newer schema, or the file cannot
    /// be opened); <paramref name="log"/> gets one line about it.
    /// </summary>
    public static SearchStore? Open(string home, Action<string> log)
    {
        var path = PathIn(home);
        for (var attempt = 0; ; attempt++)
        {
            SqliteConnection? db = null;
            try
            {
                Directory.CreateDirectory(home);
                db = Connect(path, SqliteOpenMode.ReadWriteCreate);
                var version = Version(db);
                if (version > SchemaVersion)
                {
                    log($"{FileName}: schema {version} is newer than {SchemaVersion}, the chats are not indexed");
                    db.Dispose();
                    return null;
                }

                Exec(db, "PRAGMA journal_mode=WAL;");
                Exec(db, "PRAGMA synchronous=NORMAL;");
                Exec(db, """
                    CREATE TABLE IF NOT EXISTS project (
                        key TEXT PRIMARY KEY,
                        root TEXT NOT NULL,
                        name TEXT NOT NULL,
                        done INTEGER NOT NULL,
                        left INTEGER NOT NULL
                    );
                    CREATE TABLE IF NOT EXISTS source (
                        project TEXT NOT NULL,
                        id TEXT NOT NULL,
                        task TEXT NOT NULL,
                        role TEXT NOT NULL,
                        started_at TEXT NULL,
                        file_key TEXT NOT NULL,
                        indexed_at TEXT NOT NULL,
                        PRIMARY KEY (project, id)
                    );
                    CREATE TABLE IF NOT EXISTS message (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        project TEXT NOT NULL,
                        source TEXT NOT NULL,
                        task TEXT NOT NULL,
                        n INTEGER NOT NULL,
                        kind TEXT NOT NULL,
                        agent INTEGER NOT NULL,
                        at TEXT NULL,
                        hash TEXT NOT NULL,
                        body TEXT NOT NULL,
                        UNIQUE (project, source, n),
                        UNIQUE (project, task, hash)
                    );
                    CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                    CREATE VIRTUAL TABLE IF NOT EXISTS words USING fts5(
                        body, content='', contentless_delete=1, tokenize='unicode61 remove_diacritics 0');
                    """);
                Exec(db, $"PRAGMA user_version={SchemaVersion};");
                // most damage of the pages comes back as rows of the check, not as an error
                if (Scalar(db, "PRAGMA quick_check;") is not "ok" and var check)
                {
                    throw new SqliteException($"quick_check: {check}", Corrupt);
                }

                return new SearchStore(db);
            }
            catch (SqliteException e) when (attempt == 0 && e.SqliteErrorCode is Corrupt or NotADatabase)
            {
                db?.Dispose();
                log($"{FileName}: unreadable ({e.Message}), moved to {FileName}.bad and created again");
                MoveAside(path);
            }
            catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
            {
                db?.Dispose();
                log($"{FileName}: cannot be opened ({e.Message}), the chats are not indexed");
                return null;
            }
        }
    }

    /// <summary>
    /// Opens the index for a command, read only: it is never created or repaired. Null: there is no index yet. Throws
    /// <see cref="AiflowError"/> when it cannot be read.
    /// </summary>
    public static SearchStore? OpenRead(string home)
    {
        var path = PathIn(home);
        if (!File.Exists(path))
        {
            return null;
        }

        SqliteConnection? db = null;
        try
        {
            db = Connect(path, SqliteOpenMode.ReadOnly);
            var version = Version(db);
            if (version == SchemaVersion)
            {
                return new SearchStore(db);
            }

            db.Dispose();
            return version == 0
                ? null // the service is creating it right now
                : throw new AiflowError(Lang.L($"{FileName} создан более новой версией aiflow: выполните aiflow update",
                    $"{FileName} was created by a newer aiflow: run aiflow update"));
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            db?.Dispose();
            throw Unreadable(e);
        }
    }

    /// <summary>The error of a command for an index that cannot be read.</summary>
    public static AiflowError Unreadable(Exception e) => new(Lang.L(
        $"индекс поиска {FileName} не читается ({e.Message}); служба пересоздаст его при следующем запуске: aiflow down, затем aiflow up",
        $"the search index {FileName} cannot be read ({e.Message}); the service makes it again at its next start: aiflow down, then aiflow up"));

    /// <summary>The time as the index keeps it: UTC, sorts as text; null when it is not a time.</summary>
    public static string? Stamp(string? at) => Time.ParseIso(at) is { } t ? Stamp(t) : null;

    /// <summary>The time as the index keeps it.</summary>
    public static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The sources of a project: id → the key of its files and when it was indexed.</summary>
    public Dictionary<string, (string Key, DateTimeOffset At)> Indexed(string project)
    {
        var output = new Dictionary<string, (string, DateTimeOffset)>(StringComparer.Ordinal);
        using var cmd = Command("SELECT id, file_key, indexed_at FROM source WHERE project = $p;", ("$p", project));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            output[reader.GetString(0)] = (reader.GetString(1), Time.ParseIso(reader.GetString(2)) ?? default);
        }

        return output;
    }

    /// <summary>
    /// Replaces the rows of a source. A text that the task has already from another source is not stored twice: a resumed
    /// session repeats the history with its times.
    /// </summary>
    public void Save(string project, SearchSource source, string key, IEnumerable<SearchRow> rows, DateTimeOffset now)
    {
        using var tx = _db.BeginTransaction();
        Drop("project = $p AND source = $s", ("$p", project), ("$s", source.Id));
        using var insert = Command("""
            INSERT OR IGNORE INTO message (project, source, task, n, kind, agent, at, hash, body)
            VALUES ($p, $s, $t, $n, $kind, $agent, $at, $hash, $body) RETURNING id;
            """, ("$p", project), ("$s", source.Id), ("$t", source.Task), ("$n", 0), ("$kind", string.Empty), ("$agent", 0),
            ("$at", null), ("$hash", string.Empty), ("$body", string.Empty));
        using var words = Command("INSERT INTO words (rowid, body) VALUES ($id, $body);", ("$id", 0L), ("$body", string.Empty));
        foreach (var row in rows)
        {
            var at = Stamp(row.At);
            insert.Parameters["$n"].Value = row.N;
            insert.Parameters["$kind"].Value = row.Kind;
            insert.Parameters["$agent"].Value = row.Agent ? 1 : 0;
            insert.Parameters["$at"].Value = (object?)at ?? DBNull.Value;
            insert.Parameters["$hash"].Value = Hash(row.Kind == "message" ? $"{row.Agent}\n{row.At ?? $"{source.Id}:{row.N}"}\n{row.Body}" : $"{source.Id}:{row.N}");
            insert.Parameters["$body"].Value = row.Body;
            if (insert.ExecuteScalar() is long id)
            {
                words.Parameters["$id"].Value = id;
                words.Parameters["$body"].Value = SearchText.Norm(row.Body);
                words.ExecuteNonQuery();
            }
        }

        Run("""
            INSERT INTO source (project, id, task, role, started_at, file_key, indexed_at) VALUES ($p, $s, $t, $r, $started, $k, $now)
            ON CONFLICT(project, id) DO UPDATE SET task = excluded.task, role = excluded.role, started_at = excluded.started_at,
                file_key = excluded.file_key, indexed_at = excluded.indexed_at;
            """, ("$p", project), ("$s", source.Id), ("$t", source.Task), ("$r", source.Role), ("$started", Stamp(source.StartedAt)),
            ("$k", key), ("$now", Stamp(now)));
        tx.Commit();
    }

    /// <summary>The index knows about every change up to <paramref name="now"/>.</summary>
    public void Touch(DateTimeOffset now) =>
        Run("INSERT INTO meta (key, value) VALUES ('updated_at', $now) ON CONFLICT(key) DO UPDATE SET value = excluded.value;", ("$now", Stamp(now)));

    /// <summary>When the index was last up to date; null before its first pass ended.</summary>
    public DateTimeOffset? UpdatedAt() => Time.ParseIso(Scalar(_db, "SELECT value FROM meta WHERE key = 'updated_at';") as string);

    /// <summary>The projects of the index by name.</summary>
    public List<SearchProject> Projects()
    {
        var output = new List<SearchProject>();
        using var cmd = Command("SELECT key, root, name, done, left FROM project ORDER BY name, key;");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            output.Add(new SearchProject(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetInt32(4)));
        }

        return output;
    }

    /// <summary>Stores what is indexed of a project.</summary>
    public void SetProject(SearchProject p) => Run("""
        INSERT INTO project (key, root, name, done, left) VALUES ($k, $root, $name, $done, $left)
        ON CONFLICT(key) DO UPDATE SET root = excluded.root, name = excluded.name, done = excluded.done, left = excluded.left;
        """, ("$k", p.Key), ("$root", p.Root), ("$name", p.Name), ("$done", p.Done), ("$left", p.Left));

    /// <summary>
    /// Deletes the rows of every project that is not in <paramref name="keys"/>, and their text from the file. → the keys of
    /// the projects that went.
    /// </summary>
    public List<string> Keep(IReadOnlySet<string> keys)
    {
        var gone = new List<string>();
        using (var cmd = Command("SELECT key FROM project UNION SELECT DISTINCT project FROM source;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                if (!keys.Contains(reader.GetString(0)))
                {
                    gone.Add(reader.GetString(0));
                }
            }
        }

        if (gone.Count == 0)
        {
            return gone;
        }

        using (var tx = _db.BeginTransaction())
        {
            foreach (var key in gone)
            {
                Drop("project = $p", ("$p", key));
                Run("DELETE FROM source WHERE project = $p;", ("$p", key));
                Run("DELETE FROM project WHERE key = $p;", ("$p", key));
            }

            tx.Commit();
        }

        try
        {
            // a deleted row leaves its text in the free pages and its words in the segments
            Exec(_db, "INSERT INTO words (words) VALUES ('optimize');");
            Exec(_db, "VACUUM;");
            Exec(_db, "PRAGMA wal_checkpoint(TRUNCATE);");
        }
        catch (SqliteException)
        {
            // a search reads the file right now: the rows are gone, the pages are used again
        }

        return gone;
    }

    /// <summary>A command with its parameters.</summary>
    internal SqliteCommand Command(string sql, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return cmd;
    }

    public void Dispose() => _db.Dispose();

    // the rows of the messages and of their words
    private void Drop(string where, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        Run($"DELETE FROM words WHERE rowid IN (SELECT id FROM message WHERE {where});", parameters);
        Run($"DELETE FROM message WHERE {where};", parameters);
    }

    private void Run(string sql, params ReadOnlySpan<(string Name, object? Value)> parameters)
    {
        using var cmd = Command(sql, parameters);
        cmd.ExecuteNonQuery();
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];

    private static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());
        try
        {
            db.Open();
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private static long Version(SqliteConnection db) => Convert.ToInt64(Scalar(db, "PRAGMA user_version;"), CultureInfo.InvariantCulture);

    private static void MoveAside(string path)
    {
        try
        {
            File.Delete(path + "-wal");
            File.Delete(path + "-shm");
            File.Move(path, path + ".bad", overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static object? Scalar(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static void Exec(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
