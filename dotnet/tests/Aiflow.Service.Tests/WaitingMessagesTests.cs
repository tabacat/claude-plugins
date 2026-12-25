using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Testing;
using Aiflow.Tools.Sessions;

namespace Aiflow.Service.Tests;

/// <summary>The rounds of the service send what waits in the sessions for the reset of the usage limit.</summary>
public sealed class WaitingMessagesTests : ServiceCase
{
    private readonly FakeAgentCli _agent;
    private readonly string _sid;

    public WaitingMessagesTests()
    {
        _agent = new FakeAgentCli(CliCatalog.Opencode, Root) { Opening = true };
        Seams = Seams with { Hosted = _agent.Seams };
        _sid = HostedSessions.NewSid(CliCatalog.Opencode);
        Wait();
    }

    // the usage limit has ended the holder; the messages are due 32 minutes after it
    private void Wait(int tries = 1, string status = HostedSessions.Failed) => HostedSessions.Write(new JsonObject
    {
        ["sid"] = _sid,
        ["tool"] = CliCatalog.Opencode,
        ["runner"] = HolderCli.Runner,
        ["format"] = HolderEvents.Format,
        ["status"] = status,
        ["root"] = Root,
        ["cwd"] = Root,
        ["thread_id"] = "ses_1",
        ["pending"] = new JsonArray(new JsonObject { ["id"] = "m1", ["text"] = "fix it", ["source"] = "panel" }),
        ["limit_wait"] = new JsonObject { ["at"] = Time.Iso(Clock.Now), ["text"] = "usage limit", ["tries"] = tries },
    });

    // a round of a service that has just started: it knows only the files
    private void Round(double minutesLater = 0)
    {
        Clock.Now += TimeSpan.FromMinutes(minutesLater);
        new ServiceHost(Seams).Round(Time.Iso(Clock));
    }

    private JsonObject Record() => HostedSessions.Read(_sid)!;

    [Fact]
    public void The_messages_go_once_when_the_time_has_come_and_not_before()
    {
        Round();
        Round(31);
        Assert.Empty(_agent.Turns);

        Round(2);
        Round(1);

        Assert.Equal((_sid, "fix it"), (JsonRead.Str(Assert.Single(_agent.Turns)["sid"]), JsonRead.Str(_agent.Turns[0]["prompt"])));
        Assert.Equal(HostedSessions.Running, JsonRead.Str(Record()["status"]));
        _agent.Finish(_sid);
        Round(60);
        Assert.Single(_agent.Turns);
    }

    [Fact]
    public void An_attempt_that_a_restart_of_the_computer_cut_off_is_made_again()
    {
        Round(33);
        _agent.Live.Clear(); // the holder is gone before the agent took the message
        HostedSessions.Update(_sid, r => r["limit_wait"]!["at"] = Time.Iso(Clock.Now)); // the claim has the time of this machine

        Round(1);
        Assert.Single(_agent.Turns);
        Round(32);
        Assert.Equal(2, _agent.Turns.Count);
        Assert.Equal("fix it", JsonRead.Str(_agent.Turns[1]["prompt"]));
    }

    [Theory]
    [InlineData(HolderStart.LimitTries, HostedSessions.Failed)]
    [InlineData(1, HostedSessions.Stopped)]
    public void After_three_attempts_or_a_stop_nothing_is_sent(int tries, string status)
    {
        Wait(tries, status);
        Round(600);
        Assert.Empty(_agent.Turns);
        Assert.Single(HolderStart.Pending(Record()));
    }

    [Fact]
    public void After_a_change_of_the_model_they_go_in_the_next_round()
    {
        Wait(HolderStart.LimitTries);
        Assert.True(((HolderCli)_agent.Cli).Model(_sid, "opencode/other", string.Empty, "why").Ok);
        HostedSessions.Update(_sid, r => r["limit_wait"]!["at"] = Time.Iso(Clock.Now));

        Round();

        Assert.Equal("opencode/other", JsonRead.Str(Assert.Single(_agent.Turns)["launch"]!["model"]));
    }

    [Fact]
    public void While_the_subscription_waits_for_the_permission_they_stay_and_no_attempt_is_counted()
    {
        HostedSessions.Update(_sid, r => r["model"] = "opencode-go/glm");
        Assert.Null(GlobalSettings.SetApproval("opencode", "week", 80));
        AiflowJson.Write(LimitHolds.PathOf(), JsonNode.Parse("""
            {"holds": {"opencode": {"windows": {"week": {"resets_at": "2026-03-01T10:00:00Z"}}}}}
            """));

        Round(33);
        Round(33);
        Assert.Empty(_agent.Turns);
        Assert.Equal(1, JsonRead.Int(Record()["limit_wait"]!["tries"]));

        LimitHolds.Allow("opencode", ["week"]);
        Round(1);
        Round(1);
        Assert.Equal("fix it", JsonRead.Str(Assert.Single(_agent.Turns)["prompt"]));
    }

    [Fact]
    public void A_start_that_fails_is_not_tried_in_each_round()
    {
        _agent.Installed = false;

        Round(33);
        HostedSessions.Update(_sid, r => r["limit_wait"]!["at"] = Time.Iso(Clock.Now));
        Round(1);

        Assert.Single(LogText.ToString().Split('\n'), l => l.Contains("ждавшие сообщения не отправлены", StringComparison.Ordinal));
        Assert.Equal(2, JsonRead.Int(Record()["limit_wait"]!["tries"]));
        Assert.Single(HolderStart.Pending(Record()));
    }
}
