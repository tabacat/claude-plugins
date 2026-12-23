using System.Text.Json.Nodes;
using Aiflow.Tools;
using Microsoft.Data.Sqlite;

namespace Aiflow.Service.Tests;

/// <summary><c>aiflow.db</c> of the service and the background compute of the session meter.</summary>
public sealed class SessionStoreTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("aiflow-store-").FullName;
    private readonly List<string> _log = [];

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private static MeterTotals Totals(long tokens) => new(
        new JsonObject { ["claude-sonnet-5-5"] = new JsonObject { ["input"] = tokens } }, "claude-sonnet-5-5", tokens, tokens);

    private SessionStore Open() => SessionStore.Open(_home, _log.Add) ?? throw new InvalidOperationException(string.Join("\n", _log));

    [Fact]
    public void Rows_survive_a_reopen_and_an_upsert_replaces_the_row()
    {
        using (var store = Open())
        {
            store.Save("s1", new MeterRow("k1", Totals(10)), TimeProvider.System);
            store.Save("s2", new MeterRow("k2", null), TimeProvider.System); // a session without usage
            store.Save("s1", new MeterRow("k1b", Totals(20)), TimeProvider.System);
        }

        using var again = Open();
        var rows = again.All().OrderBy(r => r.SessionId, StringComparer.Ordinal).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(("s1", "k1b", 20L, "claude-sonnet-5-5"), (rows[0].SessionId, rows[0].Key, rows[0].Totals!.Tokens, rows[0].Totals!.LastModel));
        Assert.Equal(20, (long)rows[0].Totals!.Models["claude-sonnet-5-5"]!["input"]!);
        Assert.Equal(("s2", "k2", (MeterTotals?)null), rows[1]);
        Assert.Empty(_log);
    }

    [Fact]
    public void A_command_reads_the_numbers_beside_the_service_and_never_creates_or_repairs_the_file()
    {
        var path = SessionStore.PathIn(_home);
        Assert.Equal(0, SessionStore.SeedFrom(_home));
        Assert.False(File.Exists(path));

        using (var service = Open())
        {
            service.Save("seed-from-1", new MeterRow("k1", Totals(10)), TimeProvider.System);
            Assert.Equal(1, SessionStore.SeedFrom(_home)); // the service holds the database open
            Assert.NotEqual(0, SessionMeter.Generation("seed-from-1"));
        }

        File.WriteAllText(path, "this is not a database, only text long enough to fill the header of one");
        Assert.Equal(0, SessionStore.SeedFrom(_home));
        Assert.False(File.Exists(path + ".bad"));
    }

    [Fact]
    public void Corrupt_file_is_moved_aside_and_created_again()
    {
        var path = SessionStore.PathIn(_home);
        File.WriteAllText(path, "this is not a database, only text long enough to fill the header of one");

        using var store = Open();

        Assert.Empty(store.All());
        Assert.True(File.Exists(path + ".bad"));
        Assert.Contains(_log, line => line.Contains("aiflow.db.bad", StringComparison.Ordinal));
        store.Save("s1", new MeterRow("k1", Totals(1)), TimeProvider.System);
        Assert.Single(store.All());
    }

    [Fact]
    public void Database_with_damaged_pages_is_moved_aside_too()
    {
        using (var store = Open())
        {
            for (var i = 0; i < 300; i++)
            {
                store.Save($"session-{i}", new MeterRow($"key-{i}", Totals(i + 1)), TimeProvider.System);
            }
        }

        // the header and the schema stay readable; a page of the table is overwritten
        var path = SessionStore.PathIn(_home);
        var bytes = File.ReadAllBytes(path);
        var pageSize = (bytes[16] << 8) | bytes[17];
        Assert.True(bytes.Length >= pageSize * 3);
        Array.Fill(bytes, (byte)0xFF, pageSize * 2, pageSize);
        File.WriteAllBytes(path, bytes);

        using var again = Open();

        Assert.True(File.Exists(path + ".bad"));
        Assert.Contains(_log, line => line.Contains("aiflow.db.bad", StringComparison.Ordinal));
        Assert.Empty(again.All()); // created again: the numbers are computed anew
    }

    [Fact]
    public void Newer_schema_is_left_alone()
    {
        using (var store = Open())
        {
            store.Save("s1", new MeterRow("k1", Totals(1)), TimeProvider.System);
        }

        using (var db = new SqliteConnection($"Data Source={SessionStore.PathIn(_home)};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA user_version=2;";
            cmd.ExecuteNonQuery();
        }

        Assert.Null(SessionStore.Open(_home, _log.Add));
        Assert.Single(_log, line => line.Contains("schema 2", StringComparison.Ordinal));
        Assert.False(File.Exists(SessionStore.PathIn(_home) + ".bad"));
    }

    [Fact]
    public void Warmer_computes_open_tasks_first_and_each_session_once()
    {
        var computed = new List<string>();
        var saved = new List<string>();
        var changed = 0;
        using var warmer = new MeterWarmer((sid, _) => saved.Add(sid), () => changed++, compute: sid =>
        {
            computed.Add(sid);
            return sid == "none" ? null : new MeterRow("k-" + sid, Totals(1));
        });

        warmer.Enqueue("final-1", active: false);
        warmer.Enqueue("open-1", active: true);
        warmer.Enqueue("final-2", active: false);
        warmer.Enqueue("open-1", active: true); // asked again before the compute: one compute
        warmer.Enqueue("final-2", active: true); // its task is open again: it moves forward
        warmer.Enqueue("none", active: false);
        Assert.Equal(["open-1", "final-2", "final-1", "none"], warmer.Pending());

        Assert.Equal(3, warmer.Drain());

        Assert.Equal(["open-1", "final-2", "final-1", "none"], computed);
        Assert.Equal(["open-1", "final-2", "final-1"], saved); // nothing parsed: nothing stored
        Assert.Equal(1, changed); // one wake of the panel after the batch
        Assert.Equal(0, warmer.Drain());
        Assert.Equal(1, changed);
    }

    [Fact]
    public void Warmer_survives_a_failing_compute_and_store()
    {
        var changed = 0;
        using var warmer = new MeterWarmer((_, _) => throw new SqliteException("disk full", 13), () => changed++,
            compute: sid => sid == "bad" ? throw new IOException("locked") : new MeterRow("k", null));
        warmer.Enqueue("bad", active: true);
        warmer.Enqueue("good", active: true);

        Assert.Equal(1, warmer.Drain());
        Assert.Equal(1, changed);
    }

    [Fact]
    public void Warmer_thread_computes_what_is_enqueued()
    {
        using var done = new ManualResetEventSlim();
        using var warmer = new MeterWarmer(null, done.Set, compute: _ => new MeterRow("k", null));
        warmer.Start();

        warmer.Enqueue("s1", active: true);

        Assert.True(done.Wait(TimeSpan.FromSeconds(10)));
    }
}
