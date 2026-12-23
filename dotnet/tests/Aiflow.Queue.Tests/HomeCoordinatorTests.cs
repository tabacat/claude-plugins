using System.Text.Json.Nodes;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Tests;

/// <summary>The aiflow coordinator in the home folder: one chat, the same one while it runs, resumed when it stopped.</summary>
public sealed class HomeCoordinatorTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("aiflow-home-coordinator-").FullName;

    private readonly FakeClaude _claude = new();

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void First_open_launches_a_plain_chat_and_writes_the_mark()
    {
        var (sid, started) = HomeCoordinator.Open(_home, new SessionClis([_claude]));

        Assert.True(started);
        var launch = Assert.Single(_claude.Launched);
        Assert.Equal((null, HomeCoordinator.Name, null, sid),
            (JsonRead.AsString(launch["agent"]), JsonRead.AsString(launch["name"]), JsonRead.AsString(launch["prompt"]), JsonRead.AsString(launch["sid"])));
        Assert.False(launch.ContainsKey("model"));
        Assert.Contains("aiflow-home", JsonRead.Str(launch["system"]));
        var mark = Mark();
        Assert.Equal((sid, FakeClaude.Uuid(1)), (JsonRead.AsString(mark["sid"]), JsonRead.AsString(mark["session_id"])));
    }

    [Fact]
    public void Running_chat_is_opened_again_without_a_launch()
    {
        var (sid, _) = HomeCoordinator.Open(_home, new SessionClis([_claude]));

        var again = HomeCoordinator.Open(_home, new SessionClis([_claude]));

        Assert.Equal((sid, false), again);
        Assert.Single(_claude.Launched);
        Assert.Empty(_claude.Resumed);
    }

    [Fact]
    public void Stopped_chat_is_resumed_with_its_conversation()
    {
        var (sid, _) = HomeCoordinator.Open(_home, new SessionClis([_claude]));
        _claude.Stop(sid);

        var (resumed, started) = HomeCoordinator.Open(_home, new SessionClis([_claude]));

        Assert.True(started);
        Assert.Equal(sid, resumed);
        var resume = Assert.Single(_claude.Resumed);
        Assert.Null(JsonRead.AsString(resume["prompt"]));
        Assert.Single(_claude.Launched);
        Assert.Equal(FakeClaude.Uuid(1), JsonRead.AsString(Mark()["session_id"]));
    }

    [Fact]
    public void Failed_resume_starts_a_new_chat()
    {
        var (sid, _) = HomeCoordinator.Open(_home, new SessionClis([_claude]));
        _claude.Stop(sid);
        _claude.FailResume = true;

        var (fresh, started) = HomeCoordinator.Open(_home, new SessionClis([_claude]));

        Assert.True(started);
        Assert.NotEqual(sid, fresh);
        Assert.Equal(2, _claude.Launched.Count);
        Assert.Equal(fresh, JsonRead.AsString(Mark()["sid"]));
    }

    [Fact]
    public void Fresh_starts_a_new_chat_instead_of_opening_or_resuming()
    {
        var clis = new SessionClis([_claude]);
        var (sid, _) = HomeCoordinator.Open(_home, clis);
        Assert.Throws<Coordinator.BusyError>(() => HomeCoordinator.Open(_home, clis, fresh: true));
        _claude.FinishTurn(sid);

        var (next, started) = HomeCoordinator.Open(_home, clis, fresh: true);

        Assert.True(started);
        Assert.NotEqual(sid, next);
        Assert.Equal([sid], _claude.Stopped);
        Assert.Equal(next, JsonRead.AsString(Mark()["sid"]));
        _claude.Stop(next);
        Assert.NotEqual(next, HomeCoordinator.Open(_home, clis, fresh: true).Sid); // also a stopped one is not resumed
        Assert.Empty(_claude.Resumed);
    }

    [Fact]
    public void A_new_chat_is_linked_to_the_one_that_the_user_has_written_to()
    {
        // the fake of Claude Code writes no record of its own: the panel chat of a holder has one
        _claude.Added = sid => HostedSessions.Write(new JsonObject
        {
            ["sid"] = sid,
            ["tool"] = "claude",
            ["runner"] = HolderCli.Runner,
            ["format"] = HolderEvents.Format,
            ["status"] = "idle",
        }, _home);
        var codex = new FakeCodex(_home, home: _home);
        var clis = new SessionClis([_claude, codex.Cli]);
        string? Previous(string sid) => JsonRead.AsString(HostedSessions.Read(sid, _home)!["previous"]);
        string Fresh()
        {
            var (sid, _) = HomeCoordinator.Open(_home, clis, fresh: true);
            _claude.FinishTurn(sid);
            return sid;
        }

        var (first, _) = HomeCoordinator.Open(_home, clis);
        _claude.FinishTurn(first);
        var second = Fresh();
        Assert.Null(Previous(second)); // nothing was said in the first one

        HostedSessions.Append(second, """{"kind":"user","id":"u1","text":"a task"}""", _home);
        Assert.Equal(second, Previous(Fresh()));
        var latest = Fresh();
        Assert.Equal(second, Previous(latest)); // presses in a row leave one link

        HostedSessions.Append(latest, """{"kind":"user","id":"u2","text":"another"}""", _home);
        AiflowJson.Write(Path.Combine(_home, "config.json"), new JsonObject { ["coordinator_tool"] = "codex" });
        var (changed, started) = HomeCoordinator.Open(_home, clis); // aiflow itself replaces the chat
        Assert.True(started);
        Assert.Equal(latest, Previous(changed));
    }

    [Fact]
    public void A_fresh_chat_that_does_not_start_leaves_the_old_one()
    {
        var clis = new SessionClis([_claude]);
        var (sid, _) = HomeCoordinator.Open(_home, clis);
        _claude.FinishTurn(sid);
        _claude.FailLaunch = true;

        Assert.ThrowsAny<AiflowError>(() => HomeCoordinator.Open(_home, clis, fresh: true));

        Assert.Empty(_claude.Stopped);
        Assert.Equal(sid, JsonRead.AsString(Mark()["sid"]));
    }

    [Fact]
    public void Failed_launch_is_an_error()
    {
        _claude.FailLaunch = true;

        Assert.Throws<AiflowError>(() => HomeCoordinator.Open(_home, new SessionClis([_claude])));
        Assert.False(File.Exists(Path.Combine(_home, HomeCoordinator.MarkFile)));
    }

    [Fact]
    public void Launch_refused_for_trust_is_a_not_trusted_error()
    {
        _claude.FailLaunch = true;
        _claude.LaunchOutput = "Workspace not trusted. Run `claude` in the folder once and accept the trust prompt, then retry.";

        Assert.Throws<HomeCoordinator.NotTrustedError>(() => HomeCoordinator.Open(_home, new SessionClis([_claude])));
        Assert.False(File.Exists(Path.Combine(_home, HomeCoordinator.MarkFile)));
    }

    [Fact]
    public void Other_launch_failure_is_not_a_trust_error()
    {
        _claude.FailLaunch = true;

        var e = Assert.ThrowsAny<AiflowError>(() => HomeCoordinator.Open(_home, new SessionClis([_claude])));

        Assert.IsNotType<HomeCoordinator.NotTrustedError>(e);
    }

    [Fact]
    public void Open_writes_the_skill_into_the_home_folder()
    {
        HomeCoordinator.Open(_home, new SessionClis([_claude]));

        var skill = Path.Combine(_home, ".claude", "skills", "aiflow-home", "SKILL.md");
        Assert.Equal(AppFiles.Text(AppFiles.HomeSkill), File.ReadAllText(skill));
    }

    [Fact]
    public void Coordinator_tool_of_the_defaults_runs_the_chat_on_codex_and_a_change_replaces_it()
    {
        AiflowJson.Write(Path.Combine(_home, "config.json"), new JsonObject { ["coordinator_tool"] = "codex" });
        var codex = new FakeCodex(_home, home: _home);
        var clis = new SessionClis([_claude, codex.Cli]);

        var (sid, started) = HomeCoordinator.Open(_home, clis);

        Assert.True(started);
        Assert.Equal("codex", HostedSessions.ToolOf(sid));
        Assert.Empty(_claude.Launched);
        var turn = Assert.Single(codex.Turns);
        Assert.Equal(_home, JsonRead.Str(turn["cwd"]));
        Assert.Contains("aiflow-home", JsonRead.Str(HostedSessions.Read(sid, _home)!["instructions"]));
        Assert.Equal((sid, sid), (JsonRead.AsString(Mark()["sid"]), JsonRead.AsString(Mark()["session_id"])));

        Assert.Equal((sid, false), HomeCoordinator.Open(_home, clis)); // its turn ended: the same chat
        codex.Cli.Stop(sid);
        var (resumed, again) = HomeCoordinator.Open(_home, clis);
        Assert.Equal((sid, true), (resumed, again)); // stopped: a new holder on its thread, without a message
        Assert.Single(codex.Turns, t => t["prompt"] is not null);
        Assert.Equal("thread-" + sid, JsonRead.AsString(HostedSessions.Read(sid, _home)!["thread_id"]));

        AiflowJson.Write(Path.Combine(_home, "config.json"), new JsonObject { ["coordinator_tool"] = "claude" });
        var (fresh, _) = HomeCoordinator.Open(_home, clis);
        Assert.NotEqual(sid, fresh);
        Assert.Single(_claude.Launched);
    }

    private JsonObject Mark() => (JsonObject)AiflowJson.Read(Path.Combine(_home, HomeCoordinator.MarkFile))!;
}
