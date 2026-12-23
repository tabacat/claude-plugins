using System.Text;
using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>The store, the file lock, the report of a role and the normalization of a task.</summary>
public sealed class StoreTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private readonly TempProject _p = new();

    public void Dispose() => _p.Dispose();

    [Fact]
    public void ConfigMergesDictionariesOneLevelAndMigrateAddsMissingKeys()
    {
        _p.Store.SetConfig("labels", new JsonObject { ["retry"] = "again" });
        var cfg = _p.Store.Config();
        Assert.Equal("again", (string)cfg["labels"]!["retry"]!);
        Assert.Equal("plan-approved", (string)cfg["labels"]!["approved"]!);
        Assert.Equal("off", (string)cfg["base_fix"]!);

        var added = _p.Store.MigrateConfig();
        Assert.Contains("concurrency", added);
        Assert.Contains("labels.approved", added);
        Assert.DoesNotContain("base_fix", added);
        Assert.Empty(_p.Store.MigrateConfig());
        var file = Assert.IsType<JsonObject>(AiflowJson.Read(Path.Combine(_p.Root, ".aiflow", "config.json")));
        Assert.Equal("off", (string)file["base_fix"]!);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../other")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("c:a")]
    [InlineData("a\nb")]
    [InlineData("a\0b")]
    public void ATaskIdThatIsNotOneNameHasNoTaskAndNoPath(string id)
    {
        // files that are not in a task folder
        AiflowJson.Write(Path.Combine(_p.Store.Runs, "task.json"), new JsonObject { ["id"] = "x" });
        AiflowJson.Write(Path.Combine(_p.Root, "task.json"), new JsonObject { ["id"] = "x" });
        AiflowJson.Write(Path.Combine(_p.Store.Runs, "a", "b", "report.json"), new JsonObject { ["id"] = "x" });

        Assert.Null(_p.Store.Task(id));
        Assert.Null(_p.Store.Report(id));
        Assert.Null(_p.Store.Review(id));
        Assert.Throws<AiflowError>(() => _p.Store.TaskPath(id));
        Assert.Throws<AiflowError>(() => _p.Store.NotesPath(id));
        Assert.Throws<AiflowError>(() => _p.Store.PlanReviewPath(id));
        Assert.Throws<AiflowError>(() => _p.Store.ApprovedPath(id));
        Assert.Throws<AiflowError>(() => _p.Store.SaveTask(new JsonObject { ["id"] = id }));
        Assert.Throws<AiflowError>(() => _p.Store.Log(id, []));
    }

    [Theory]
    [InlineData("add-a-theme")]
    [InlineData("Old_task.v2")]
    [InlineData("a..b")]
    [InlineData("задача 1")]
    [InlineData("a-task-with-a-name-that-is-longer-than-the-forty-eight-characters-of-today")]
    public void AnOlderTaskIdStaysReadable(string id)
    {
        _p.Store.SaveTask(new JsonObject { ["id"] = id, ["title"] = "t" });
        _p.Store.Log(id, new JsonObject { ["k"] = 1 });

        Assert.Equal("t", (string)_p.Store.Task(id)!["title"]!);
        Assert.Equal(id, (string)Assert.Single(_p.Store.Tasks())["id"]!);
        Assert.StartsWith(Path.Combine(_p.Store.Runs, id), _p.Store.NotesPath(id), StringComparison.Ordinal);
    }

    [Fact]
    public void SetConfigRefusesAMissingConfig()
    {
        File.Delete(Path.Combine(_p.Root, ".aiflow", "config.json"));
        Assert.False(_p.Store.Initialized);
        Assert.Throws<AiflowError>(() => _p.Store.SetConfig("concurrency", 3));
    }

    [Fact]
    public void QueueOfAnOldVersionIsConverted()
    {
        AiflowJson.Write(Path.Combine(_p.Store.Runs, "queue.json"), new JsonObject
        {
            ["paused"] = new JsonObject { ["reason"] = "rate_limit", ["at"] = "2026-12-13T10:00:00+00:00" },
            ["review_lock"] = "a",
        });
        var q = _p.Store.Queue();
        Assert.Equal("rate_limit", (string)q["paused"]!["reason"]!);
        Assert.Equal("[\"rate_limit\"]", AiflowJson.Line(q["paused"]!["reasons"]));
        Assert.Equal("[\"a\"]", AiflowJson.Line(q["review_locks"]));
        Assert.Equal("a", (string)q["review_lock"]!);
        Assert.Null(q["review_hold"]);
    }

    [Fact]
    public void SyncQueuePutsPausesWithoutAnEndFirstAndReviewPausesApart()
    {
        var q = new JsonObject
        {
            ["pauses"] = new JsonObject
            {
                ["rate_limit"] = new JsonObject { ["at"] = "2026-12-13T09:00:00+00:00", ["until"] = "2026-12-13T13:00:00+00:00" },
                ["manual"] = new JsonObject { ["at"] = "2026-12-13T11:00:00+00:00", ["until"] = null },
                ["integration_red"] = new JsonObject { ["at"] = "2026-12-13T08:00:00+00:00" },
            },
            ["review_locks"] = new JsonArray(),
        };
        Store.SyncQueue(q);
        Assert.Equal("manual", (string)q["paused"]!["reason"]!);
        Assert.Equal("[\"manual\", \"rate_limit\"]", AiflowJson.Line(q["paused"]!["reasons"]));
        Assert.Equal("[\"integration_red\"]", AiflowJson.Line(q["review_hold"]!["reasons"]));
        Assert.Null(q["review_lock"]);
    }

    [Fact]
    public void TasksAreSortedByCreationThenId()
    {
        var clock = new FixedClock(Noon);
        foreach (var (id, minutes) in new[] { ("b", 0), ("a", 0), ("c", -5) })
        {
            clock.Now = Noon.AddMinutes(minutes);
            _p.Store.SaveTask(TaskIntake.NormalizeTask(new JsonObject { ["id"] = id, ["text"] = "x" }, clock));
        }

        Directory.CreateDirectory(Path.Combine(_p.Store.Runs, "broken"));
        File.WriteAllText(Path.Combine(_p.Store.Runs, "broken", "task.json"), "{");
        Assert.Equal(new[] { "c", "a", "b" }, _p.Store.Tasks().Select(t => (string)t["id"]!));
        Assert.Null(_p.Store.Task("broken"));
    }

    [Fact]
    public void EventsSkipBrokenLinesAndKeepTheLast()
    {
        var store = new Store(_p.Root, new FixedClock(Noon));
        var ev = store.Event("merged", "a", "готово");
        Assert.Equal("{\"at\": \"2026-12-13T12:00:00+00:00\", \"kind\": \"merged\", \"task\": \"a\", \"text\": \"готово\"}",
            AiflowJson.Line(ev));
        File.AppendAllText(Path.Combine(store.Runs, "events.jsonl"), "not json\n");
        store.Event("done", null, "2");
        store.Event("done", null, "3");

        Assert.Equal(new[] { "готово", "2", "3" }, store.Events().Select(e => (string)e!["text"]!));
        Assert.Equal(new[] { "2", "3" }, store.Events(limit: 2).Select(e => (string)e!["text"]!));
        Assert.Null(store.Events()[1]!["task"]);
    }

    [Fact]
    public async Task FilesAreReadWhileAnotherHandleAppends()
    {
        var store = _p.Store;
        store.Event("start", null, "0");
        var path = Path.Combine(store.Runs, "events.jsonl");

        // The appender shares reading and writing, not deleting: it must not stop a read, and a read must not stop it.
        using (var appender = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            var writer = Task.Run(() =>
            {
                for (var i = 1; i <= 200; i++)
                {
                    appender.Write(AiflowJson.TextModeBytes(AiflowJson.Line(new JsonObject { ["kind"] = "n", ["text"] = $"{i}" }) + "\n"));
                    appender.Flush();
                }
            });
            while (!writer.IsCompleted)
            {
                Assert.NotEmpty(store.Events());
            }

            await writer;
        }

        var texts = store.Events(limit: 1000).Select(e => (string)e!["text"]!);
        Assert.Equal(Enumerable.Range(0, 201).Select(i => $"{i}"), texts);

        var json = Path.Combine(_p.Tmp, "held.json");
        File.WriteAllText(json, "{\"a\": 1}");
        using (new FileStream(json, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            Assert.Equal(1, (int)AiflowJson.Read(json)!["a"]!);
        }
    }

    [Fact]
    public void CommandsAreTakenOnceAndCanBeDroppedBefore()
    {
        var first = _p.Store.Command(new JsonObject { ["cmd"] = "pause" });
        var second = _p.Store.Command(new JsonObject { ["cmd"] = "resume", ["note"] = "я" });
        Assert.Equal(12, first.Length);
        Assert.Equal(2, _p.Store.PendingCommands().Count);

        var dropped = _p.Store.DropCommand(first);
        Assert.Equal("pause", (string)dropped!["cmd"]!);
        Assert.Null(_p.Store.DropCommand(first));
        Assert.Null(_p.Store.DropCommand(""));

        var taken = _p.Store.TakeCommands();
        Assert.Equal(second, (string)Assert.Single(taken)!["cid"]!);
        Assert.Empty(_p.Store.PendingCommands());
        Assert.Null(_p.Store.DropCommand(second)); // a pass has it: too late to take it back

        // a pass that stopped before it confirmed the command: the next one gets it again
        var again = Assert.IsType<JsonObject>(Assert.Single(_p.Store.TakeCommands()));
        Assert.Equal(second, (string)again["cid"]!);
        Assert.True(_p.Store.ConfirmCommand(again));
        Assert.Empty(_p.Store.TakeCommands());
        Assert.False(File.Exists(Path.Combine(_p.Store.Runs, "commands.taken.jsonl")));
        Assert.False(File.Exists(Path.Combine(_p.Store.Runs, "commands.lock")));
    }

    [Fact]
    public void LeftCommandsOfAStoppedPassComeBeforeTheNewOnes()
    {
        string Kinds() => string.Join(' ', _p.Store.TakeCommands().Select(c => (string)c!["cmd"]!));
        _p.Store.Command(new JsonObject { ["cmd"] = "pause" });
        _p.Store.Command(new JsonObject { ["cmd"] = "hold" });
        var taken = _p.Store.TakeCommands();
        _p.Store.Command(new JsonObject { ["cmd"] = "resume" });

        Assert.Equal("pause hold", Kinds());
        Assert.True(_p.Store.ConfirmCommand((JsonObject)taken[0]!));
        Assert.Equal("hold", Kinds());
        Assert.True(_p.Store.ConfirmCommand((JsonObject)taken[1]!));
        Assert.Equal("resume", Kinds());
    }

    [Fact]
    public void ACommandThatCannotBeConfirmedStays()
    {
        _p.Store.Command(new JsonObject { ["cmd"] = "pause" });
        _p.Store.Command(new JsonObject { ["cmd"] = "hold" });
        var taken = _p.Store.TakeCommands();
        var blocked = Path.Combine(_p.Store.Runs, $".commands.taken.{Environment.ProcessId}.tmp");
        Directory.CreateDirectory(blocked); // the rest of the commands cannot be written

        Assert.False(_p.Store.ConfirmCommand((JsonObject)taken[0]!));
        Assert.Equal(2, _p.Store.TakeCommands().Count);

        Directory.Delete(blocked);
        Assert.True(_p.Store.ConfirmCommand((JsonObject)taken[0]!));
        Assert.Single(_p.Store.TakeCommands());
    }

    [Fact]
    public void BusyCommandsFileKeepsItsCommandsForTheNextPass()
    {
        // the panel drops a command while a pass takes them: the pass does not fail and takes no command twice
        _p.Store.Command(new JsonObject { ["cmd"] = "pause", ["reason"] = "x" });
        var busy = new FileLock(Path.Combine(_p.Store.Runs, "commands.lock"), staleMinutes: 1);
        Assert.True(busy.Acquire());
        try
        {
            Assert.Empty(_p.Store.TakeCommands());
        }
        finally
        {
            busy.Release();
        }

        Assert.Equal("pause", (string)Assert.Single(_p.Store.TakeCommands())!["cmd"]!);
    }

    [Fact]
    public void CommandsFileThatIsBusyForAMomentIsTakenAfterARetry()
    {
        _p.Store.Command(new JsonObject { ["cmd"] = "pause", ["reason"] = "x" });
        var file = Path.Combine(_p.Store.Runs, "commands.jsonl");

        // another process holds the file for about 200 ms (a virus scanner, an indexer): the pass waits and reads it
        using var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        // a thread of its own, already running: a task of the pool can start after the retries are over
        using var running = new ManualResetEventSlim();
        var release = new Thread(() =>
        {
            running.Set();
            Thread.Sleep(200);
            held.Dispose();
        });
        release.Start();
        running.Wait();

        var taken = _p.Store.TakeCommands();
        release.Join();

        Assert.Equal("pause", (string)Assert.Single(taken)!["cmd"]!);
        Assert.Empty(_p.Store.PendingCommands());
    }

    [Fact]
    public void LogAndReportHaveTheirKeysInOrder()
    {
        var clock = new FixedClock(Noon);
        _p.Store.SaveTask(TaskIntake.NormalizeTask(new JsonObject { ["id"] = "a", ["text"] = "x" }, clock));
        var rep = Reports.WriteReport(_p.Root, "a", "worker", "done", pr: 7, summary: " ok ", model: "Default",
            effort: "HIGH", clock: clock);
        Assert.Equal(new[] { "rid", "at", "role", "status", "pr", "summary", "details", "effort" }, rep.Select(p => p.Key));
        Assert.Equal("ok", (string)rep["summary"]!);
        Assert.Equal(32, ((string)rep["rid"]!).Length);
        Assert.Equal(AiflowJson.Text(rep), AiflowJson.Text(_p.Store.Report("a")));

        var log = File.ReadAllText(Path.Combine(_p.Store.Runs, "a", "log.jsonl"), Encoding.UTF8);
        Assert.StartsWith("{\"at\": \"", log, StringComparison.Ordinal);
        Assert.Contains("\"report\": {\"rid\": ", log, StringComparison.Ordinal);
        Assert.EndsWith(OperatingSystem.IsWindows() ? "}\r\n" : "}\n", log, StringComparison.Ordinal);

        Assert.Throws<AiflowError>(() => Reports.WriteReport(_p.Root, "missing", "worker", "done"));
    }

    [Fact]
    public void NormalizeTaskCleansTheValuesAndFillsTheDefaults()
    {
        var t = TaskIntake.NormalizeTask(new JsonObject
        {
            ["id"] = " Fix-1 ",
            ["text"] = " do it ",
            ["kind"] = "session",
            ["depends_on"] = "ab",
            ["worker_effort"] = "High",
            ["items"] = "3",
        }, new FixedClock(Noon));

        Assert.Equal(
            "{\"id\": \"fix-1\", \"title\": \"fix-1\", \"text\": \"do it\", \"complexity\": null, \"kind\": \"session\", "
            + "\"items\": 3, \"direct\": true, \"interactive\": true, \"depends_on\": [\"a\", \"b\"], \"ui\": null, "
            + "\"planner_model\": null, \"planner_effort\": null, \"planner_context\": null, "
            + "\"designer_model\": null, \"designer_effort\": null, \"designer_context\": null, "
            + "\"worker_model\": null, \"worker_effort\": \"high\", \"worker_context\": null, "
            + "\"allowed_protected_paths\": [], \"state\": \"new\", \"pr\": null, "
            + "\"sessions\": {\"planner\": [], \"worker\": []}, \"usage\": {}, "
            + "\"created_at\": \"2026-12-13T12:00:00+00:00\", \"state_at\": \"2026-12-13T12:00:00+00:00\", "
            + "\"history\": [{\"at\": \"2026-12-13T12:00:00+00:00\", \"event\": \"created\", \"by\": \"intake\"}]}",
            AiflowJson.Line(t));

        var goal = TaskIntake.NormalizeTask(new JsonObject
        {
            ["id"] = "g",
            ["text"] = "x",
            ["kind"] = "goal",
            ["goal_rounds"] = 0,
            ["base_fix"] = true,
        });
        Assert.Equal(1, (long)goal["goal_max_rounds"]!);
        Assert.False(goal.ContainsKey("base_fix"));
    }

    [Theory]
    [InlineData("{\"id\": \"-x\", \"text\": \"x\"}")]
    [InlineData("{\"id\": \"a\", \"text\": \"  \"}")]
    [InlineData("{\"id\": \"a\", \"text\": \"x\", \"kind\": \"chore\"}")]
    [InlineData("{\"id\": \"a\", \"text\": \"x\", \"complexity\": \"huge\"}")]
    [InlineData("{\"id\": \"a\", \"text\": \"x\", \"worker_effort\": \"huge\"}")]
    [InlineData("{\"id\": \"a\", \"text\": \"x\", \"items\": \"many\"}")]
    [InlineData("{\"id\": \"a\", \"text\": \"x\", \"kind\": \"goal\", \"goal_rounds\": \"many\"}")]
    public void NormalizeTaskRefusesBadInput(string raw) =>
        Assert.Throws<AiflowError>(() => TaskIntake.NormalizeTask((JsonObject)AiflowJson.Parse(raw)!));

    [Fact]
    public void FileLockIsTakenOnceAndTakenOverFromADeadOwner()
    {
        var path = Path.Combine(_p.Tmp, "locks", "x.lock");
        var first = new FileLock(path);
        Assert.True(first.Acquire(extra: new JsonObject { ["role"] = "tick" }));
        Assert.Equal(Environment.ProcessId, first.Owner());
        Assert.Equal("tick", (string)first.Data()!["role"]!);
        Assert.StartsWith("{\"pid\": " + Environment.ProcessId + ", \"at\": \"", File.ReadAllText(path), StringComparison.Ordinal);

        var second = new FileLock(path);
        Assert.False(second.Acquire());
        Assert.False(second.Held);
        second.Release(); // not held: the file stays
        Assert.True(File.Exists(path));

        first.Release();
        Assert.False(File.Exists(path));
        Assert.Equal(0, first.Owner());
        Assert.Null(first.Data());

        File.WriteAllText(path, "{\"pid\": 0, \"at\": \"2026-12-13T12:00:00+00:00\"}");
        Assert.True(second.Acquire());
        second.Release();
    }

    [Fact]
    public async Task ALockFileThatIsOpenForAMomentIsStillReleased()
    {
        var path = Path.Combine(_p.Tmp, "open.lock");
        var fileLock = new FileLock(path);
        Assert.True(fileLock.Acquire());
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); // no delete on Windows
        var closing = Task.Run(async () =>
        {
            await Task.Delay(300);
            await reader.DisposeAsync();
        });

        fileLock.Release();

        Assert.False(fileLock.Held);
        Assert.False(File.Exists(path));
        await closing;
    }

    [Fact]
    public void AnOldEmptyLockFileIsStale()
    {
        var path = Path.Combine(_p.Tmp, "empty.lock");
        File.WriteAllBytes(path, []);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
        var fileLock = new FileLock(path);
        Assert.True(fileLock.Acquire());
        fileLock.Release();
    }

    [Fact]
    public void AnAbandonedLockIsTakenOverByOneOfManyAtATime()
    {
        const int takers = 8;
        var path = Path.Combine(_p.Tmp, "many.lock");
        for (var round = 0; round < 20; round++)
        {
            File.WriteAllText(path, Abandoned);
            var locks = Enumerable.Range(0, takers).Select(_ => new FileLock(path)).ToList();
            using var start = new Barrier(takers);
            var threads = locks.Select(l => new Thread(() =>
            {
                start.SignalAndWait();
                l.Acquire(); // the winner keeps it until every other one has tried
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());

            var owner = Assert.Single(locks, l => l.Held);
            Assert.True(File.Exists(path));
            owner.Release();
            Assert.False(File.Exists(path));
        }
    }

    [Fact]
    public void AnAbandonedLockIsLeftToTheOneThatTakesItOverNow()
    {
        var path = Path.Combine(_p.Tmp, "guarded.lock");
        File.WriteAllText(path, Abandoned);
        var fileLock = new FileLock(path);
        using (new FileStream(path + ".takeover", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(fileLock.Acquire());
            Assert.Equal(Abandoned, File.ReadAllText(path));
        }

        Assert.True(fileLock.Acquire());
        fileLock.Release();
    }

    [Fact]
    public void ReleaseKeepsTheLockOfAnotherOwner()
    {
        var path = Path.Combine(_p.Tmp, "foreign.lock");
        var fileLock = new FileLock(path);
        Assert.True(fileLock.Acquire());
        var foreign = $"{{\"pid\": {Environment.ProcessId}, \"at\": \"{Time.Iso()}\", \"key\": \"other\"}}";
        File.WriteAllText(path, foreign);

        fileLock.Release();

        Assert.False(fileLock.Held);
        Assert.Equal(foreign, File.ReadAllText(path));
    }

    [Fact]
    public void ALockFileThatCannotBeReadIsHeld()
    {
        var path = Path.Combine(_p.Tmp, "unreadable.lock");
        File.WriteAllText(path, Abandoned);
        var fileLock = new FileLock(path);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(fileLock.Acquire()); // the owner is not known: it may be alive
        }

        Assert.Equal(Abandoned, File.ReadAllText(path));
        Assert.True(fileLock.Acquire());
        fileLock.Release();
    }

    /// <summary>The lock file of a process that is gone.</summary>
    private const string Abandoned = "{\"pid\": 0, \"at\": \"2026-12-13T12:00:00+00:00\"}";
}
