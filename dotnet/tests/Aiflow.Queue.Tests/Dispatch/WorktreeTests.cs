using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// A new worktree of a task is prepared with the <c>worktree_setup</c> commands, once, in the background.
/// </summary>
public sealed class WorktreeSetupTests : ProjectCase
{
    public WorktreeSetupTests() => SetConfig(new JsonObject { ["worktree_setup"] = new JsonArray("restore", "install") });

    private string Worktree(string tid)
    {
        var wt = Path.Combine(Project.Root, ".claude", "worktrees", tid);
        Directory.CreateDirectory(wt);
        return wt;
    }

    private void WriteSetup(string tid, JsonObject result) =>
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", tid, "setup.json"), result);

    [Fact]
    public void SetupStartsOnceWhenTheWorktreeAppears()
    {
        Add("a");
        Tick(); // the session is started, the worktree folder is not there yet
        Assert.Empty(Setups);
        var wt = Worktree("a");
        Tick();
        Assert.Equal([("a", wt)], Setups);
        Tick();
        Assert.Single(Setups);
        Assert.Equal(wt, JsonRead.Str(Task("a")["setup"]!["dir"]));
    }

    [Fact]
    public void SetupStartsWithTheSessionIfTheWorktreeIsThere()
    {
        Worktree("a");
        Add("a");
        Tick();
        Assert.Single(Setups);
    }

    [Fact]
    public void ResultIsReadAndAFailureIsToldOnce()
    {
        Worktree("a");
        Add("a");
        Tick();
        WriteSetup("a", new JsonObject { ["status"] = "failed", ["at"] = Time.Iso(), ["command"] = "install", ["code"] = 1 });
        var events = Tick();
        Assert.Equal("failed", JsonRead.Str(Task("a")["setup"]!["status"]));
        var text = string.Join(" ", Texts(events, "error"));
        Assert.Contains("«install» (код 1)", text, StringComparison.Ordinal);
        Assert.Contains("Задача идёт дальше", text, StringComparison.Ordinal);
        Assert.Equal("planning", State("a")); // a failed setup does not stop the task
        Assert.DoesNotContain("error", Kinds(Tick()));
        Assert.Single(Setups);
    }

    [Fact]
    public void DoneIsRecorded()
    {
        Worktree("a");
        Add("a");
        Tick();
        WriteSetup("a", new JsonObject { ["status"] = "done", ["at"] = Time.Iso() });
        Tick();
        Assert.Equal("done", JsonRead.Str(Task("a")["setup"]!["status"]));
    }

    [Fact]
    public void TaskThatAlreadyRunsIsLeftAlone()
    {
        // the task started before the setting was on: its worker may be building the project in the worktree right now
        ToReady("a", 5);
        Worktree("a");
        Claude.Sessions[WorkerSid("a")]["state"] = "working";
        Tick();
        Tick();
        Assert.Empty(Setups);
        Assert.False(Task("a").ContainsKey("setup"));
    }

    [Fact]
    public void NoCommandsNoSetup()
    {
        Config(new JsonObject { ["plan_check"] = "off" });
        Worktree("a");
        Add("a");
        Tick();
        Assert.Empty(Setups);
        Assert.False(Task("a").ContainsKey("setup"));
    }

    [Fact]
    public void SetupThatDidNotStartIsToldAndNotRepeated()
    {
        Worktree("a");
        SpawnPid = null;
        Add("a");
        var events = Tick();
        Assert.Equal("failed", JsonRead.Str(Task("a")["setup"]!["status"]));
        Assert.Equal(["a: подготовка рабочей копии не запустилась"], Texts(events, "error"));
        Tick();
        Assert.Single(Setups);
    }
}

/// <summary>When the queue removes the worktree of a finished task (<c>.claude/worktrees/&lt;id&gt;</c>).</summary>
public sealed class WorktreeDropTests : ProjectCase
{
    private string Finished(string tid = "a", string state = "merged", double minutesAgo = 90, JsonObject? more = null)
    {
        var fields = new JsonObject { ["state"] = state, ["state_at"] = Ago(minutesAgo), ["pr"] = 1 };
        foreach (var (key, value) in more ?? [])
        {
            fields[key] = value?.DeepClone();
        }

        Add(tid, fields);
        var wt = Path.Combine(Project.Root, ".claude", "worktrees", tid);
        Directory.CreateDirectory(wt);
        return wt;
    }

    private void WriteResult(string tid, JsonObject result) =>
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", tid, "worktree.json"), result);

    private static JsonObject Sessions(string role, string sid) => new()
    {
        [role] = new JsonArray(new JsonObject { ["id"] = sid, ["name"] = $"{role}: a", ["started_at"] = Ago(200) }),
    };

    [Fact]
    public void WorktreeOfAFinishedTaskIsRemovedAfterThePause()
    {
        var wt = Finished(minutesAgo: 30);
        Tick();
        Assert.Empty(Drops); // the hour after the end has not passed: the worktree may be looked at
        Patch("a", new JsonObject { ["state_at"] = Ago(61) });
        Tick();
        Assert.Equal([("a", wt)], Drops);
        Assert.True(Task("a").ContainsKey("worktree_drop"));
        WriteResult("a", new JsonObject { ["status"] = "done", ["at"] = Time.Iso(), ["freed"] = 10 });
        Tick();
        var t = Task("a");
        Assert.True(t.ContainsKey("worktree_dropped"));
        Assert.False(t.ContainsKey("worktree_drop"));
        Tick();
        Assert.Single(Drops); // not started a second time
    }

    [Fact]
    public void RestoredWorktreeIsKeptForThePauseAgainAndThenRemoved()
    {
        var wt = Finished(state: "cancelled", minutesAgo: 500, more: new JsonObject { ["cleaned"] = true });
        Directory.Delete(wt);
        Tick();
        Assert.True(Task("a").ContainsKey("worktree_dropped"));

        Directory.CreateDirectory(wt); // a message in the chat of the task brought it back
        Tick();
        Assert.False(Task("a").ContainsKey("worktree_dropped"));
        Assert.Empty(Drops); // the end of the task is long ago, the return is not

        Patch("a", new JsonObject { ["worktree_back"] = Ago(61) });
        Tick();
        Assert.Equal([("a", wt)], Drops);
        WriteResult("a", new JsonObject { ["status"] = "done", ["at"] = Time.Iso() });
        Directory.Delete(wt);
        Tick();
        Assert.True(Task("a").ContainsKey("worktree_dropped"));
        Assert.False(Task("a").ContainsKey("worktree_back"));
    }

    [Fact]
    public void KeptWorktreeStaysKept()
    {
        Finished(more: new JsonObject { ["worktree_dropped"] = "kept" });
        Tick();
        Assert.Equal("kept", JsonRead.Str(Task("a")["worktree_dropped"]));
        Assert.Empty(Drops);
    }

    [Fact]
    public void CancelledAndDoneTasksAndOldCleanedOnesAreIncluded()
    {
        // a cancelled task is marked cleaned at once, and its worktree stayed for ever
        Finished("a", state: "cancelled", more: new JsonObject { ["cleaned"] = true });
        Tick();
        Assert.Equal(["a"], Drops.Select(d => d.Task));
        WriteResult("a", new JsonObject { ["status"] = "done", ["at"] = Time.Iso() });
        Finished("b", state: "done", more: new JsonObject { ["cleaned"] = true });
        Tick();
        Tick();
        Assert.Equal(["a", "b"], Drops.Select(d => d.Task));
    }

    [Fact]
    public void OneRemovalAtATime()
    {
        foreach (var tid in new[] { "a", "b", "c" })
        {
            Finished(tid);
        }

        Tick();
        Tick();
        Assert.Single(Drops);
        WriteResult(Drops[0].Task, new JsonObject { ["status"] = "done", ["at"] = Time.Iso() });
        Tick(); // the result of the first one is taken: the next one starts in the same pass, not in the next one
        Assert.Equal(2, Drops.Count);
    }

    [Fact]
    public void WorkingSessionOrRunningReviewHoldsTheWorktree()
    {
        Finished(more: new JsonObject { ["sessions"] = Sessions("worker", WorkerSid("a")) });
        Claude.Sessions[WorkerSid("a")] = new JsonObject { ["id"] = WorkerSid("a"), ["state"] = "working", ["name"] = "worker: a" };
        Tick();
        Assert.Empty(Drops);
        Claude.Sessions[WorkerSid("a")]["state"] = "done";
        var phase = Path.Combine(Project.Root, ".aiflow", "a", "phase.json");
        AiflowJson.Write(phase, new JsonObject { ["phase"] = "merge", ["pid"] = Environment.ProcessId, ["at"] = Time.Iso() });
        Tick();
        Assert.Empty(Drops); // aiflow review still writes its result from this worktree
        File.Delete(phase);
        Tick();
        Assert.Single(Drops);
    }

    [Fact]
    public void IdleLiveSessionsInTheWorktreeAreStoppedBeforeRemoval()
    {
        // The planner of a merged task was idle, but its process lived with its folder in the worktree, and so did a
        // fork of its conversation: the removal failed with "file in use" three times
        var wt = Finished(more: new JsonObject { ["sessions"] = Sessions("planner", FakeClaude.Sid(7)) });
        Claude.Sessions[FakeClaude.Sid(7)] = new JsonObject { ["id"] = FakeClaude.Sid(7), ["state"] = "done", ["pid"] = 101, ["cwd"] = Project.Root };
        Claude.Sessions["fork"] = new JsonObject { ["id"] = "fork", ["state"] = "done", ["pid"] = 102, ["cwd"] = wt };
        Claude.Sessions["other"] = new JsonObject { ["id"] = "other", ["state"] = "done", ["pid"] = 103, ["cwd"] = Project.Root };
        Claude.Sessions["gone"] = new JsonObject { ["id"] = "gone", ["state"] = "stopped", ["cwd"] = wt };
        Tick();
        Assert.Equal([FakeClaude.Sid(7), "fork"], Claude.Stopped.Order(StringComparer.Ordinal)); // another session in the root stays
        Assert.Empty(Drops); // the processes are still exiting: the removal goes in the next pass
        Tick();
        Assert.Equal([("a", wt)], Drops);
    }

    [Fact]
    public void AnOpenQuestionHoldsTheWorktreeUntilTheAnswer()
    {
        var sid = FakeClaude.Sid(7);
        Finished(more: new JsonObject { ["sessions"] = Sessions("planner", sid) });
        Claude.Sessions[sid] = new JsonObject
        {
            ["id"] = sid,
            ["state"] = "blocked",
            ["waitingFor"] = "Синий или зелёный?",
            ["pid"] = 101,
            ["cwd"] = Project.Root,
        };
        Tick();
        Assert.Empty(Claude.Stopped);
        Assert.Empty(Drops);
        Claude.Sessions[sid]["state"] = "done";
        Claude.Sessions[sid].Remove("waitingFor");
        Tick();
        Tick();
        Assert.Equal([sid], Claude.Stopped);
        Assert.Single(Drops);
    }

    [Fact]
    public void WorkingForkInTheWorktreeHoldsIt()
    {
        var wt = Finished();
        Claude.Sessions["fork"] = new JsonObject
        {
            ["id"] = "fork",
            ["state"] = "working",
            ["pid"] = 102,
            ["cwd"] = Path.Combine(wt, "src"),
        };
        Tick();
        Assert.Empty(Drops); // a human works in the fork
        Assert.Empty(Claude.Stopped);
        Claude.Sessions["fork"]["state"] = "done";
        Tick();
        Assert.Equal(["fork"], Claude.Stopped);
    }

    [Fact]
    public void TaskWithoutAWorktreeIsMarkedAndLeft()
    {
        Add("a", new JsonObject { ["state"] = "merged", ["state_at"] = Ago(500), ["pr"] = 1 });
        Tick();
        Assert.True(Task("a").ContainsKey("worktree_dropped"));
        Assert.Empty(Drops);
    }

    [Fact]
    public void SettingKeepsTheWorktreeOrRemovesItAtOnce()
    {
        Finished(minutesAgo: 1);
        SetConfig(new JsonObject { ["worktree_keep_hours"] = -1 });
        Tick();
        Assert.Empty(Drops);
        SetConfig(new JsonObject { ["worktree_keep_hours"] = 0 });
        Tick();
        Assert.Single(Drops);
    }

    [Fact]
    public void FailedRemovalIsRetriedLaterAndThenLeftWithANote()
    {
        Finished();
        Tick();
        List<JsonObject> events = [];
        for (var n = 0; n < Dispatcher.DropTries; n++)
        {
            WriteResult("a", new JsonObject
            {
                ["status"] = "failed",
                ["at"] = Time.Iso(),
                ["error"] = "The process cannot access the file",
            });
            events = Tick();
            if (n + 1 < Dispatcher.DropTries)
            {
                var job = (JsonObject)Task("a")["worktree_drop"]!;
                Assert.Equal(n + 1, JsonRead.Int(job["tries"]));
                Assert.False(job.ContainsKey("at"));
                Tick();
                Assert.Equal(n + 1, Drops.Count); // the next try is half an hour later, not at once
                var later = (JsonObject)job.DeepClone();
                later["next_at"] = Ago(1);
                Patch("a", new JsonObject { ["worktree_drop"] = later });
                Tick();
                Assert.Equal(n + 2, Drops.Count);
            }
        }

        Assert.Equal("kept", JsonRead.Str(Task("a")["worktree_dropped"]));
        var text = string.Join(" ", events.Select(e => JsonRead.Str(e["text"])));
        Assert.Contains("удалить не удалось", text, StringComparison.Ordinal);
        Assert.Contains("git worktree remove --force .claude/worktrees/a", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NewRemovalForgetsTheOldResultAndARetryKeepsIt()
    {
        Finished();
        var result = Path.Combine(Project.Root, ".aiflow", "a", "worktree.json");
        WriteResult("a", new JsonObject { ["status"] = "failed", ["started"] = true, ["at"] = Ago(500) });
        Tick();
        Assert.Single(Drops);
        Assert.False(File.Exists(result)); // the task was back at work since: its worktree is looked at anew
        WriteResult("a", new JsonObject { ["status"] = "failed", ["started"] = true, ["at"] = Time.Iso() });
        Tick();
        var later = (JsonObject)Task("a")["worktree_drop"]!.DeepClone();
        later["next_at"] = Ago(1);
        Patch("a", new JsonObject { ["worktree_drop"] = later });
        Tick();
        Assert.Equal(2, Drops.Count);
        Assert.True(File.Exists(result));
    }

    [Fact]
    public void RemovalThatDidNotStartCountsAsAFailedTry()
    {
        Finished();
        SpawnPid = null;
        Tick();
        var job = (JsonObject)Task("a")["worktree_drop"]!;
        Assert.Equal(1, JsonRead.Int(job["tries"]));
        Assert.Equal("процесс удаления не запустился", JsonRead.Str(job["error"]));
        Assert.True(Time.After(JsonRead.AsString(job["next_at"]), Time.Iso()));
    }
}
