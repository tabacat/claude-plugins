using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// The commands of the panel and the CLI when a pass fails or stops: a command is neither lost nor applied twice.
/// </summary>
public sealed class QueueCommandTests : BaseCase
{
    private IGh? _otherGh;

    private string TakenFile => Path.Combine(Store.Runs, "commands.taken.jsonl");

    private string QueueFile => Path.Combine(Store.Runs, "queue.json");

    protected override Dispatcher NewDispatcher() => new(Store, Clis, _otherGh ?? Gh, Spawners,
        mergeInspect: (_, _) => new MergeCheck("wait", string.Empty, 0, true));

    [Fact]
    public void AFailureLaterInThePassKeepsThePause()
    {
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Gh.Runs = [null!]; // the check of the base branch, which comes after the commands, breaks on it

        Assert.ThrowsAny<Exception>(Tick);

        Assert.Equal(["manual"], Pauses());
        Assert.False(File.Exists(TakenFile));
    }

    [Fact]
    public void ACommandThatThrowsIsReportedAndTheOthersRun()
    {
        Add("b");
        Store.Command(new JsonObject { ["cmd"] = "limit_pause", ["until"] = "9999-12-31T23:59:59+00:00" }); // no time after it
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Store.Command(new JsonObject { ["cmd"] = "hold", ["id"] = "b" });

        var events = Tick();

        var error = Assert.Single(Texts(events, "error"));
        Assert.Contains("команда «limit_pause» не выполнена", error, StringComparison.Ordinal);
        Assert.Equal(["manual"], Pauses());
        Assert.True(JsonRead.Truthy(Task("b")["hold"]));
        Assert.DoesNotContain("error", Kinds(Tick())); // it is not tried again
    }

    [Fact]
    public void ACommandOfATaskThatThrowsNamesTheTask()
    {
        ToPlanReview("a", 5);
        Gh.Prs[5]["labels"] = null; // the label of the approval cannot be added
        Store.Command(new JsonObject { ["cmd"] = "approve", ["id"] = "a" });
        Store.Command(new JsonObject { ["cmd"] = "pause" });

        var events = Tick();

        Assert.Contains(Texts(events, "error"), x => x.StartsWith("a: команда «approve» не выполнена", StringComparison.Ordinal));
        Assert.Equal("plan_review", State("a"));
        Assert.Equal(["manual"], Pauses());
    }

    [Fact]
    public void AStopAfterTheRetryIsWrittenWakesTheSessionOnce()
    {
        Send(Prepare("retry"));
        File.Move(Path.Combine(Store.Runs, "commands.jsonl"), TakenFile);
        Patch("a", new JsonObject { ["retry_requested"] = true }); // the pass saved this and stopped
        var sessions = Claude.Launched.Count + Claude.Resumed.Count;

        Tick();

        Assert.Equal("in_progress", State("a"));
        Assert.False(JsonRead.Truthy(Task("a")["retry_requested"]));
        Assert.InRange(Claude.Launched.Count + Claude.Resumed.Count, sessions, sessions + 1);
    }

    [Fact]
    public void AStopInTheMiddleOfAnAmendmentDoesNotAddItTwice()
    {
        ToReady("a", 5);
        Store.Command(new JsonObject { ["cmd"] = "amend", ["id"] = "a", ["text"] = "ещё кнопку" });
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Gh.OnCall = _ => throw new OutOfMemoryException(); // the process dies in the call that posts the comment
        Assert.Throws<OutOfMemoryException>(Tick);
        Gh.OnCall = null;
        Assert.True(File.Exists(TakenFile));

        Tick();

        Assert.Single((JsonArray)Task("a")["amendments"]!);
        Assert.Equal(["manual"], Pauses());
        Assert.False(File.Exists(TakenFile));
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("resume")]
    [InlineData("limit_pause")]
    [InlineData("accept_red")]
    [InlineData("fix_base")]
    [InlineData("amend")]
    [InlineData("retry")]
    [InlineData("hold")]
    [InlineData("unhold")]
    [InlineData("approve")]
    [InlineData("allow_paths")]
    [InlineData("paths_allowed")]
    [InlineData("rerun_script")]
    [InlineData("goal_rounds")]
    [InlineData("cancel")]
    public void AStopAfterTheQueueIsSavedDoesNotRepeatTheCommand(string kind)
    {
        var command = Prepare(kind);
        var before = Seen();
        var line = Send(command);
        Tick();
        Tick(); // what the command started settles
        var after = Seen();
        var events = Store.Events(1000).Count;
        Assert.NotEqual(before, after);

        ToQueue(q => q["last_command"] = JsonNode.Parse(line)!["cid"]!.DeepClone());
        File.WriteAllText(TakenFile, line);
        Tick();

        Assert.Equal(after, Seen());
        Assert.Equal(events, Store.Events(1000).Count);
        Assert.False(File.Exists(TakenFile));
    }

    [Theory]
    [InlineData("amend")]
    [InlineData("hold")]
    [InlineData("unhold")]
    [InlineData("approve")]
    [InlineData("allow_paths")]
    [InlineData("paths_allowed")]
    [InlineData("rerun_script")]
    [InlineData("goal_rounds")]
    [InlineData("cancel")]
    public void AStopBetweenTheTaskAndTheQueueRepeatsTheCommandWithoutHarm(string kind)
    {
        var command = Prepare(kind);
        var queue = File.ReadAllText(QueueFile);
        var line = Send(command);
        Tick();
        Tick();
        var after = Seen();

        File.WriteAllText(QueueFile, queue); // the queue of the pass that stopped was not saved
        File.WriteAllText(TakenFile, line);
        Tick();

        Assert.Equal(after, Seen());
        Assert.False(File.Exists(TakenFile));
    }

    [Fact]
    public void PathsAllowedHalfwayAreAllowedOnce()
    {
        ToDelegated("a");
        Send(new JsonObject { ["cmd"] = "allow_paths", ["id"] = "a", ["paths"] = new JsonArray("ci.yml") });
        File.Move(Path.Combine(Store.Runs, "commands.jsonl"), TakenFile);
        ProtectedPaths.ApplyAllowedPaths(Store, Task("a"), ["ci.yml"]); // the pass saved this and stopped
        var history = ((JsonArray)Task("a")["history"]!).Count;

        Tick();

        Assert.Equal(["ci.yml"], ((JsonArray)Task("a")["allowed_protected_paths"]!).Select(x => JsonRead.Str(x)));
        Assert.Equal(history, ((JsonArray)Task("a")["history"]!).Count);
        Assert.Single(Store.Events(100), e => JsonRead.Str(e!["kind"]) == "config");
    }

    [Fact]
    public void TheRestWaitsWhileACommandCannotBeConfirmed()
    {
        Add("g", new JsonObject { ["kind"] = "goal", ["hold"] = true });
        Store.Command(new JsonObject { ["cmd"] = "goal_rounds", ["id"] = "g", ["n"] = 3 });
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        var blocked = Path.Combine(Store.Runs, $".commands.taken.{Environment.ProcessId}.tmp");
        Directory.CreateDirectory(blocked);

        Tick();
        Assert.Equal(3, JsonRead.Int(Task("g")["goal_extra_rounds"]));
        Assert.Empty(Pauses());

        Directory.Delete(blocked);
        Tick();
        Assert.Equal(3, JsonRead.Int(Task("g")["goal_extra_rounds"]));
        Assert.Equal(["manual"], Pauses());
    }

    [Fact]
    public void ThePassWithoutGhAppliesTheCommandsAndForgetsThem()
    {
        _otherGh = new MissingTool(new AiflowError("no gh"));
        Store.Command(new JsonObject { ["cmd"] = "pause" });

        Assert.Throws<AiflowError>(Tick);

        Assert.Equal(["manual"], Pauses());
        Assert.False(File.Exists(TakenFile));
    }

    /// <summary>Puts the project into a state where the command does something; → the command.</summary>
    private JsonObject Prepare(string kind)
    {
        var command = new JsonObject { ["cmd"] = kind };
        switch (kind)
        {
            case "resume":
                Store.Command(new JsonObject { ["cmd"] = "pause" });
                break;
            case "limit_pause":
                command["until"] = Ago(-120);
                break;
            case "accept_red" or "fix_base":
                SetConfig(new JsonObject { ["base_fix"] = "ask" });
                Red();
                Tick();
                Red(attempt: 2);
                break;
            case "approve":
                ToPlanReview("a", 5);
                break;
            case "rerun_script":
                SetConfig(new JsonObject { ["after_merge"] = new JsonArray("deploy") });
                Add("a", new JsonObject
                {
                    ["state"] = "merged",
                    ["after_merge"] = new JsonObject { ["at"] = Ago(5), ["status"] = "failed" },
                });
                command["index"] = 0;
                break;
            case "goal_rounds":
                Add("a", new JsonObject { ["kind"] = "goal" });
                command["n"] = 3;
                break;
            case "pause":
                break;
            default:
                ToDelegated("a");
                break;
        }

        switch (kind)
        {
            case "retry":
                Patch("a", new JsonObject { ["state"] = "needs_human" });
                break;
            case "unhold":
                Patch("a", new JsonObject { ["hold"] = true });
                break;
            case "amend":
                command["text"] = "ещё кнопку";
                break;
            case "allow_paths" or "paths_allowed":
                command["paths"] = new JsonArray("ci.yml");
                Claude.FinishTurn(Sid("a", "worker"));
                break;
        }

        if (kind is not ("pause" or "limit_pause" or "resume" or "accept_red" or "fix_base"))
        {
            command["id"] = "a";
        }

        Tick();
        return command;
    }

    // queues the command; → its line in the file
    private string Send(JsonObject command)
    {
        Store.Command(command);
        return File.ReadAllText(Path.Combine(Store.Runs, "commands.jsonl"));
    }

    /// <summary>What a command can change, without the times.</summary>
    private string Seen()
    {
        var lines = new List<string>
        {
            "pauses " + string.Join(' ', Pauses()),
            $"base {JsonRead.Str(Fix()["task"])} {Store.Queue().ContainsKey("base_red_ok")}",
            $"sessions {Claude.Launched.Count} {Claude.Resumed.Count} {Claude.Stopped.Count}",
            $"scripts {AfterMerges.Count}",
        };
        foreach (var t in Store.Tasks())
        {
            lines.Add(string.Join(' ', JsonRead.Str(t["id"]), JsonRead.Str(t["state"]), JsonRead.Truthy(t["hold"]), JsonRead.Truthy(t["plan_approved"]),
                JsonRead.Truthy(t["retry_requested"]), (t["amendments"] as JsonArray)?.Count ?? 0, JsonRead.Int(t["goal_extra_rounds"]) ?? 0,
                (t["allowed_protected_paths"] as JsonArray)?.Count ?? 0, (t["history"] as JsonArray)?.Count ?? 0));
        }

        return string.Join('\n', lines);
    }
}
