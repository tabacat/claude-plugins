using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using Microsoft.Data.Sqlite;

namespace Aiflow.Service;

/// <summary>
/// The computed numbers of the Claude sessions in <c>&lt;home&gt;/aiflow.db</c> (SQLite, WAL), table
/// <c>session_meter</c>: a restarted service shows the context, cost and tokens at once instead of parsing every
/// transcript again. Cost and context share are not stored: they are derived from the usage per model at read time.
/// Only the service writes the database; <c>aiflow status</c> reads it (<see cref="SeedFrom"/>). A corrupt file is moved aside (<c>aiflow.db.bad</c>) and created again; a
/// database of a newer schema is left alone and the store is not used.
/// </summary>
public sealed class SessionStore : IDisposable
{
    /// <summary>The schema version in <c>PRAGMA user_version</c>.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The file name in the aiflow home.</summary>
    public const string FileName = "aiflow.db";

    private readonly SqliteConnection _db;
    private readonly object _gate = new();

    private SessionStore(SqliteConnection db) => _db = db;

    /// <summary>The path of the database in <paramref name="home"/>.</summary>
    public static string PathIn(string home) => Path.Combine(home, FileName);

    /// <summary>
    /// Opens or creates the database of <paramref name="home"/>. Null: the store is not used (a newer schema, or the file
    /// cannot be opened even after it was moved aside); <paramref name="log"/> gets one line about it.
    /// </summary>
    public static SessionStore? Open(string home, Action<string> log)
    {
        var path = PathIn(home);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            SqliteConnection? db = null;
            try
            {
                Directory.CreateDirectory(home);
                db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
                db.Open();
                var version = Convert.ToInt64(Scalar(db, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
                if (version > SchemaVersion)
                {
                    log($"{FileName}: schema {version} is newer than {SchemaVersion}, the session numbers are not stored");
                    db.Dispose();
                    return null;
                }

                Exec(db, "PRAGMA journal_mode=WAL;");
                Exec(db, """
                    CREATE TABLE IF NOT EXISTS session_meter (
                        session_id TEXT PRIMARY KEY,
                        file_key TEXT NOT NULL,
                        models TEXT NOT NULL,
                        last_model TEXT NULL,
                        last_input INTEGER NOT NULL,
                        tokens INTEGER NOT NULL,
                        measured_at TEXT NOT NULL
                    );
                    """);
                Exec(db, $"PRAGMA user_version={SchemaVersion};");
                // most damage of the pages comes back as rows of the check, not as an error
                if (Scalar(db, "PRAGMA quick_check;") is not "ok" and var check)
                {
                    throw new SqliteException($"quick_check: {check}", 11); // SQLITE_CORRUPT
                }

                return new SessionStore(db);
            }
            catch (SqliteException e)
            {
                db?.Dispose();
                if (attempt > 0)
                {
                    log($"{FileName}: cannot be opened ({e.Message}), the session numbers are not stored");
                    return null;
                }

                log($"{FileName}: unreadable ({e.Message}), moved to {FileName}.bad and created again");
                MoveAside(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                db?.Dispose();
                log($"{FileName}: cannot be opened ({e.Message}), the session numbers are not stored");
                return null;
            }
        }

        return null;
    }

    /// <summary>Every stored session: its file key and totals (null totals: the session had no usage).</summary>
    public List<(string SessionId, string Key, MeterTotals? Totals)> All()
    {
        var rows = new List<(string, string, MeterTotals?)>();
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT session_id, file_key, models, last_model, last_input, tokens FROM session_meter;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var models = AiflowJson.TryParse(reader.GetString(2), out var node) ? node as JsonObject : null;
                MeterTotals? totals = models is { Count: > 0 }
                    ? new MeterTotals(models, reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt64(4), reader.GetInt64(5))
                    : null;
                rows.Add((reader.GetString(0), reader.GetString(1), totals));
            }
        }

        return rows;
    }

    /// <summary>Stores one computed session (an upsert).</summary>
    public void Save(string sessionId, MeterRow row, TimeProvider clock)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO session_meter (session_id, file_key, models, last_model, last_input, tokens, measured_at)
                VALUES ($id, $key, $models, $model, $input, $tokens, $at)
                ON CONFLICT(session_id) DO UPDATE SET file_key = excluded.file_key, models = excluded.models,
                    last_model = excluded.last_model, last_input = excluded.last_input, tokens = excluded.tokens,
                    measured_at = excluded.measured_at;
                """;
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.Parameters.AddWithValue("$key", row.Key);
            cmd.Parameters.AddWithValue("$models", row.Totals?.Models.ToJsonString() ?? "{}");
            cmd.Parameters.AddWithValue("$model", (object?)row.Totals?.LastModel ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$input", row.Totals?.LastInput ?? 0);
            cmd.Parameters.AddWithValue("$tokens", row.Totals?.Tokens ?? 0);
            cmd.Parameters.AddWithValue("$at", Time.Iso(clock));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// <see cref="SeedMeter"/> for a command beside the running service: the database of <paramref name="home"/> is opened
    /// read only and never created or repaired. Without it (no file, a newer schema, an error) nothing is seeded, and the
    /// command parses the transcripts itself.
    /// </summary>
    public static int SeedFrom(string home)
    {
        var path = PathIn(home);
        if (!File.Exists(path))
        {
            return 0;
        }

        try
        {
            var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            using var store = new SessionStore(db);
            db.Open();
            return Convert.ToInt64(Scalar(db, "PRAGMA user_version;"), CultureInfo.InvariantCulture) == SchemaVersion ? store.SeedMeter() : 0;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Puts every stored session into the meter cache: a row stands until its transcript files change.</summary>
    public int SeedMeter()
    {
        var rows = All();
        foreach (var (sid, key, totals) in rows)
        {
            SessionMeter.Seed(sid, key, totals);
        }

        return rows.Count;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _db.Dispose();
        }
    }

    private static void MoveAside(string path)
    {
        try
        {
            foreach (var suffix in (string[])["-wal", "-shm"])
            {
                if (File.Exists(path + suffix))
                {
                    File.Delete(path + suffix);
                }
            }

            if (File.Exists(path))
            {
                File.Move(path, path + ".bad", overwrite: true);
            }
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
