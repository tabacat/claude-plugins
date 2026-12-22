using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue;

namespace Aiflow.Tests.Hooks;

/// <summary><c>aiflow hook message-guard</c>: who may write to whom with <c>SendMessage</c>.</summary>
public sealed class MessageGuardTests : HookCase
{
    private const string HomeSession = "aaaaaaaa-1111-4222-8333-444455556666";
    private const string HomeSid = "3fa9c1d2";
    private const string Socket = "/tmp/cc-msg-home.sock";

    private readonly string? _configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
    private readonly string _claude;

    public MessageGuardTests()
    {
        _claude = Path.Combine(Tmp, "claude-config");
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", _claude);
        AiflowJson.Write(Path.Combine(_claude, "sessions", "1.json"),
            new JsonObject { ["sessionId"] = HomeSession, ["messagingSocketPath"] = Socket });
    }

    [Theory]
    [InlineData("aiflow-home")]
    [InlineData("Aiflow-Home [3fa9c1]")]
    [InlineData("uds:" + Socket)]
    [InlineData("aiflow")]
    [InlineData("uds:/tmp/cc-msg-other.sock")]
    public void ATaskSessionWritesToNoOtherSession(string to)
    {
        Mark();
        Guard([]);
        Assert.True(Refused(to));
    }

    [Theory]
    [InlineData("main")]
    [InlineData("a435af5eb5fe17ff3")]
    [InlineData("reviewer")]
    [InlineData("agent_7")]
    public void ATaskSessionWritesToItsOwnSubagents(string to)
    {
        Mark();
        Guard([]);
        var transcript = Path.Combine(Tmp, "transcripts", SessionId + ".jsonl");
        var agents = Path.Combine(Tmp, "transcripts", SessionId, "subagents");
        AiflowJson.Write(Path.Combine(agents, "agent-a0000000000000000.meta.json"), new JsonObject { ["name"] = "reviewer" });
        AiflowJson.Write(Path.Combine(agents, "agent-agent_7.meta.json"), new JsonObject());

        Assert.Null(Send(to, new JsonObject { ["transcript_path"] = transcript }));
    }

    [Theory]
    [InlineData("aiflow-home")]
    [InlineData(HomeSession)]
    [InlineData("local_" + HomeSession)]
    [InlineData(HomeSid)]
    [InlineData("uds:" + Socket)]
    public void AManualSessionDoesNotWriteToTheHomeChat(string to)
    {
        Mark();
        Assert.True(Refused(to));
    }

    [Fact]
    public void AManualSessionWritesToOtherSessions()
    {
        Mark();
        Assert.Null(Send("aiflow"));
        Assert.Null(Send("uds:/tmp/cc-msg-other.sock"));
    }

    [Fact]
    public void TheHomeChatAnswersOtherSessions()
    {
        Mark();
        Assert.Null(Send("aiflow", new JsonObject { ["session_id"] = HomeSession }));
    }

    [Fact]
    public void WithoutAMarkFileTheNameIsStillRefused() => Assert.True(Refused("aiflow-home"));

    [Fact]
    public void AnAiflowAgentAndTheProjectChatAreAiflowSessions()
    {
        Assert.True(Refused("aiflow", new JsonObject { ["agent_type"] = "aiflow:worker" }));
        var project = Path.Combine(Tmp, "webshop");
        AiflowJson.Write(Path.Combine(project, ".aiflow", "config.json"), new JsonObject());
        AiflowJson.Write(Path.Combine(project, ".aiflow", "orchestrator_chat.json"),
            new JsonObject { ["session_id"] = SessionId });
        Assert.True(Refused("aiflow", new JsonObject { ["cwd"] = project }));
    }

    [Fact]
    public void AnEmptyOrNonTextAddressGivesNoAnswer()
    {
        Guard([]);
        Assert.Null(Send("  "));
        Assert.Null(Hook("message-guard", Payload(5, null)));
    }

    public override void Dispose()
    {
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", _configDir);
        base.Dispose();
    }

    private void Mark() => AiflowJson.Write(Path.Combine(Home, HomeCoordinator.MarkFile),
        new JsonObject { ["sid"] = HomeSid, ["session_id"] = HomeSession });

    private static JsonObject Payload(JsonNode to, JsonObject? extra)
    {
        var payload = new JsonObject
        {
            ["session_id"] = SessionId,
            ["tool_name"] = "SendMessage",
            ["tool_input"] = new JsonObject { ["to"] = to, ["message"] = "hello" },
        };
        foreach (var (key, value) in extra ?? [])
        {
            payload[key] = value?.DeepClone();
        }

        return payload;
    }

    private JsonObject? Send(string to, JsonObject? extra = null) => Hook("message-guard", Payload(to, extra));

    private bool Refused(string to, JsonObject? extra = null) =>
        Send(to, extra) is { } answer && JsonRead.AsString(Specific(answer)["permissionDecision"]) == "deny";
}
