using System.Collections;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Testing;

/// <summary>
/// Qwen Code, Antigravity CLI, opencode, Cursor CLI, Claude Code in a holder or a CLI the user added (<c>mycli</c>) for tests: a real hosted CLI
/// whose seams never start a program. The CLI "is installed" at a fake path; the start of <c>aiflow agent-host</c> runs
/// the turn at once in this process (<see cref="HostedTurn.Run"/>): the CLI the user added prints plain lines, one of
/// them with the session id when <see cref="PrintSession"/>. The sessions of the other CLIs run in a fake holder
/// instead: its start writes the unified event log of the turn and the record as the holder does.
/// The seams can be called from several threads: a coordinator stops its old chat while it starts the new one.
/// </summary>
public sealed class FakeAgentCli
{
    /// <summary>The entry of the CLI the user added that this fake runs by default.</summary>
    public static readonly CustomCli MyCli = new("custom-mycli", "MyCli", "mycli --model {model} --message-file {prompt}", null, true,
        "mycli --resume {session} --message-file {prompt}", @"session: ([0-9a-f]+)");

    /// <summary>The wait for a busy record in a test that keeps the record busy: the caller gives up soon.</summary>
    public const double ShortLockWait = 1;

    private long _lastPid = 7999;

    public FakeAgentCli(string tool, string root, string? home = null, bool runTurns = true, CustomCli? custom = null,
        double lockWait = HostedSessions.LockWaitSeconds)
    {
        Tool = tool;
        Root = root;
        RunTurns = runTurns;
        var exe = tool switch
        {
            CliCatalog.Antigravity => "agy",
            CliCatalog.Cursor => "cursor-agent",
            _ when tool.StartsWith(CliCatalog.CustomPrefix, StringComparison.Ordinal) => "mycli",
            _ => tool,
        };
        Seams = new HostedSeams
        {
            Home = home,
            Aiflow = () => Installed ? ["aiflow"] : null,
            Which = name => name == exe && Installed ? "/fake/bin/" + exe : name == "/fake/bin/" + exe && Installed ? name : null,
            OpencodeExe = () => Installed ? "/fake/bin/opencode" : null,
            Customs = () => tool.StartsWith(CliCatalog.CustomPrefix, StringComparison.Ordinal) && custom is not null ? [custom] : [],
            Spawn = Spawn,
            Log = Log.Add,
            Crashed = Crashed.Add,
            Alive = pid => Live.Contains(pid),
            Kill = pid =>
            {
                Killed.Add(pid);
                Live.Remove(pid);
            },
            Run = (argv, cwd, timeout, input) =>
            {
                Commands.Add([.. argv]);
                if (argv.Contains("--detach"))
                {
                    Directory.CreateDirectory(argv.SkipWhile(a => a != "--detach").ElementAt(1));
                }

                if (argv.Contains("ls-files"))
                {
                    return new ProcessResult([.. argv], Tracked ? 0 : 1, string.Empty, string.Empty);
                }

                if (argv.Contains("rev-parse"))
                {
                    return new ProcessResult([.. argv], GitDir is null ? 128 : 0, GitDir ?? string.Empty, string.Empty);
                }

                if (argv.Count == 2 && argv[1] == "--version")
                {
                    var version = Tool switch { CliCatalog.Claude => ClaudeVersion, CliCatalog.Antigravity => AgyVersion, _ => OpencodeVersion };
                    return new ProcessResult([.. argv], 0, version, string.Empty);
                }

                if (argv.Count == 2 && argv[1] == "--help" && argv[0].EndsWith("agy", StringComparison.Ordinal))
                {
                    return new ProcessResult([.. argv], 0, AgyHelp, string.Empty);
                }

                if (argv.Count == 3 && argv[1] == "run" && argv[2] == "--help")
                {
                    return new ProcessResult([.. argv], 0, "  --variant  model variant", string.Empty);
                }

                return new ProcessResult([.. argv], 0, string.Empty, string.Empty);
            },
            PanelRegistry = Path.Combine(home ?? AiflowPaths.Home(), "panel-attaches-test.json"),
            Holder = _ => Installed ? (HolderExe, null) : (null, "no holder"),
            Channel = HolderCommand,
            LockWaitSeconds = lockWait,
        };
        Cli = tool switch
        {
            CliCatalog.Qwen => new QwenCli(root, Seams),
            CliCatalog.Antigravity => new AntigravityCli(root, Seams),
            CliCatalog.Opencode => new OpencodeCli(root, Seams),
            CliCatalog.Cursor => new CursorCli(root, Seams),
            CliCatalog.Claude => new ClaudeHolderCli(root, Seams),
            _ when tool.StartsWith(CliCatalog.CustomPrefix, StringComparison.Ordinal) => new CustomSessionCli(root, tool, custom, Seams),
            _ => throw new ArgumentException("not a CLI of this fake: " + tool, nameof(tool)),
        };
    }

    /// <summary>The answer of <c>opencode --version</c>.</summary>
    public string OpencodeVersion { get; set; } = "1.19.5";

    /// <summary>The answer of <c>claude --version</c>.</summary>
    public string ClaudeVersion { get; set; } = ClaudeHolderCli.MinVersion + " (Claude Code)";

    /// <summary>The answer of <c>agy --version</c>.</summary>
    public string AgyVersion { get; set; } = "agy 1.6.1";

    /// <summary>The answer of <c>agy --help</c>.</summary>
    public string AgyHelp { get; set; } = "Commands:\n  acp     Run as an Agent Client Protocol agent\n  models  List the models";

    /// <summary>The CLI the user added prints its session id (<c>session: &lt;id&gt;</c>).</summary>
    public bool PrintSession { get; set; } = true;

    /// <summary>The prompt files the CLI the user added was given, with their text at the turn.</summary>
    public List<string> PromptTexts { get; } = [];

    public string Tool { get; }

    public string Root { get; }

    public HostedSeams Seams { get; }

    public HostedCli Cli { get; }

    /// <summary>Whether the CLI (and aiflow) are found.</summary>
    public bool Installed { get; set; } = true;

    /// <summary>False: a started turn stays running (its host "works") until <see cref="Finish"/>.</summary>
    public bool RunTurns { get; set; }

    /// <summary>The reply of the agent in a turn.</summary>
    public string Reply { get; set; } = "done";

    /// <summary>An opencode session: the replies of the next turns, one per turn; empty: <see cref="Reply"/>.</summary>
    public Queue<string> Replies { get; } = new();

    /// <summary>
    /// An opencode session: the next turn stops at an ask of this kind (<c>permission</c>, <c>question</c>) and waits,
    /// its holder up, until the <c>answer</c> command; then the turn goes on as usual.
    /// </summary>
    public string? AskNext { get; set; }

    /// <summary>The options of the asks (<see cref="AskNext"/>).</summary>
    public List<string> AskOptions { get; } = [];

    /// <summary>The questions of the asks (<see cref="AskNext"/>), as the holder logs them; null: none.</summary>
    public JsonArray? AskQuestions { get; set; }

    private readonly ConcurrentDictionary<string, int> _asking = new(StringComparer.Ordinal);

    /// <summary>A turn ends with a failed result and a non-zero code.</summary>
    public bool FailTurn { get; set; }

    /// <summary>Whether git answers that the project tracks a file (<c>ls-files --error-unmatch</c>).</summary>
    public bool Tracked { get; set; } = true;

    /// <summary>The answer of <c>git rev-parse --git-common-dir</c>; null: not a repository.</summary>
    public string? GitDir { get; set; }

    /// <summary>Every turn started: sid, argv of the CLI, prompt, environment, folder.</summary>
    public Recorded<JsonObject> Turns { get; } = [];

    /// <summary>The short commands (<c>git worktree add</c>, <c>git ls-files</c>).</summary>
    public Recorded<List<string>> Commands { get; } = [];

    public Recorded<long> Live { get; } = [];

    /// <summary>The lines for the log of the process that started the sessions.</summary>
    public Recorded<string> Log { get; } = [];

    /// <summary>The project roots of the sessions whose process died.</summary>
    public Recorded<string> Crashed { get; } = [];

    private readonly ConcurrentDictionary<long, ProcessWatch> _watches = new();

    /// <summary>The process <paramref name="pid"/> writes <paramref name="lines"/> and ends with <paramref name="code"/>.</summary>
    public void Die(long pid, int code, params string[] lines)
    {
        Live.Remove(pid);
        foreach (var line in lines)
        {
            _watches[pid].Line(line);
        }

        _watches[pid].Ended(pid, code);
    }

    public Recorded<long> Killed { get; } = [];

    /// <summary>The program of the session holder this fake "installs".</summary>
    public const string HolderExe = "/fake/bin/aiflow-holder";

    /// <summary>
    /// An opencode session: the holder stays up after its turn (an idle session with a live holder, which takes the next
    /// message over its channel); false: it closes after each turn, as after the idle minutes.
    /// </summary>
    public bool KeepHolder { get; set; }

    /// <summary>The commands the holders of opencode sessions got over their channel.</summary>
    public Recorded<JsonObject> Channel { get; } = [];

    /// <summary>A started holder does not come up (its agent is still opening) until <see cref="Finish"/>.</summary>
    public bool Opening { get; set; }

    /// <summary>The program of the holder does not start.</summary>
    public bool FailSpawn { get; set; }

    /// <summary>Runs when a holder of the session is spawned, before anything else of it.</summary>
    public Action<string>? Spawning { get; set; }

    // the messages that a holder has accepted, whose turn runs until Finish
    private readonly ConcurrentDictionary<string, (string? Text, string Source)> _accepted = new(StringComparer.Ordinal);

    /// <summary>
    /// Runs the pending turn of <paramref name="sid"/> (after a start with <see cref="RunTurns"/> false or
    /// <see cref="Opening"/>).
    /// </summary>
    public JsonObject? Finish(string sid)
    {
        if (Cli is not HolderCli)
        {
            return HostedTurn.Run(sid, Seams.Home, Exec, waitSeconds: Seams.LockWaitSeconds);
        }

        if (!_accepted.TryRemove(sid, out var message))
        {
            message = Publish(sid, JsonRead.Int(HostedSessions.Read(sid, Seams.Home)?["pid"]) ?? NextPid());
        }

        var record = HostedSessions.Read(sid, Seams.Home);
        var ended = HolderTurn(sid, message.Text, message.Source);
        if (ended && !KeepHolder && JsonRead.Int(record?["pid"]) is { } pid)
        {
            Live.Remove(pid);
        }

        return HostedSessions.Read(sid, Seams.Home);
    }

    private long NextPid() => Interlocked.Increment(ref _lastPid);

    // the holder is up: the agent has accepted the messages of the record, the claim of the start is done
    private (string? Text, string Source) Publish(string sid, long pid)
    {
        List<PendingMessage> messages = [];
        HostedSessions.Update(sid, r =>
        {
            messages = HolderStart.Pending(r);
            HolderStart.Clear(r);
            r["pid"] = pid;
            r["holder"] = new JsonObject { ["pid"] = pid, ["channel"] = "fake-" + sid, ["protocol"] = 1, ["exe"] = HolderExe, ["token"] = "t" };
        }, Seams.Home, Seams.LockWaitSeconds);
        return Joined(messages);
    }

    /// <summary>The messages of a record as the one message the holder sends.</summary>
    internal static (string? Text, string Source) Joined(List<PendingMessage> messages) =>
        messages.Count == 0 ? (null, "queue") : (string.Join("\n\n", messages.Select(m => m.Text)), messages[0].Source);

    // the holder of a session: it is up, writes its own fields, runs the first message and closes
    private long? SpawnHolder(IReadOnlyList<string> cmd, string cwd, ProcessWatch watch)
    {
        var sid = cmd[^1];
        Spawning?.Invoke(sid);
        if (FailSpawn)
        {
            return null;
        }

        var record = HostedSessions.Read(sid, Seams.Home)!;
        var launch = record["launch"] as JsonObject;
        var prompt = Joined(HolderStart.Pending(record)).Text;
        Turns.Add(new JsonObject
        {
            ["sid"] = sid,
            ["argv"] = new JsonArray([.. cmd.Select(a => (JsonNode)a)]),
            ["launch"] = launch?.DeepClone(),
            ["prompt"] = prompt,
            ["env"] = launch?["env"]?.DeepClone(),
            ["cwd"] = cwd,
        });
        var pid = NextPid();
        Live.Add(pid);
        _watches[pid] = watch;
        if (Opening)
        {
            return pid;
        }

        var message = Publish(sid, pid);
        if (message.Text is null || !RunTurns)
        {
            _accepted[sid] = message;
            return pid;
        }

        if (HolderTurn(sid, message.Text, message.Source) && !KeepHolder)
        {
            CloseHolder(sid, pid);
        }

        return pid;
    }

    // the holder ends: it is not alive and the record has no holder
    private void CloseHolder(string sid, long? pid)
    {
        if (pid is { } p)
        {
            Live.Remove(p);
        }

        HostedSessions.Update(sid, r => r["holder"] = null, Seams.Home, Seams.LockWaitSeconds);
    }

    // a command over the channel of a live holder: a message runs a turn at once, an answer ends the waiting turn
    private JsonObject HolderCommand(JsonObject record, JsonObject command)
    {
        Channel.Add((JsonObject)command.DeepClone());
        var sid = JsonRead.Str(record["sid"]);
        var pid = JsonRead.Int((record["holder"] as JsonObject)?["pid"]);
        switch (JsonRead.AsString(command["cmd"]))
        {
            case "send":
                Turns.Add(new JsonObject { ["sid"] = sid, ["prompt"] = command["text"]?.DeepClone(), ["source"] = command["source"]?.DeepClone() });
                if (RunTurns)
                {
                    HolderTurn(sid, JsonRead.AsString(command["text"]), JsonRead.AsString(command["source"]) ?? "queue");
                }

                break;
            case "answer" when _asking.TryRemove(sid, out var turn):
                var lines = new List<JsonObject>
                {
                    new()
                    {
                        ["kind"] = "answer",
                        ["ask_id"] = command["ask_id"]?.DeepClone(),
                        ["reply"] = command["reply"]?.DeepClone(),
                        ["text"] = command["text"]?.DeepClone(),
                    },
                };
                lines.AddRange(Rest(turn));
                Append(sid, turn, lines);
                Ended(sid);
                if (!KeepHolder)
                {
                    CloseHolder(sid, pid);
                }

                break;
            case "close":
                CloseHolder(sid, pid);
                break;
        }

        return new JsonObject { ["ok"] = true };
    }

    // one turn as the holder logs it: the message, a shell call, the reply and the usage of two steps; false: the turn
    // waits at an ask (AskNext)
    private bool HolderTurn(string sid, string? text, string source)
    {
        // as the holder: the turn after the last turn of the unified lines (a log of an older session ends with a marker)
        var turn = (int)Lines(sid).Select(l => JsonNode.Parse(l) as JsonObject)
            .Where(e => e?["kind"] is not null)
            .Select(e => JsonRead.Int(e!["turn"]) ?? 0)
            .DefaultIfEmpty(0)
            .Max() + 1;
        var model = JsonRead.AsString((HostedSessions.Read(sid, Seams.Home)?["launch"] as JsonObject)?["model"]);
        var lines = new List<JsonObject>
        {
            new() { ["kind"] = "turn_start", ["model"] = model, ["effort"] = null, ["agent"] = null },
            new() { ["kind"] = "user", ["id"] = $"u{turn}", ["text"] = text ?? string.Empty, ["source"] = source },
        };
        if (FailTurn)
        {
            lines.Add(new JsonObject { ["kind"] = "turn_end", ["reason"] = "error", ["error"] = "model refused" });
        }
        else if (AskNext is { } ask)
        {
            AskNext = null;
            lines.Add(new JsonObject
            {
                ["kind"] = "ask",
                ["id"] = $"a{turn}",
                ["ask_kind"] = ask,
                ["text"] = ask == "question" ? "Which file?" : "rm -rf build",
                ["options"] = new JsonArray([.. AskOptions.Select(o => (JsonNode?)o)]),
                ["questions"] = AskQuestions?.DeepClone(),
            });
            Append(sid, turn, lines);
            _asking[sid] = turn;
            HostedSessions.Update(sid, r =>
            {
                r["status"] = HostedSessions.Waiting;
                r["thread_id"] ??= "ses_" + sid;
            }, Seams.Home, Seams.LockWaitSeconds);
            return false;
        }
        else
        {
            lines.AddRange(Rest(turn));
        }

        Append(sid, turn, lines);
        Ended(sid);
        return true;
    }

    // the rest of a turn after the message: a shell call, the reply, the usage of two steps, the end
    private List<JsonObject> Rest(int turn) =>
    [
        new()
        {
            ["kind"] = "tool",
            ["id"] = $"t{turn}",
            ["name"] = "shell",
            ["title"] = "git status",
            ["input"] = new JsonObject { ["command"] = "git status" },
            ["status"] = "done",
            ["output"] = string.Empty,
        },
        Usage($"s{turn}a", 700, 100, 150, 0),
        new() { ["kind"] = "text", ["id"] = $"x{turn}", ["text"] = Replies.Count > 0 ? Replies.Dequeue() : Reply },
        Usage($"s{turn}b", 500, 100, 100, 50),
        new() { ["kind"] = "turn_end", ["reason"] = "stop" },
    ];

    private List<string> Lines(string sid)
    {
        var log = HostedSessions.EventLog(sid, Seams.Home);
        return File.Exists(log) ? [.. File.ReadAllLines(log).Where(l => l.Length > 0)] : [];
    }

    // the lines of a turn appended to the event log, numbered on
    private void Append(string sid, int turn, List<JsonObject> lines)
    {
        var seq = Lines(sid).Count;
        var at = Time.Iso();
        using var writer = File.AppendText(HostedSessions.EventLog(sid, Seams.Home));
        foreach (var line in lines)
        {
            var row = new JsonObject { ["v"] = 1, ["seq"] = ++seq, ["at"] = at, ["turn"] = turn };
            foreach (var (k, v) in line)
            {
                row[k] = v?.DeepClone();
            }

            writer.Write(AiflowJson.Line(row) + "\n");
        }
    }

    // the record after the end of a turn
    private void Ended(string sid)
    {
        var at = Time.Iso();
        HostedSessions.Update(sid, r =>
        {
            r["status"] = FailTurn ? HostedSessions.Failed : HostedSessions.Idle;
            r["error"] = FailTurn ? "model refused" : null;
            r["thread_id"] ??= "ses_" + sid;
            r["turn_at"] = at;
            r["ended_at"] = at;
        }, Seams.Home, Seams.LockWaitSeconds);
    }

    private static JsonObject Usage(string id, long input, long cacheRead, long output, long reasoning) => new()
    {
        ["kind"] = "usage",
        ["id"] = id,
        ["input"] = input,
        ["output"] = output,
        ["reasoning"] = reasoning,
        ["cache_read"] = cacheRead,
        ["cache_write"] = 0,
        ["cost"] = 0,
        ["context"] = 0,
    };

    private long? Spawn(IReadOnlyList<string> cmd, string cwd, ProcessWatch watch)
    {
        if (Cli is HolderCli)
        {
            return SpawnHolder(cmd, cwd, watch);
        }

        var sid = cmd[^1];
        var turn = HostedSessions.Read(sid, Seams.Home)?["turn"] as JsonObject;
        Turns.Add(new JsonObject
        {
            ["sid"] = sid,
            ["argv"] = turn?["argv"]?.DeepClone(),
            ["prompt"] = turn?["prompt"]?.DeepClone(),
            ["env"] = turn?["env"]?.DeepClone(),
            ["cwd"] = cwd,
        });
        var pid = NextPid();
        Live.Add(pid);
        _watches[pid] = watch;
        if (RunTurns)
        {
            HostedTurn.Run(sid, Seams.Home, Exec, waitSeconds: Seams.LockWaitSeconds);
            Live.Remove(pid);
        }

        return pid;
    }

    private static string? After(IReadOnlyList<string> argv, string flag)
    {
        var i = argv.ToList().IndexOf(flag);
        return i >= 0 && i + 1 < argv.Count ? argv[i + 1] : null;
    }

    private int Exec(IReadOnlyList<string> argv, string cwd, IReadOnlyDictionary<string, string> env, string stdin,
        Action<string> line, Action<string> error)
    {
        if (After(argv, "--message-file") is { } file && File.Exists(file))
        {
            PromptTexts.Add(File.ReadAllText(file));
        }

        line("working…");
        if (FailTurn)
        {
            error("mycli: model refused");
            return 2;
        }

        if (PrintSession)
        {
            line("session: " + (After(argv, "--resume") ?? "abc123"));
        }

        line(Reply);
        return 0;
    }
}

/// <summary>What a fake was called with: a list for calls from several threads. A loop over it goes over a copy.</summary>
public sealed class Recorded<T> : IReadOnlyList<T>
{
    private readonly List<T> _items = [];

    public int Count
    {
        get
        {
            lock (_items)
            {
                return _items.Count;
            }
        }
    }

    public T this[int index]
    {
        get
        {
            lock (_items)
            {
                return _items[index];
            }
        }
    }

    public void Add(T item)
    {
        lock (_items)
        {
            _items.Add(item);
        }
    }

    public bool Remove(T item)
    {
        lock (_items)
        {
            return _items.Remove(item);
        }
    }

    public bool Contains(T item)
    {
        lock (_items)
        {
            return _items.Contains(item);
        }
    }

    public void Clear()
    {
        lock (_items)
        {
            _items.Clear();
        }
    }

    public IEnumerator<T> GetEnumerator()
    {
        lock (_items)
        {
            return ((IEnumerable<T>)[.. _items]).GetEnumerator();
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
