using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>The start of a session holder: one holder for all messages, the kept messages, and a busy record.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class HolderStartTests : IDisposable
{
    private readonly TempEnv _env = new();
    private readonly string _root;
    private FakeAgentCli _agent;
    private HolderCli _cli;

    public HolderStartTests()
    {
        _root = Path.Combine(_env.Dir, "repo");
        Directory.CreateDirectory(_root);
        Opencode.ForgetMajors();
        _agent = new FakeAgentCli(CliCatalog.Opencode, _root);
        _cli = (HolderCli)_agent.Cli;
    }

    // the first line of a test that keeps a record busy: its calls give up soon
    private void WaitShortly()
    {
        _agent = new FakeAgentCli(CliCatalog.Opencode, _root, lockWait: FakeAgentCli.ShortLockWait);
        _cli = (HolderCli)_agent.Cli;
    }

    public void Dispose()
    {
        Opencode.ForgetMajors();
        _env.Dispose();
    }

    private static JsonObject Record(string sid) => HostedSessions.Read(sid)!;

    private static List<(string, string)> Pending(string sid) => [.. HolderStart.Pending(Record(sid)).Select(m => (m.Text, m.Source))];

    // a session whose holder is starting: the agent has not opened yet
    private string Opening(string prompt = "one")
    {
        _agent.Opening = true;
        var (sid, error) = _cli.Launch(new LaunchSpec { Name = "x", Prompt = prompt });
        Assert.Equal(string.Empty, error);
        return sid!;
    }

    // a session whose holder has closed after a turn
    private string Closed()
    {
        var sid = _cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" }).Sid!;
        _agent.Turns.Clear();
        return sid;
    }

    [Fact]
    public void The_fake_keeps_every_call_of_parallel_threads()
    {
        const int calls = 5000;
        Parallel.For(0, calls, i =>
        {
            _agent.Seams.Run(["tool", $"{i}"], _root, 1, null);
            _agent.Seams.Log($"{i}");
            _agent.Seams.Kill(i);
            _agent.Seams.Alive(i);
        });

        var all = Enumerable.Range(0, calls).ToList();
        Assert.Equal(all, _agent.Commands.Select(c => int.Parse(c[1], CultureInfo.InvariantCulture)).Order());
        Assert.Equal(all, _agent.Log.Select(l => int.Parse(l, CultureInfo.InvariantCulture)).Order());
        Assert.Equal(all, _agent.Killed.Select(p => (int)p).Order());
    }

    [Fact]
    public void Messages_during_a_start_join_it_and_start_no_second_holder()
    {
        var sid = Opening();

        Assert.Equal((sid, string.Empty), _cli.Send(sid, "two", "panel"));
        Assert.Equal((sid, string.Empty), _cli.Resume(sid, "three", new LaunchSpec()));

        Assert.Single(_agent.Turns);
        Assert.Empty(_agent.Channel);
        Assert.Equal([("one", "queue"), ("two", "panel"), ("three", "queue")], Pending(sid));
        Assert.Equal(HostedSessions.Running, JsonRead.AsString(Record(sid)["status"]));

        _agent.Finish(sid);
        Assert.Contains(HostedSessions.Events(sid), e => JsonRead.AsString(e["text"]) == "one\n\ntwo\n\nthree");
        Assert.Empty(Pending(sid));
    }

    [Fact]
    public void A_continue_during_a_start_succeeds_or_says_that_a_turn_runs()
    {
        var sid = Opening();
        Assert.Null(_cli.Continue(sid).Sid);
        Assert.Equal((sid, string.Empty), _cli.Continue(sid, refuseRunning: false));
        Assert.Single(_agent.Turns);

        // a start without a turn: a message during it makes the session a running one
        _cli.Stop(sid);
        Assert.Equal((sid, string.Empty), _cli.Continue(sid));
        Assert.Equal((sid, string.Empty), _cli.Continue(sid));
        Assert.Equal(2, _agent.Turns.Count);
        Assert.Equal(HostedSessions.Idle, JsonRead.AsString(Record(sid)["status"]));
        _cli.Send(sid, "more", "panel");
        Assert.Equal(2, _agent.Turns.Count);
        Assert.Equal(HostedSessions.Running, JsonRead.AsString(Record(sid)["status"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_start_that_died_or_is_too_old_gives_way_to_a_new_one_with_its_messages(bool died)
    {
        var sid = Opening();
        var first = JsonRead.Str(Record(sid)["starting"]!["id"]);
        if (died)
        {
            _agent.Live.Clear();
        }
        else
        {
            HostedSessions.Update(sid, r => r["starting"]!["at"] = Time.Iso(DateTimeOffset.UtcNow.AddMinutes(-16)));
        }

        Assert.Equal((sid, string.Empty), _cli.Send(sid, "two", "panel"));

        Assert.Equal(2, _agent.Turns.Count);
        Assert.Equal([("one", "queue"), ("two", "panel")], Pending(sid));
        Assert.NotEqual(first, JsonRead.Str(Record(sid)["starting"]!["id"]));
        Assert.Contains(JsonRead.Str(Record(sid)["starting"]!["id"]), ((JsonArray)_agent.Turns[^1]["argv"]!).Select(a => JsonRead.Str(a)));
    }

    [Fact]
    public void A_start_whose_process_never_came_is_a_crashed_session_that_keeps_its_message()
    {
        var sid = Opening();
        HostedSessions.Update(sid, r =>
        {
            r["pid"] = null; // aiflow ended between the claim and the process
            r["starting"]!["pid"] = 999_999;
        });

        Assert.Equal("blocked", JsonRead.AsString(_cli.Sessions()[sid]["state"]));
        Assert.Equal(HostedSessions.Failed, JsonRead.AsString(Record(sid)["status"]));
        Assert.Equal([("one", "queue")], Pending(sid));
        Assert.Null(Record(sid)["starting"]);
    }

    [Fact]
    public void A_failed_spawn_takes_back_only_its_own_message()
    {
        var sid = Closed();
        _agent.FailSpawn = true;
        _agent.Spawning = s => Assert.Equal((s, string.Empty), _cli.Send(s, "of another sender", "panel"));

        var (none, error) = _cli.Send(sid, "mine", "queue");

        Assert.Null(none);
        Assert.NotEmpty(error);
        var record = Record(sid);
        Assert.Equal((HostedSessions.Failed, error), (JsonRead.AsString(record["status"]), JsonRead.AsString(record["error"])));
        Assert.Null(record["starting"]);
        Assert.Equal([("of another sender", "panel")], Pending(sid));

        // the next start delivers it
        (_agent.FailSpawn, _agent.Spawning) = (false, null);
        Assert.Equal((sid, string.Empty), _cli.Continue(sid));
        Assert.Equal("of another sender", JsonRead.AsString(Assert.Single(_agent.Turns)["prompt"]));
        Assert.Empty(Pending(sid));
    }

    [Fact]
    public void A_start_sends_the_older_unsent_message_first_also_one_of_an_older_aiflow()
    {
        var sid = Closed();
        HostedSessions.Update(sid, r =>
        {
            r.Remove("pending");
            r["pending_prompt"] = "old";
            r["pending_source"] = "panel";
        });

        _cli.Send(sid, "new", "queue");

        Assert.Equal("old\n\nnew", JsonRead.AsString(Assert.Single(_agent.Turns)["prompt"]));
        Assert.Empty(Pending(sid));
    }

    [Fact]
    public void A_stop_drops_the_start_and_its_messages()
    {
        var sid = Opening();
        var pid = Assert.Single(_agent.Live);

        Assert.True(_cli.Stop(sid));

        Assert.Equal([pid], _agent.Killed);
        Assert.Null(Record(sid)["starting"]);
        Assert.Empty(Pending(sid));
        Assert.Equal(HostedSessions.Stopped, JsonRead.AsString(Record(sid)["status"]));
    }

    [Fact]
    public void A_process_that_comes_after_a_stop_is_killed()
    {
        var sid = Closed();
        _agent.Opening = true;
        _agent.Spawning = s => _cli.Stop(s);

        var (none, error) = _cli.Send(sid, "go", "queue");

        Assert.Null(none);
        Assert.NotEmpty(error);
        Assert.Single(_agent.Killed);
        Assert.Empty(_agent.Live);
        Assert.Equal(HostedSessions.Stopped, JsonRead.AsString(Record(sid)["status"]));
        Assert.Empty(Pending(sid));
    }

    [Fact]
    public void The_channel_is_called_without_the_lock_of_the_record()
    {
        _agent.KeepHolder = true;
        var sid = Closed();
        var free = false;
        var seams = new HostedSeams
        {
            Alive = _agent.Seams.Alive,
            Channel = (_, _) =>
            {
                var gate = new FileLock(HostedSessions.RecordPath(sid) + ".lock");
                free = gate.Acquire();
                gate.Release();
                return new JsonObject { ["ok"] = true };
            },
        };

        Assert.Equal((sid, string.Empty), new OpencodeCli(_root, seams).Send(sid, "more", "panel"));

        Assert.True(free);
        Assert.Empty(Pending(sid));
    }

    [Fact]
    public async Task A_busy_record_stays_as_it_is_and_every_caller_says_so()
    {
        WaitShortly();
        var sid = Closed();
        HostedSessions.Update(sid, r => r["compact"] = true);
        var custom = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root, custom: FakeAgentCli.MyCli, lockWait: FakeAgentCli.ShortLockWait);
        var other = custom.Cli.Launch(new LaunchSpec { Name = "y", Prompt = "go" }).Sid!;
        var crashed = Closed();
        HostedSessions.Update(crashed, r =>
        {
            r["status"] = HostedSessions.Running;
            r["pid"] = 999_999;
        });
        string[] sids = [sid, other, crashed];
        var locks = sids.Select(s => new FileLock(HostedSessions.RecordPath(s) + ".lock")).ToList();
        Assert.All(locks, l => Assert.True(l.Acquire()));
        var before = sids.Select(s => File.ReadAllText(HostedSessions.RecordPath(s))).ToList();
        _agent.Turns.Clear();
        custom.Turns.Clear();

        // the session map does not wait: the next pass looks again
        Assert.Equal("working", JsonRead.AsString(_cli.Sessions()[crashed]["state"]));

        // each waits for its time limit: at once
        var spec = new LaunchSpec { Model = "opencode/other" };
        var results = await Task.WhenAll(
            Task.Run(() => _cli.Send(sid, "more", "panel").Output),
            Task.Run(() => _cli.Resume(sid, "more", spec).Output),
            Task.Run(() => _cli.Continue(sid).Output),
            Task.Run(() => JsonRead.Str(_cli.Window(sid, 100_000).Error)),
            Task.Run(() => custom.Cli.Resume(other, "more", spec).Output),
            Task.Run(() => _cli.Stop(sid) ? "stopped" : "busy"),
            Task.Run(() => custom.Cli.Stop(other) ? "stopped" : "busy"));

        Assert.All(results, r => Assert.Matches("занята|busy", r));
        Assert.Equal(before, sids.Select(s => File.ReadAllText(HostedSessions.RecordPath(s))));
        Assert.Empty(_agent.Turns);
        Assert.Empty(custom.Turns);
        locks.ForEach(l => l.Release());
        Assert.Equal("blocked", JsonRead.AsString(_cli.Sessions()[crashed]["state"]));
    }

    [Fact]
    public void A_record_that_is_busy_only_after_the_spawn_does_not_fail_the_start()
    {
        WaitShortly();
        var sid = Closed();
        _agent.Opening = true;
        var gate = new FileLock(HostedSessions.RecordPath(sid) + ".lock");
        _agent.Spawning = _ => Assert.True(gate.Acquire());

        Assert.Equal((sid, string.Empty), _cli.Send(sid, "go", "queue"));

        gate.Release();
        Assert.Equal([("go", "queue")], Pending(sid));
        // the claim still belongs to this process: a message joins the start
        _agent.Spawning = null;
        Assert.Equal((sid, string.Empty), _cli.Send(sid, "more", "queue"));
        Assert.Single(_agent.Turns);
    }

    [Fact]
    public void A_turn_of_agent_host_does_not_start_when_the_record_is_busy()
    {
        var spawned = 0;
        var cli = new TurnCli(_root, _ => spawned++);
        var sid = cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" }).Sid!;
        var gate = new FileLock(HostedSessions.RecordPath(sid) + ".lock");
        var before = string.Empty;
        cli.Preparing = () => // the resume has changed the record already, the turn has not
        {
            Assert.True(gate.Acquire());
            before = File.ReadAllText(HostedSessions.RecordPath(sid));
        };

        var (none, error) = cli.Resume(sid, "more", new LaunchSpec());

        Assert.Null(none);
        Assert.Matches("занята|busy", error);
        Assert.Equal(before, File.ReadAllText(HostedSessions.RecordPath(sid)));
        Assert.Equal(1, spawned);
        gate.Release();
    }

    [Fact]
    public void A_turn_of_agent_host_that_started_succeeds_with_a_busy_record_and_writes_its_pid_later()
    {
        FileLock? gate = null;
        var cli = new TurnCli(_root, s =>
        {
            if (gate is not null)
            {
                Assert.True(gate.Acquire());
            }
        });
        var sid = cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" }).Sid!;
        gate = new FileLock(HostedSessions.RecordPath(sid) + ".lock");

        Assert.Equal((sid, string.Empty), cli.Resume(sid, "more", new LaunchSpec()));

        Assert.Null(Record(sid)["pid"]);
        Assert.Equal("working", JsonRead.AsString(cli.Sessions()[sid]["state"]));
        gate.Release();

        long? pid = null;
        var final = HostedTurn.Run(sid, exec: (_, _, _, stdin, _, _) =>
        {
            Assert.Equal("more", stdin);
            pid = JsonRead.Int(Record(sid)["pid"]);
            return 0;
        });
        Assert.Equal(Environment.ProcessId, pid);
        Assert.Equal(HostedSessions.Idle, JsonRead.AsString(final!["status"]));
    }

    // a CLI whose turns run in agent-host; Preparing runs in a turn before its change of the record
    private sealed class TurnCli(string root, Action<string> spawning) : HostedCli(root, new HostedSeams
    {
        Aiflow = () => ["aiflow"],
        Spawn = (cmd, _, _) =>
        {
            spawning(cmd[^1]);
            return 999_999;
        },
        Alive = _ => false,
        PanelRegistry = Path.Combine(root, "panel-attaches-test.json"),
        LockWaitSeconds = FakeAgentCli.ShortLockWait,
    })
    {
        public Action? Preparing { get; set; }

        public override string Tool => FakeAgentCli.MyCli.Id;

        public override IReadOnlyList<string> TurnArgs(JsonObject record, string prompt) => ["-"];

        public override IReadOnlyList<string>? InteractiveArgs(JsonObject record) => null;

        protected override IReadOnlyList<string>? Program() => ["mycli"];

        protected override string Instructions(LaunchSpec spec, string sid) => string.Empty;

        protected override string? NewThread() => "abc123";

        protected override void Prepare(JsonObject record) => Preparing?.Invoke();
    }

    [Fact]
    public void A_turn_of_agent_host_goes_on_while_the_record_is_busy_and_writes_its_end_later()
    {
        var custom = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root, runTurns: false, custom: FakeAgentCli.MyCli);
        var sid = custom.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" }).Sid!;
        var gate = new FileLock(HostedSessions.RecordPath(sid) + ".lock");
        Assert.True(gate.Acquire());

        var final = HostedTurn.Run(sid, exec: (_, _, _, _, line, _) =>
        {
            line("session: abc123"); // the thread id cannot be written now
            _ = Task.Run(async () =>
            {
                await Task.Delay(700);
                gate.Release();
            });
            return 0;
        }, waitSeconds: 0, endWaitSeconds: 20);

        Assert.Equal((HostedSessions.Idle, "abc123"), (JsonRead.AsString(final!["status"]), JsonRead.AsString(final["thread_id"])));
        Assert.Null(final["turn"]);
    }

    [Fact]
    public void An_end_of_a_turn_that_could_not_be_written_is_told()
    {
        var custom = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root, runTurns: false, custom: FakeAgentCli.MyCli);
        var sid = custom.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" }).Sid!;
        var gate = new FileLock(HostedSessions.RecordPath(sid) + ".lock");
        Assert.True(gate.Acquire());

        var log = new List<string>();
        Assert.Null(HostedTurn.Run(sid, exec: (_, _, _, _, _, _) => 0, waitSeconds: 0, endWaitSeconds: 0, log: log.Add));

        gate.Release();
        Assert.Contains(sid, Assert.Single(log));
    }

    private long Pid(string sid) => JsonRead.Int(Record(sid)["pid"])!.Value;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_holder_that_dies_before_it_is_up_fails_the_session_at_once_with_the_reason(bool withMessage)
    {
        var sid = withMessage ? Opening() : Closed();
        if (!withMessage)
        {
            _agent.Opening = true;
            _cli.Continue(sid);
        }

        _agent.Die(Pid(sid), 7, "first", "the file is locked");

        var record = Record(sid);
        Assert.Equal(HostedSessions.Failed, JsonRead.AsString(record["status"]));
        Assert.Contains("7", JsonRead.AsString(record["error"]));
        Assert.Contains("the file is locked", JsonRead.AsString(record["error"]));
        Assert.Null(record["starting"]);
        Assert.Equal(withMessage ? [("one", "queue")] : [], Pending(sid)); // for the next start
        Assert.Equal([_root], _agent.Crashed);
        Assert.Contains($"{sid}: the file is locked", _agent.Log);
    }

    [Fact]
    public void A_holder_that_dies_in_a_turn_fails_the_session_and_one_that_dies_idle_does_not()
    {
        _agent.KeepHolder = true;
        var idle = _cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" }).Sid!;
        _agent.Die(Pid(idle), 1);
        Assert.Equal(HostedSessions.Idle, JsonRead.AsString(Record(idle)["status"]));
        Assert.Null(Record(idle)["holder"]);
        Assert.Empty(_agent.Crashed);

        _agent.RunTurns = false;
        var busy = _cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" }).Sid!;
        _agent.Die(Pid(busy), 1, "panic");
        Assert.Equal(HostedSessions.Failed, JsonRead.AsString(Record(busy)["status"]));
        Assert.EndsWith("panic", JsonRead.AsString(Record(busy)["error"]));
        Assert.Equal([_root], _agent.Crashed);
    }

    [Fact]
    public void The_end_of_a_stopped_or_replaced_holder_changes_nothing()
    {
        var sid = Opening();
        var first = Pid(sid);
        _cli.Stop(sid);
        _agent.Die(first, -1);
        Assert.Equal(HostedSessions.Stopped, JsonRead.AsString(Record(sid)["status"]));

        _cli.Send(sid, "again", "panel");
        var before = File.ReadAllText(HostedSessions.RecordPath(sid));
        _agent.Die(first, 1, "late");
        Assert.Equal(before, File.ReadAllText(HostedSessions.RecordPath(sid)));
        Assert.Empty(_agent.Crashed);
    }

    [Fact]
    public void A_dead_process_is_left_to_its_starter_which_knows_the_reason()
    {
        var watched = true;
        var seams = _agent.Seams with { Watched = _ => watched };
        var sid = Opening();
        _agent.Live.Clear();

        Assert.Equal("working", JsonRead.AsString(new OpencodeCli(_root, seams).Sessions()[sid]["state"]));
        watched = false;
        Assert.Equal("blocked", JsonRead.AsString(new OpencodeCli(_root, seams).Sessions()[sid]["state"]));
    }

    [Fact]
    public void An_agent_host_that_dies_in_its_turn_fails_the_session()
    {
        var custom = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root, runTurns: false, custom: FakeAgentCli.MyCli);
        var sid = custom.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" }).Sid!;

        custom.Die(Pid(sid), 3, "no memory");

        Assert.Equal(HostedSessions.Failed, JsonRead.AsString(Record(sid)["status"]));
        Assert.EndsWith("no memory", JsonRead.AsString(Record(sid)["error"]));
    }
}
