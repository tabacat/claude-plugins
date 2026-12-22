using System.Text.Json.Nodes;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// <c>AfterMerge</c> of <c>test_dispatcher.py</c>: the <c>after_merge</c> commands run after the merge of a task, in
/// the background, one task at a time in the project.
/// </summary>
public sealed class AfterMergeTests : ProjectCase
{
    public AfterMergeTests() => SetConfig(new JsonObject { ["after_merge"] = new JsonArray("deploy") });

    private void Merge(string tid, int pr)
    {
        ToReady(tid, pr, files: [$"{tid}.py"]);
        Tick();
        Gh.Prs[pr]["state"] = "MERGED";
        Tick();
        Assert.Equal("merged", State(tid));
    }

    private void WriteResult(string tid, JsonObject result) =>
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", tid, "after_merge.json"), result);

    private JsonObject Am(string tid) => (JsonObject)Task(tid)["after_merge"]!;

    [Fact]
    public void MergeCreatesWaitingScriptRows()
    {
        Merge("a", 1);
        var row = (JsonObject)Assert.Single((JsonArray)Am("a")["scripts"]!)!;
        Assert.Equal("deploy", JsonRead.Str(row["cmd"]));
        Assert.Equal("wait", JsonRead.Str(row["status"]));
        foreach (var key in new[] { "code", "at", "started" })
        {
            Assert.True(row.ContainsKey(key), key);
            Assert.Null(row[key]);
        }
    }

    [Fact]
    public void RunsOnceAfterTheMerge()
    {
        Merge("a", 1);
        Tick();
        Tick();
        Assert.Equal(["a"], AfterMerges);
    }

    [Fact]
    public void OneTaskAtATime()
    {
        Merge("a", 1);
        Merge("b", 2);
        Tick();
        Assert.Equal(["a"], AfterMerges);
        WriteResult("a", new JsonObject { ["status"] = "done", ["at"] = Time.Iso() });
        Tick();
        Tick();
        Assert.Equal(["a", "b"], AfterMerges);
        Assert.Equal("done", JsonRead.Str(Am("a")["status"]));
    }

    [Fact]
    public void FailureIsToldOnce()
    {
        Merge("a", 1);
        Tick(); // the start
        WriteResult("a", new JsonObject
        {
            ["status"] = "failed",
            ["at"] = Time.Iso(),
            ["command"] = "deploy",
            ["code"] = 2,
            ["scripts"] = new JsonArray(new JsonObject { ["cmd"] = "deploy", ["status"] = "fail", ["code"] = 2, ["at"] = Time.Iso() }),
        });
        var failed = Texts(Tick(), "after_merge_failed");
        Assert.Equal(
            ["a: команда после мержа «deploy» не удалась (код 2); вывод — .aiflow/a/after_merge/0.log, кнопка «Вывод» в панели"],
            failed);
        Assert.DoesNotContain("after_merge_failed", Kinds(Tick()));
        Assert.Equal(["a"], AfterMerges);
        Assert.Equal("failed", JsonRead.Str(Am("a")["status"]));
        Assert.Equal("fail", JsonRead.Str(Am("a")["scripts"]![0]!["status"]));
    }

    [Fact]
    public void FailureWithoutScriptsNamesTheCommonLog()
    {
        Merge("a", 1);
        Tick();
        WriteResult("a", new JsonObject { ["status"] = "failed", ["at"] = Time.Iso(), ["code"] = 1 });
        Assert.Equal(["a: команда после мержа «?» не удалась (код 1); вывод — .aiflow/a/after_merge.log, кнопка «Вывод» в панели"],
            Texts(Tick(), "after_merge_failed"));
    }

    [Fact]
    public void ProgressFileUpdatesScriptsAndDoesNotFinish()
    {
        Merge("a", 1);
        Tick(); // the start
        var scripts = new JsonArray(new JsonObject { ["cmd"] = "deploy", ["status"] = "run", ["code"] = null, ["at"] = Time.Iso() });
        WriteResult("a", new JsonObject { ["at"] = Time.Iso(), ["scripts"] = scripts.DeepClone() });
        Tick();
        var am = Am("a");
        Assert.True(JsonNode.DeepEquals(scripts, am["scripts"]));
        Assert.False(am.ContainsKey("status"));
    }

    [Fact]
    public void FailedRerunIsToldAgain()
    {
        Merge("a", 1);
        Patch("a", new JsonObject { ["after_merge"] = new JsonObject { ["wanted"] = "2020-01-01T00:00:00+00:00" } }); // the key of a run: the time of the request
        Tick();
        JsonObject Failed() => new() { ["status"] = "failed", ["at"] = Time.Iso(), ["command"] = "deploy", ["code"] = 2 };
        WriteResult("a", Failed());
        Assert.Contains("after_merge_failed", Kinds(Tick()));
        var t = Task("a");
        var (why, am) = AfterMerge.AfterMergeRerun(t, ["deploy"], JsonValue.Create(0));
        Assert.Equal(string.Empty, why);
        t["after_merge"] = am;
        Store.SaveTask(t);
        Tick(); // the start of the rerun
        Assert.Equal(["a", "a"], AfterMerges);
        Thread.Sleep(1100); // the result of the rerun is later than its start, in seconds
        WriteResult("a", Failed());
        Assert.Contains("after_merge_failed", Kinds(Tick()));
    }

    [Fact]
    public void LostCommandsAreTold()
    {
        Merge("a", 1);
        Tick(); // the start
        var am = (JsonObject)Am("a").DeepClone();
        am.Remove("pid"); // the process is gone, there is no result
        am["at"] = Ago(5);
        am["scripts"]![0]!["status"] = "run";
        Patch("a", new JsonObject { ["after_merge"] = am });
        var events = Tick();
        Assert.Equal("lost", JsonRead.Str(Am("a")["status"]));
        Assert.Equal("fail", JsonRead.Str(Am("a")["scripts"]![0]!["status"]));
        Assert.Equal(["a: команды после мержа прервались без итога; журнал — .aiflow/a/after_merge.log"],
            Texts(events, "after_merge_failed"));
    }

    [Fact]
    public void NoCommandsNothingRuns()
    {
        Config(new JsonObject { ["plan_check"] = "off" });
        Merge("a", 1);
        Tick();
        Assert.Empty(AfterMerges);
        Assert.False(Task("a").ContainsKey("after_merge"));
    }

    [Fact]
    public void CommandsThatDidNotStartAreTold()
    {
        Merge("a", 1);
        SpawnPid = null;
        var events = Tick();
        Assert.Equal("failed", JsonRead.Str(Am("a")["status"]));
        Assert.Equal(["a: команды после мержа не запустились"], Texts(events, "after_merge_failed"));
    }
}

/// <summary>
/// <c>TaskFiles</c> of <c>test_dispatcher.py</c>: the files attached to a task are removed <c>files_keep_days</c> after
/// its end.
/// </summary>
public sealed class TaskFilesTests : ProjectCase
{
    private const double Day = 24 * 60;

    private string AttachFile(string tid, string name)
    {
        var folder = Path.Combine(Project.Root, ".aiflow", tid, "files");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), "data");
        return folder;
    }

    [Fact]
    public void FilesAreDroppedAfterTheKeepDays()
    {
        Add("a", new JsonObject { ["state"] = "merged", ["state_at"] = Ago(29 * Day) });
        var folder = AttachFile("a", "shot.png");
        Tick();
        Assert.True(File.Exists(Path.Combine(folder, "shot.png")));
        Patch("a", new JsonObject { ["state_at"] = Ago(31 * Day) });
        Tick();
        Assert.False(Directory.Exists(folder));
        Assert.True(JsonRead.Truthy(Task("a")["files_dropped"]));
    }

    [Fact]
    public void RunningTaskKeepsItsFilesAndATaskWithoutFilesIsMarked()
    {
        Add("a", new JsonObject { ["state"] = "planning" });
        var folder = AttachFile("a", "x.txt");
        Add("b", new JsonObject { ["state"] = "cancelled", ["state_at"] = Ago(60) });
        Tick();
        Assert.True(File.Exists(Path.Combine(folder, "x.txt")));
        Assert.True(JsonRead.Truthy(Task("b")["files_dropped"]));
    }

    [Fact]
    public void KeepDaysZeroKeepsTheFiles()
    {
        SetConfig(new JsonObject { ["files_keep_days"] = 0 });
        Add("a", new JsonObject { ["state"] = "merged", ["state_at"] = Ago(400 * Day) });
        var folder = AttachFile("a", "x.txt");
        Tick();
        Assert.True(File.Exists(Path.Combine(folder, "x.txt")));
        Assert.False(Task("a").ContainsKey("files_dropped"));
    }
}

/// <summary>The worktree and after-merge events of a pass in English (<c>AIFLOW_LANG=en</c>).</summary>
public sealed class WorktreeEnglishEventsTests : ProjectCase
{
    public WorktreeEnglishEventsTests()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");
        Lang.Forget();
    }

    [Fact]
    public void AfterMergeFailed()
    {
        SetConfig(new JsonObject { ["after_merge"] = new JsonArray("deploy") });
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Gh.Prs[1]["state"] = "MERGED";
        Tick();
        Tick();
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "a", "after_merge.json"),
            new JsonObject { ["status"] = "failed", ["at"] = Time.Iso(), ["command"] = "deploy", ["code"] = 2 });
        Assert.Equal(["a: the after-merge command `deploy` failed (exit code 2); output: .aiflow/a/after_merge.log, the \"Output\" button in the panel"],
            Texts(Tick(), "after_merge_failed"));
    }

    [Fact]
    public void SetupFailed()
    {
        SetConfig(new JsonObject { ["worktree_setup"] = new JsonArray("install") });
        Directory.CreateDirectory(Path.Combine(Project.Root, ".claude", "worktrees", "a"));
        Add("a");
        Tick();
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "a", "setup.json"),
            new JsonObject { ["status"] = "failed", ["at"] = Time.Iso(), ["command"] = "install", ["code"] = 1 });
        Assert.Equal(["a: the worktree setup failed on the command `install` (exit code 1). The task goes on; log: .aiflow/a/setup.log"],
            Texts(Tick(), "error"));
    }

    [Fact]
    public void WorktreeKept()
    {
        Add("a", new JsonObject
        {
            ["state"] = "merged",
            ["state_at"] = Ago(90),
            ["worktree_drop"] = new JsonObject { ["tries"] = 2, ["at"] = Time.Iso(), ["pid"] = Environment.ProcessId },
        });
        Directory.CreateDirectory(Path.Combine(Project.Root, ".claude", "worktrees", "a"));
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "a", "worktree.json"),
            new JsonObject { ["status"] = "failed", ["at"] = Time.Iso(), ["error"] = "file in use" });
        Assert.Equal(["a: could not remove the worktree .claude/worktrees/a (file in use). Remove it yourself after you close "
            + "the programs that hold its files: git worktree remove --force .claude/worktrees/a"], Texts(Tick(), "error"));
    }
}
