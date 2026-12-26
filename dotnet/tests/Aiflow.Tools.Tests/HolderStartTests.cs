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

    private const string LimitError = "You've hit your usage limit";

    // the holder of a closed session has ended at the usage limit, with a message of the user that it gave back
    private string AtLimit(double minutesAgo = 1, int tries = 1, Action<JsonObject>? change = null)
    {
        var sid = Closed();
        HostedSessions.Update(sid, r =>
        {
            r["status"] = HostedSessions.Failed;
            r["error"] = LimitError;
            r["limit_wait"] = new JsonObject { ["at"] = Time.Iso(DateTimeOffset.UtcNow.AddMinutes(-minutesAgo)), ["text"] = LimitError, ["tries"] = tries };
            HolderStart.SetPending(r, [new PendingMessage("m1", "one", "panel", "continue")]);
            change?.Invoke(r);
        });
        _agent.Opening = true; // a started holder leaves the record as the claim made it
        return sid;
    }

    [Fact]
    public void A_message_before_the_reset_of_the_limit_joins_the_waiting_one_and_starts_nothing()
    {
        var sid = AtLimit();

        Assert.Equal((sid, string.Empty), _cli.Send(sid, "two", "panel"));

        Assert.Empty(_agent.Turns);
        Assert.Equal([("one", "panel"), ("two", "panel")], Pending(sid));
        Assert.Equal((HostedSessions.Failed, LimitError), (JsonRead.AsString(Record(sid)["status"]), JsonRead.AsString(Record(sid)["error"])));

        // the user can take it back
        var id = HolderStart.Pending(Record(sid))[1].Id;
        Assert.Equal("two", _cli.Unsend(sid, id).Text);
        Assert.Equal([("one", "panel")], Pending(sid));
    }

    [Fact]
    public void After_a_turn_of_the_queue_the_next_message_of_the_user_waits_too()
    {
        var sid = AtLimit(change: r => HolderStart.SetPending(r, []));
        _cli.Send(sid, "two", "panel");
        Assert.Empty(_agent.Turns);
        Assert.Equal([("two", "panel")], Pending(sid));
    }

    [Theory]
    [InlineData("continue")]
    [InlineData("queue")]
    [InlineData("late")]
    public void A_continue_the_queue_and_a_message_after_the_reset_take_the_waiting_messages_along(string by)
    {
        var sid = AtLimit(by == "late" ? 40 : 1);

        var result = by switch
        {
            "continue" => _cli.Continue(sid),
            "queue" => _cli.Resume(sid, "go on", new LaunchSpec()),
            _ => _cli.Send(sid, "two", "panel"),
        };

        Assert.Equal((sid, string.Empty), result);
        Assert.Equal(by switch { "continue" => "one", "queue" => "one\n\ngo on", _ => "one\n\ntwo" }, JsonRead.AsString(Assert.Single(_agent.Turns)["prompt"]));
        // the attempt counts; without its result the next one is due after the usual pause
        var record = Record(sid);
        Assert.Equal(2, JsonRead.Int(record["limit_wait"]!["tries"]));
        Assert.False(HolderStart.AtLimit(record));
        Assert.InRange(HolderStart.SendAt(record)!.Value - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(31), TimeSpan.FromMinutes(33));
        Assert.Equal("continue", HolderStart.Pending(record)[0].Note);
    }

    [Fact]
    public void Another_model_makes_the_waiting_messages_due_at_once()
    {
        var sid = AtLimit(tries: HolderStart.LimitTries);

        Assert.True(_cli.Model(sid, "opencode/other", string.Empty, "why").Ok);

        Assert.Empty(_agent.Turns);
        Assert.True(HolderStart.SendAt(Record(sid)) <= DateTimeOffset.UtcNow);
        Assert.False(HolderStart.GaveUp(Record(sid)));
        _cli.Continue(sid);
        var turn = Assert.Single(_agent.Turns);
        Assert.Equal(("one", "opencode/other"), (JsonRead.AsString(turn["prompt"]), JsonRead.AsString(turn["launch"]!["model"])));
        Assert.Equal(1, JsonRead.Int(Record(sid)["limit_wait"]!["tries"]));
    }

    [Fact]
    public void A_stop_ends_the_wait_and_the_next_message_starts_a_holder()
    {
        var sid = AtLimit();

        Assert.True(_cli.Stop(sid));

        Assert.Empty(Pending(sid));
        Assert.Null(Record(sid)["limit_wait"]);
        _cli.Send(sid, "two", "panel");
        Assert.Equal("two", JsonRead.AsString(Assert.Single(_agent.Turns)["prompt"]));
    }

    [Fact]
    public void The_time_of_sending_is_the_told_reset_then_the_one_in_the_words_then_the_usual_pause()
    {
        DateTimeOffset? At(string text, long? reset = null) => HolderStart.SendAt(new JsonObject
        {
            ["root"] = _root,
            ["limit_wait"] = new JsonObject { ["at"] = "2026-03-01T10:00:00Z", ["text"] = text, ["resets_at"] = reset, ["tries"] = 1 },
        });
        var said = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
        const string words = "limit reached, resets 1:50pm (UTC)";

        Assert.Equal(said.AddHours(5).AddMinutes(2), At(words, said.AddHours(5).ToUnixTimeSeconds()));
        Assert.Equal(said.AddMinutes(232), At(words));
        Assert.Equal(said.AddMinutes(232), At(words, said.AddHours(-1).ToUnixTimeSeconds())); // an old reset is not this one
        Assert.Equal(said.AddMinutes(232), At(words, long.MaxValue));
        Assert.Equal(said.AddMinutes(32), At(LimitError));

        Directory.CreateDirectory(Path.Combine(_root, ".aiflow"));
        File.WriteAllText(Path.Combine(_root, ".aiflow", "config.json"), """{ "rate_limit_pause_minutes": 90 }""");
        Assert.Equal(said.AddMinutes(92), At(LimitError));
        Assert.Null(HolderStart.SendAt([]));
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

    // a closed session in a working copy of the task "t1" that was removed since; git answers from `failing`
    private (string Sid, string Folder, List<string> Git, HolderCli Cli) Removed(params string[] failing)
    {
        var folder = Path.Combine(_root, ".claude", "worktrees", "t1");
        var sid = Closed();
        HostedSessions.Update(sid, r => r["cwd"] = folder);
        var git = new List<string>();
        var seams = _agent.Seams with
        {
            Run = (argv, _, _, _) =>
            {
                var command = string.Join(' ', argv.Skip(3));
                git.Add(command);
                var failed = failing.Any(f => command.StartsWith(f, StringComparison.Ordinal));
                if (!failed && command.StartsWith("worktree add", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(folder);
                }

                return new ProcessResult([.. argv], failed ? 1 : 0, string.Empty, failed ? "fatal: no luck" : string.Empty);
            },
        };
        return (sid, folder, git, new OpencodeCli(_root, seams));
    }

    [Fact]
    public void A_message_restores_the_removed_working_copy_on_the_branch_of_the_task()
    {
        var (sid, folder, git, cli) = Removed();

        Assert.Equal((sid, string.Empty), cli.Send(sid, "more", "panel"));

        Assert.Contains($"worktree add {folder} ai/t1", git);
        Assert.Equal(folder, JsonRead.AsString(Assert.Single(_agent.Turns)["launch"]!["cwd"]));
    }

    [Theory]
    [InlineData("rev-parse --verify --quiet refs/heads/")] // the task has no branch
    [InlineData("worktree add {0} ai/t1")] // it is checked out elsewhere
    public void A_working_copy_without_its_branch_is_made_as_for_a_new_task(string failing)
    {
        var folder = Path.Combine(_root, ".claude", "worktrees", "t1");
        var (sid, _, git, cli) = Removed(string.Format(CultureInfo.InvariantCulture, failing, folder));

        Assert.Equal((sid, string.Empty), cli.Continue(sid));

        Assert.Contains(git, c => c.StartsWith($"worktree add --detach {folder}", StringComparison.Ordinal));
        // the stale registration of a folder removed by hand goes first, with or without the branch
        Assert.InRange(git.IndexOf($"worktree remove --force {folder}"), 0,
            git.FindIndex(c => c.StartsWith("worktree add", StringComparison.Ordinal)) - 1);
        Assert.Equal(folder, JsonRead.AsString(Assert.Single(_agent.Turns)["launch"]!["cwd"]));
    }

    [Fact]
    public void A_working_copy_that_git_cannot_make_is_told_and_nothing_starts()
    {
        var (sid, _, _, cli) = Removed("worktree add");

        var (none, error) = cli.Send(sid, "more", "panel");

        Assert.Null(none);
        Assert.Contains("fatal: no luck", error, StringComparison.Ordinal);
        Assert.Empty(_agent.Turns);
        Assert.Empty(Pending(sid));
    }

    [Fact]
    public void Another_missing_folder_is_named_and_not_replaced()
    {
        var (sid, _, git, cli) = Removed();
        var folder = Path.Combine(_env.Dir, "gone");
        HostedSessions.Update(sid, r => r["cwd"] = folder);

        var (none, error) = cli.Send(sid, "more", "panel");

        Assert.Null(none);
        Assert.Contains(folder, error, StringComparison.Ordinal);
        Assert.Empty(git);
        Assert.Empty(_agent.Turns);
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

    [Fact]
    public void A_turn_of_agent_host_does_not_start_without_its_folder()
    {
        var spawned = 0;
        var cli = new TurnCli(_root, _ => spawned++);
        var sid = cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" }).Sid!;
        var folder = Path.Combine(_env.Dir, "gone");
        HostedSessions.Update(sid, r => r["cwd"] = folder);

        var (none, error) = cli.Resume(sid, "more", new LaunchSpec());

        Assert.Null(none);
        Assert.Contains(folder, error, StringComparison.Ordinal);
        Assert.Equal(1, spawned);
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

    // a session with the turn 1, whose answer the user stopped; the holders that start from now on do not come up
    private string Stopped(string? reference = "msg_1", params JsonObject[] log)
    {
        _agent.Opening = false;
        var sid = Closed();
        _agent.Channel.Clear();
        _agent.Opening = true;
        File.WriteAllText(HostedSessions.EventLog(sid), string.Concat(log.Select(l => AiflowJson.Line(l) + "\n")));
        HostedSessions.Update(sid, r => r["edit"] = new JsonObject { ["turn"] = Math.Max(1, log.Max(l => JsonRead.Int(l["turn"])) ?? 1), ["ref"] = reference });
        return sid;
    }

    private static JsonObject Tool(long turn, string name, params string[] paths) => new()
    {
        ["v"] = 1,
        ["turn"] = turn,
        ["kind"] = "tool",
        ["name"] = name,
        ["diff"] = new JsonArray([.. paths.Select(p => (JsonNode?)new JsonObject { ["path"] = p, ["added"] = 1, ["removed"] = 0 })]),
    };

    private static JsonObject TurnStart(long turn, long? replaces = null, bool rewound = false)
    {
        var start = new JsonObject { ["v"] = 1, ["turn"] = turn, ["kind"] = "turn_start" };
        if (replaces is not null)
        {
            start["replaces"] = replaces;
            start["rewound"] = rewound;
        }

        return start;
    }

    private static PendingMessage Edited(string sid) => HolderStart.Pending(Record(sid)).Single(m => m.Edits is not null);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_edited_message_starts_a_holder_that_rewinds_the_conversation(bool live)
    {
        _agent.KeepHolder = live;
        var sid = Stopped();

        Assert.Equal((sid, string.Empty), _cli.Edit(sid, 1, "new"));

        Assert.Equal(live ? ["close"] : [], _agent.Channel.Select(c => JsonRead.Str(c["cmd"])));
        Assert.All(_agent.Channel, c => Assert.True(JsonRead.Truthy(c["if_idle"])));
        Assert.Single(_agent.Turns);
        var message = Assert.Single(HolderStart.Pending(Record(sid)));
        Assert.Equal(("new", "panel", new MessageEdit(1, "msg_1")), (message.Text, message.Source, message.Edits));
        Assert.Equal(HostedSessions.Running, JsonRead.AsString(Record(sid)["status"]));
    }

    [Fact]
    public void A_message_that_joins_the_start_of_an_edit_keeps_its_note_and_its_turn()
    {
        var sid = Stopped("msg_1", TurnStart(1), Tool(1, "edit", "src/a.cs"));
        _cli.Edit(sid, 1, "new");
        var before = Edited(sid);
        Assert.NotNull(before.Note);

        _cli.Send(sid, "more", "panel");

        Assert.Equal([("new", "panel"), ("more", "panel")], Pending(sid));
        Assert.Equal(before, Edited(sid));
    }

    [Fact]
    public void An_edit_without_a_holder_and_without_a_rewind_is_a_correction_in_the_next_start()
    {
        var sid = Stopped(null, TurnStart(1), Tool(1, "edit", "src/a.cs"));

        Assert.Equal((sid, string.Empty), _cli.Edit(sid, 1, "new"));

        // the agent still knows the turn: it needs no list of files, and the holder adds the note of a correction
        var message = Edited(sid);
        Assert.Equal((null, new MessageEdit(1, null)), (message.Note, message.Edits));
    }

    [Fact]
    public void A_correction_goes_to_the_live_holder_without_a_restart()
    {
        _agent.KeepHolder = true;
        var sid = Stopped(null);

        Assert.Equal((sid, string.Empty), _cli.Edit(sid, 1, "new"));

        var command = Assert.Single(_agent.Channel);
        Assert.Equal(("send", "new", "panel", 1L), (JsonRead.Str(command["cmd"]), JsonRead.Str(command["text"]),
            JsonRead.Str(command["source"]), JsonRead.Int(command["edits"]!["turn"])));
        Assert.Empty(Pending(sid));
    }

    [Theory]
    [InlineData(HostedSessions.Running)]
    [InlineData(HostedSessions.Waiting)]
    [InlineData("old turn")]
    [InlineData("no edit")]
    public void An_edit_of_a_working_session_or_of_an_older_turn_is_refused(string state)
    {
        var sid = Stopped();
        HostedSessions.Update(sid, r =>
        {
            if (state == "no edit")
            {
                r["edit"] = null;
            }
            else if (state != "old turn")
            {
                r["status"] = state;
            }
        });
        var before = File.ReadAllText(HostedSessions.RecordPath(sid));

        var (none, error) = _cli.Edit(sid, state == "old turn" ? 2 : 1, "new");

        Assert.Null(none);
        Assert.NotEmpty(error);
        Assert.Empty(_agent.Turns);
        Assert.Equal(before, File.ReadAllText(HostedSessions.RecordPath(sid)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_turn_that_begins_while_the_holder_closes_wins_over_the_edit(bool ended)
    {
        _agent.KeepHolder = true;
        var sid = Stopped();
        var seams = _agent.Seams with
        {
            Channel = (record, command) =>
            {
                var reply = _agent.Seams.Channel!(record, command);
                if (ended)
                {
                    HostedSessions.Update(sid, r => r["edit"] = null); // its turn is over already
                }
                else
                {
                    Assert.Equal((sid, string.Empty), _cli.Send(sid, "from the queue", "queue"));
                }

                return reply;
            },
        };

        var (none, error) = new OpencodeCli(_root, seams).Edit(sid, 1, "new");

        Assert.Null(none);
        Assert.NotEmpty(error);
        Assert.Equal(ended ? [] : [("from the queue", "queue")], Pending(sid));
        Assert.Equal(ended ? 0 : 1, _agent.Turns.Count);
    }

    [Fact]
    public void An_edit_whose_start_failed_can_be_sent_again_and_is_there_once()
    {
        var sid = Stopped();
        _agent.FailSpawn = true;
        Assert.Null(_cli.Edit(sid, 1, "new").Sid);
        Assert.Empty(Pending(sid));

        _agent.FailSpawn = false;
        Assert.Equal((sid, string.Empty), _cli.Edit(sid, 1, "newer"));
        _agent.Die(Pid(sid), 1, "no agent"); // before the agent has taken the message
        Assert.Equal([("newer", "panel")], Pending(sid));

        Assert.Equal((sid, string.Empty), _cli.Edit(sid, 1, "newest"));
        Assert.Equal([("newest", "panel")], Pending(sid));
    }

    [Theory]
    [InlineData("msg_1", "panel")]
    [InlineData("msg_1", "queue")]
    [InlineData(null, "panel")]
    public void An_edit_never_goes_after_a_message_whose_start_has_failed(string? reference, string source)
    {
        var sid = Stopped(reference);
        _cli.Send(sid, "in between", source);
        _agent.Die(Pid(sid), 1, "no agent"); // before the agent has taken the message
        Assert.NotNull(HolderStart.Edit(Record(sid)));
        _agent.Turns.Clear();
        var before = File.ReadAllText(HostedSessions.RecordPath(sid));

        var (none, error) = _cli.Edit(sid, 1, "new");

        Assert.Null(none);
        Assert.NotEmpty(error);
        Assert.Empty(_agent.Turns);
        Assert.Equal(before, File.ReadAllText(HostedSessions.RecordPath(sid)));

        // without that message the turn is the last one again
        HostedSessions.Update(sid, r => HolderStart.SetPending(r, []));
        Assert.Equal((sid, string.Empty), _cli.Edit(sid, 1, "new"));
        Assert.Equal([("new", "panel")], Pending(sid));
    }

    [Fact]
    public void What_a_killed_holder_left_in_its_queue_counts_too()
    {
        var sid = Stopped();
        void Queue(PendingMessage message) => HostedSessions.Update(sid, r =>
        {
            HolderStart.SetPending(r, [message]);
            r["queued"] = r["pending"]!.DeepClone();
            HolderStart.SetPending(r, []);
        });

        Queue(new PendingMessage("m1", "in between", "panel"));
        Assert.Null(_cli.Edit(sid, 1, "new").Sid);
        Assert.Empty(_agent.Turns);

        Queue(new PendingMessage("m2", "newer", "panel", Edits: new MessageEdit(1, null)));
        Assert.Equal(sid, _cli.Edit(sid, 1, "newest").Sid);
        Assert.Empty((JsonArray)Record(sid)["queued"]!);
        Assert.Equal([("newest", "panel")], Pending(sid));
    }

    [Fact]
    public void A_message_that_is_left_behind_while_the_holder_closes_wins_over_the_edit()
    {
        _agent.KeepHolder = true;
        var sid = Stopped();
        var seams = _agent.Seams with
        {
            Channel = (record, command) =>
            {
                var reply = _agent.Seams.Channel!(record, command);
                HostedSessions.Update(sid, r => HolderStart.SetPending(r, [new PendingMessage("m1", "in between", "queue")]));
                return reply;
            },
        };

        Assert.Null(new OpencodeCli(_root, seams).Edit(sid, 1, "new").Sid);

        Assert.Equal([("in between", "queue")], Pending(sid));
        Assert.Empty(_agent.Turns);
    }

    private string? NoteOf(params JsonObject[] log)
    {
        var sid = Stopped("msg_1", log);
        Assert.Equal((sid, string.Empty), _cli.Edit(sid, log.Max(l => JsonRead.Int(l["turn"]))!.Value, "new"));
        return Edited(sid).Note;
    }

    private static IEnumerable<string> Listed(string? note) => (note ?? string.Empty).Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal));

    [Fact]
    public void The_note_of_a_rewind_names_the_files_of_the_forgotten_turn()
    {
        var note = NoteOf(TurnStart(1), Tool(1, "edit", "kept.cs"),
            TurnStart(2), Tool(2, "edit", "a.cs", "b.cs"), Tool(2, "write", "a.cs"), Tool(2, "read"));

        Assert.StartsWith("[aiflow] ", note, StringComparison.Ordinal);
        Assert.Equal(["- a.cs", "- b.cs"], Listed(note));
        Assert.DoesNotContain("commands", note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_note_of_a_rewind_also_has_the_files_of_the_versions_that_were_forgotten_before()
    {
        // 2 is a correction of 1, so the agent still knows 1; 3 took the place of 2, and 4 the place of 3
        var note = NoteOf(TurnStart(1), Tool(1, "edit", "a.cs"),
            TurnStart(2, replaces: 1), Tool(2, "edit", "b.cs"),
            TurnStart(3, replaces: 2, rewound: true), Tool(3, "edit", "c.cs"),
            TurnStart(4, replaces: 3, rewound: true), Tool(4, "edit", "d.cs"));

        Assert.Equal(["- b.cs", "- c.cs", "- d.cs"], Listed(note));
        Assert.Contains("replaces the user's previous message", note, StringComparison.Ordinal);
    }

    [Fact]
    public void The_note_names_the_message_before_only_when_a_correction_is_forgotten()
    {
        var note = NoteOf(TurnStart(1), TurnStart(2, replaces: 1));
        Assert.Contains("replaces the user's previous message", note, StringComparison.Ordinal);
        Assert.DoesNotContain("on disk", note, StringComparison.Ordinal);

        Assert.Null(NoteOf(TurnStart(1), TurnStart(2, replaces: 1, rewound: true)));
    }

    [Fact]
    public void The_note_of_a_rewind_names_thirty_files_and_counts_the_rest()
    {
        var note = NoteOf(TurnStart(1), Tool(1, "apply_patch", [.. Enumerable.Range(1, 33).Select(i => $"f{i}.cs")]));

        Assert.Equal([.. Enumerable.Range(1, 30).Select(i => $"- f{i}.cs"), "- and 3 more"], Listed(note));
    }

    [Fact]
    public void The_note_of_a_rewind_tells_of_commands_and_is_missing_when_nothing_could_change()
    {
        var note = NoteOf(TurnStart(1), Tool(1, "Bash"));
        Assert.Contains("commands", note, StringComparison.Ordinal);
        Assert.Empty(Listed(note));

        Assert.Null(NoteOf(TurnStart(1), Tool(1, "read")));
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
