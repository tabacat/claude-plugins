using System.Text.Json.Nodes;
using Aiflow.Tools;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>The chat of "Give a task" is found by its mark, not by its name.</summary>
public sealed class CoordinatorTests : ProjectCase
{
    private JsonObject Session(string sid, string name, string state = "done", string? cwd = null) => new()
    {
        ["id"] = sid,
        ["name"] = name,
        ["state"] = state,
        ["sessionId"] = "uuid-" + sid,
        ["cwd"] = cwd ?? Project.Root,
        ["startedAt"] = Claude.Sessions.Count,
    };

    private (string Sid, bool Started) Open() => Coordinator.Open(Store, Clis);

    [Fact]
    public void CoordinatorToolRunsTheChatOnCodexAndAChangeReplacesIt()
    {
        SetConfig(new JsonObject { ["coordinator_tool"] = "codex", ["coordinator_model"] = "gpt-5.2" });
        var codex = new FakeCodex(Store.Root);
        var clis = new Aiflow.Tools.Sessions.SessionClis([Claude, codex.Cli]);

        var (sid, started) = Coordinator.Open(Store, clis);

        Assert.True(started);
        Assert.Empty(Claude.Launched);
        var record = Aiflow.Tools.Sessions.HostedSessions.Read(sid)!;
        Assert.Equal(("aiflow:orchestrator", "gpt-5.2"), (JsonRead.AsString(record["agent"]), JsonRead.AsString(record["model"])));
        Assert.Contains("aiflow status --intake-rules", JsonRead.Str(record["instructions"]));
        Assert.False(record.ContainsKey("cache_setting")); // the chat waits for the user: no cache option
        Assert.Equal((sid, false), Coordinator.Open(Store, clis));
        Assert.Single(codex.Turns);

        SetConfig(new JsonObject { ["coordinator_tool"] = "claude" });
        var (fresh, again) = Coordinator.Open(Store, clis);
        Assert.True(again);
        Assert.NotEqual(sid, fresh);
        Assert.Single(Claude.Launched);
        Assert.Equal("stopped", JsonRead.AsString(clis.Sessions()[sid]["state"])); // the old chat on the other CLI ends
    }

    [Fact]
    public void ChatIsFoundByItsMarkAfterARename()
    {
        var (sid, started) = Open();
        Assert.True(started);
        var run = LastLaunched;
        Assert.Equal("aiflow:orchestrator", JsonRead.Str(run["agent"]));
        Assert.Null(run["prompt"]);
        Assert.Contains("aiflow status --intake-rules", JsonRead.Str(run["system"]));
        Assert.Contains("aiflow search", JsonRead.Str(run["system"])); // the past is answered here, not queued
        Assert.Contains($"project {Path.GetFileName(Project.Root)}", JsonRead.Str(run["system"]));
        Claude.Sessions[sid]["name"] = "db-schema-cache"; // Claude Code renamed the chat itself
        Claude.Sessions[sid]["state"] = "done";
        Assert.Equal((sid, false), Open());
        Assert.Single(Claude.Launched);
    }

    [Fact]
    public void ChatsOfThisFolderNotMarkedAreReplaced()
    {
        Claude.Sessions["plain"] = Session("plain", "webshop");
        Claude.Sessions["old"] = Session("old", "aiflow");
        Claude.Sessions["busy"] = Session("busy", "aiflow", state: "working");
        Claude.Sessions["far"] = Session("far", "aiflow", cwd: Path.Combine(Env.Dir, "elsewhere"));
        AiflowJson.Write(Path.Combine(Store.Runs, "orchestrator.json"), new JsonObject { ["session_id"] = "uuid-plain" });
        var (sid, started) = Open();
        Assert.True(started);
        Assert.DoesNotContain(sid, new[] { "plain", "old", "busy", "far" });
        Assert.Equal("stopped", JsonRead.Str(Claude.Sessions["old"]["state"]));
        Assert.Equal("done", JsonRead.Str(Claude.Sessions["plain"]["state"]));
        Assert.Equal("working", JsonRead.Str(Claude.Sessions["busy"]["state"]));
        Assert.Equal("done", JsonRead.Str(Claude.Sessions["far"]["state"]));
    }

    [Fact]
    public void ChatOfOldRulesIsReplaced()
    {
        var (sid, _) = Open();
        Claude.FinishTurn(sid);
        var path = Path.Combine(Store.Runs, "orchestrator_chat.json");
        var mark = (JsonObject)AiflowJson.Read(path)!;
        mark["rev"] = 1;
        AiflowJson.Write(path, mark);
        var (next, started) = Open();
        Assert.True(started);
        Assert.NotEqual(sid, next);
        Assert.Equal("stopped", JsonRead.Str(Claude.Sessions[sid]["state"]));
    }

    [Fact]
    public void ChangedModelSettingReplacesTheChat()
    {
        var (sid, _) = Open();
        Assert.Equal("sonnet", JsonRead.Str(LastLaunched["model"]));
        Claude.FinishTurn(sid);
        Store.SetConfig("coordinator_model", "opus");
        Store.SetConfig("coordinator_effort", "high");
        var (next, started) = Open();
        Assert.True(started);
        Assert.Equal("opus", JsonRead.Str(LastLaunched["model"]));
        Assert.Equal("high", JsonRead.Str(LastLaunched["effort"]));
        Assert.Equal("stopped", JsonRead.Str(Claude.Sessions[sid]["state"]));
        Assert.Equal((next, false), Open());
    }

    [Fact]
    public void ChatOfAnOlderPluginVersionIsReplaced()
    {
        var (sid, _) = Open();
        Claude.FinishTurn(sid);
        var path = Path.Combine(Store.Runs, "orchestrator_chat.json");
        var mark = (JsonObject)AiflowJson.Read(path)!;
        mark["version"] = "0.2.118";
        AiflowJson.Write(path, mark);
        Assert.True(Open().Started);
        Assert.Equal("stopped", JsonRead.Str(Claude.Sessions[sid]["state"]));
    }

    [Fact]
    public void StoppedChatIsReplaced()
    {
        var (sid, _) = Open();
        Claude.Stop(sid);
        var (next, started) = Open();
        Assert.True(started);
        Assert.NotEqual(sid, next);
    }

    [Fact]
    public void FreshReplacesALiveChatAndIsRefusedDuringATurn()
    {
        var (sid, _) = Open();
        Assert.Throws<Coordinator.BusyError>(() => Coordinator.Open(Store, Clis, fresh: true)); // a launched chat is in a turn
        Claude.FinishTurn(sid, "blocked"); // an open question does not block
        var (next, started) = Coordinator.Open(Store, Clis, fresh: true);
        Assert.True(started);
        Assert.NotEqual(sid, next);
        Assert.Equal("stopped", JsonRead.Str(Claude.Sessions[sid]["state"]));
        Assert.Equal((next, false), Open());
    }

    [Fact]
    public void AFreshChatThatDoesNotStartLeavesTheOldOne()
    {
        var (sid, _) = Open();
        Claude.FinishTurn(sid);
        Claude.FailLaunch = true;
        Assert.Throws<AiflowError>(() => Coordinator.Open(Store, Clis, fresh: true));
        Assert.Equal("done", JsonRead.Str(Claude.Sessions[sid]["state"]));
        Assert.Equal((sid, false), Open());
    }

    [Fact]
    public void ANewChatIsLinkedToTheOneThatTheUserHasWrittenTo()
    {
        SetConfig(new JsonObject { ["coordinator_tool"] = "codex" });
        var codex = new FakeCodex(Store.Root);
        var clis = new Aiflow.Tools.Sessions.SessionClis([Claude, codex.Cli]);
        string? Previous(string sid) => JsonRead.AsString(Aiflow.Tools.Sessions.HostedSessions.Read(sid)!["previous"]);
        // a coordinator starts without a prompt, the fake writes a turn into its log all the same
        string Silent(string sid)
        {
            File.Delete(Aiflow.Tools.Sessions.HostedSessions.EventLog(sid));
            return sid;
        }

        string Fresh() => Silent(Coordinator.Open(Store, clis, fresh: true).Sid);

        var first = Silent(Coordinator.Open(Store, clis).Sid);
        var second = Fresh();
        Assert.Null(Previous(second)); // nothing was said in the first one

        Aiflow.Tools.Sessions.HostedSessions.Append(second, """{"kind":"user","id":"u1","text":"a task"}""");
        var third = Fresh();
        Assert.Equal(second, Previous(third));
        var latest = Fresh();
        Assert.Equal(second, Previous(latest)); // presses in a row leave one link
        Assert.NotEqual(first, third);

        Aiflow.Tools.Sessions.HostedSessions.Append(latest, """{"kind":"user","id":"u2","text":"another"}""");
        SetConfig(new JsonObject { ["coordinator_tool"] = "codex", ["coordinator_model"] = "gpt-5.2" });
        var (changed, started) = Coordinator.Open(Store, clis); // aiflow itself replaces the chat
        Assert.True(started);
        Assert.Equal(latest, Previous(changed));
    }

    [Fact]
    public void LaunchThatFailsSaysSo()
    {
        Claude.FailLaunch = true;
        var error = Assert.Throws<AiflowError>(() => Open());
        Assert.Contains("координатора", error.Message);
    }
}

/// <summary>
/// The usage of the coordinator chats counts with the project. The pass reads the transcripts into
/// <c>coordinator.json</c>, and the panel state adds them to the project.
/// </summary>
public sealed class CoordinatorUsageTests : ProjectCase
{
    private void Transcript(string sessionId, int output) =>
        Env.Transcript($"{sessionId}.jsonl", new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject
            {
                ["id"] = "m-" + sessionId,
                ["model"] = "claude-sonnet-5-5",
                ["usage"] = new JsonObject { ["input_tokens"] = 100, ["output_tokens"] = output },
            },
        }.ToJsonString() + "\n", "p");

    private long Tokens()
    {
        var total = 0L;
        foreach (var (_, node) in Usage.CoordinatorSessions(Store))
        {
            foreach (var (_, m) in node?["usage"]?["models"] as JsonObject ?? [])
            {
                total += (JsonRead.Int(m?["input"]) ?? 0) + (JsonRead.Int(m?["output"]) ?? 0);
            }
        }

        return total;
    }

    [Fact]
    public void UsageOfTheChatIsCounted()
    {
        var (sid, _) = Coordinator.Open(Store, Clis);
        Transcript(JsonRead.Str(Claude.Sessions[sid]["sessionId"]), 50);
        Add("a", new JsonObject { ["state"] = "merged" });
        Tick();
        Assert.Equal(150, Tokens());
        var state = PanelState();
        var co = (JsonObject)state["coordinator"]!;
        Assert.Equal(150, JsonRead.Int(co["tokens"]));
        Assert.Equal(50, JsonRead.Int(co["usage"]!["claude-sonnet-5-5"]!["output"]));
        Assert.Equal(50, JsonRead.Int(state["usage"]!["claude-sonnet-5-5"]!["output"]));
        Assert.Single((JsonArray)co["chats"]!);
        Assert.False(co.ContainsKey("raw"));
    }

    [Fact]
    public void UsageOfAReplacedChatIsKept()
    {
        Claude.Sessions["old"] = new JsonObject
        {
            ["id"] = "old",
            ["name"] = "aiflow",
            ["state"] = "done",
            ["sessionId"] = "uuid-old",
            ["cwd"] = Project.Root,
        };
        Transcript("uuid-old", 70);
        Coordinator.Open(Store, Clis);
        Tick();
        Assert.Equal(170, Tokens());
        Assert.Equal(170, JsonRead.Int(PanelState()["coordinator"]!["tokens"]));
    }
}
