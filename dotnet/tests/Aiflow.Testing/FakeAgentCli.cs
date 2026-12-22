using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Testing;

/// <summary>
/// Qwen Code, Antigravity CLI, opencode, Cursor CLI or a CLI the user added (<c>mycli</c>) for tests: a real hosted CLI
/// whose seams never start a program. The CLI "is installed" at a fake path; the start of <c>aiflow agent-host</c> runs
/// the turn at once in this process (<see cref="HostedTurn.Run"/>) with a fake program that prints the events of the
/// CLI: the conversation id, the reply (in chunks for Antigravity), one shell call, the usage; the CLI the user added
/// prints plain lines, one of them with the session id when <see cref="PrintSession"/>. An opencode session runs in a
/// fake holder instead: its start writes the unified event log of the turn and the record as the holder does.
/// </summary>
public sealed class FakeAgentCli
{
    /// <summary>The entry of the CLI the user added that this fake runs by default.</summary>
    public static readonly CustomCli MyCli = new("custom-mycli", "MyCli", "mycli --model {model} --message-file {prompt}", null, true,
        "mycli --resume {session} --message-file {prompt}", @"session: ([0-9a-f]+)");

    private long _nextPid = 8000;

    public FakeAgentCli(string tool, string root, string? home = null, bool runTurns = true, CustomCli? custom = null)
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
            Alive = pid => Live.Contains(pid),
            Kill = pid =>
            {
                Killed.Add(pid);
                Live.Remove(pid);
            },
            Run = (argv, cwd, timeout, input) =>
            {
                Commands.Add([.. argv]);
                if (argv.Count > 2 && argv[^3] == "add")
                {
                    Directory.CreateDirectory(argv[^1]);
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
                    return new ProcessResult([.. argv], 0, OpencodeVersion, string.Empty);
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
        };
        Cli = tool switch
        {
            CliCatalog.Qwen => new QwenCli(root, Seams),
            CliCatalog.Antigravity => new AntigravityCli(root, Seams),
            CliCatalog.Opencode => new OpencodeCli(root, Seams),
            CliCatalog.Cursor => new CursorCli(root, Seams),
            _ when tool.StartsWith(CliCatalog.CustomPrefix, StringComparison.Ordinal) => new CustomSessionCli(root, tool, custom, Seams),
            _ => throw new ArgumentException("not a CLI of this fake: " + tool, nameof(tool)),
        };
    }

    /// <summary>The answer of <c>opencode --version</c>.</summary>
    public string OpencodeVersion { get; set; } = "1.19.5";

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

    private readonly Dictionary<string, int> _asking = new(StringComparer.Ordinal);

    /// <summary>A turn ends with a failed result and a non-zero code.</summary>
    public bool FailTurn { get; set; }

    /// <summary>Whether git answers that the project tracks a file (<c>ls-files --error-unmatch</c>).</summary>
    public bool Tracked { get; set; } = true;

    /// <summary>The answer of <c>git rev-parse --git-common-dir</c>; null: not a repository.</summary>
    public string? GitDir { get; set; }

    /// <summary>Every turn started: sid, argv of the CLI, prompt, environment, folder.</summary>
    public List<JsonObject> Turns { get; } = [];

    /// <summary>The short commands (<c>git worktree add</c>, <c>git ls-files</c>).</summary>
    public List<List<string>> Commands { get; } = [];

    public HashSet<long> Live { get; } = [];

    public List<long> Killed { get; } = [];

    /// <summary>The program of the session holder this fake "installs".</summary>
    public const string HolderExe = "/fake/bin/aiflow-holder";

    /// <summary>
    /// An opencode session: the holder stays up after its turn (an idle session with a live holder, which takes the next
    /// message over its channel); false: it closes after each turn, as after the idle minutes.
    /// </summary>
    public bool KeepHolder { get; set; }

    /// <summary>The commands the holders of opencode sessions got over their channel.</summary>
    public List<JsonObject> Channel { get; } = [];

    /// <summary>Runs the pending turn of <paramref name="sid"/> (after a start with <see cref="RunTurns"/> false).</summary>
    public JsonObject? Finish(string sid)
    {
        if (Tool != CliCatalog.Opencode)
        {
            return HostedTurn.Run(sid, Seams.Home, Exec);
        }

        var record = HostedSessions.Read(sid, Seams.Home);
        var ended = HolderTurn(sid, Py.AsString(record?["pending_prompt"]), Py.AsString(record?["pending_source"]) ?? "queue");
        if (ended && !KeepHolder && Py.Int(record?["pid"]) is { } pid)
        {
            Live.Remove(pid);
        }

        return HostedSessions.Read(sid, Seams.Home);
    }

    // the holder of an opencode session: it is up, writes its own fields, runs the first message and closes
    private long? SpawnHolder(IReadOnlyList<string> cmd, string cwd)
    {
        var sid = cmd[^1];
        var record = HostedSessions.Read(sid, Seams.Home)!;
        var launch = record["launch"] as JsonObject;
        var prompt = Py.AsString(record["pending_prompt"]);
        Turns.Add(new JsonObject
        {
            ["sid"] = sid,
            ["argv"] = new JsonArray([.. cmd.Select(a => (JsonNode)a)]),
            ["launch"] = launch?.DeepClone(),
            ["prompt"] = prompt,
            ["env"] = launch?["env"]?.DeepClone(),
            ["cwd"] = cwd,
        });
        var pid = _nextPid++;
        Live.Add(pid);
        HostedSessions.Update(sid, r =>
        {
            r["pid"] = pid;
            r["holder"] = new JsonObject { ["pid"] = pid, ["channel"] = "fake-" + sid, ["protocol"] = 1, ["exe"] = cmd[0], ["token"] = "t" };
        }, Seams.Home);
        if (prompt is null || !RunTurns)
        {
            return pid;
        }

        if (HolderTurn(sid, prompt, Py.AsString(record["pending_source"]) ?? "queue") && !KeepHolder)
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

        HostedSessions.Update(sid, r => r["holder"] = null, Seams.Home);
    }

    // a command over the channel of a live holder: a message runs a turn at once, an answer ends the waiting turn
    private JsonObject HolderCommand(JsonObject record, JsonObject command)
    {
        Channel.Add((JsonObject)command.DeepClone());
        var sid = Py.Str(record["sid"]);
        var pid = Py.Int((record["holder"] as JsonObject)?["pid"]);
        switch (Py.AsString(command["cmd"]))
        {
            case "send":
                Turns.Add(new JsonObject { ["sid"] = sid, ["prompt"] = command["text"]?.DeepClone(), ["source"] = command["source"]?.DeepClone() });
                if (RunTurns)
                {
                    HolderTurn(sid, Py.AsString(command["text"]), Py.AsString(command["source"]) ?? "queue");
                }

                break;
            case "answer" when _asking.Remove(sid, out var turn):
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
        var turn = Lines(sid).Count(l => l.Contains("\"turn_start\"", StringComparison.Ordinal)) + 1;
        var model = Py.AsString((HostedSessions.Read(sid, Seams.Home)?["launch"] as JsonObject)?["model"]);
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
                ["options"] = new JsonArray(),
            });
            Append(sid, turn, lines);
            _asking[sid] = turn;
            HostedSessions.Update(sid, r =>
            {
                r["pending_prompt"] = null;
                r["pending_source"] = null;
                r["status"] = HostedSessions.Waiting;
                r["thread_id"] ??= "ses_" + sid;
            }, Seams.Home);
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

            writer.Write(PyJson.Line(row) + "\n");
        }
    }

    // the record after the end of a turn
    private void Ended(string sid)
    {
        var at = Time.Iso();
        HostedSessions.Update(sid, r =>
        {
            r["pending_prompt"] = null;
            r["pending_source"] = null;
            r["status"] = FailTurn ? HostedSessions.Failed : HostedSessions.Idle;
            r["error"] = FailTurn ? "model refused" : null;
            r["thread_id"] ??= "ses_" + sid;
            r["turn_at"] = at;
            r["ended_at"] = at;
        }, Seams.Home);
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

    private long? Spawn(IReadOnlyList<string> cmd, string cwd, string logDir)
    {
        if (Tool == CliCatalog.Opencode)
        {
            return SpawnHolder(cmd, cwd);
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
        var pid = _nextPid++;
        Live.Add(pid);
        if (RunTurns)
        {
            HostedTurn.Run(sid, Seams.Home, Exec);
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
        var sid = env.TryGetValue("AIFLOW_SESSION", out var s) ? s : string.Empty;
        return Tool switch
        {
            CliCatalog.Qwen => Qwen(argv, sid, line, error),
            CliCatalog.Antigravity => Antigravity(argv, sid, line, error),
            CliCatalog.Cursor => Cursor(argv, sid, line, error),
            _ => Custom(argv, sid, line, error),
        };
    }

    private int Cursor(IReadOnlyList<string> argv, string sid, Action<string> line, Action<string> error)
    {
        var thread = After(argv, "--resume") ?? "chat-" + sid;
        line(PyJson.Line(new JsonObject { ["type"] = "system", ["subtype"] = "init", ["session_id"] = thread }));
        if (FailTurn)
        {
            line(PyJson.Line(new JsonObject
            {
                ["type"] = "result",
                ["subtype"] = "error",
                ["is_error"] = true,
                ["session_id"] = thread,
                ["result"] = "model refused",
            }));
            error("cursor-agent: model refused");
            return 1;
        }

        line(PyJson.Line(new JsonObject
        {
            ["type"] = "tool_call",
            ["subtype"] = "completed",
            ["session_id"] = thread,
            ["tool_call"] = new JsonObject { ["shellToolCall"] = new JsonObject { ["args"] = new JsonObject { ["command"] = "git status" } } },
        }));
        line(PyJson.Line(new JsonObject
        {
            ["type"] = "assistant",
            ["session_id"] = thread,
            ["timestamp_ms"] = 1,
            ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = Reply }) },
        }));
        line(PyJson.Line(new JsonObject
        {
            ["type"] = "result",
            ["subtype"] = "success",
            ["is_error"] = false,
            ["session_id"] = thread,
            ["result"] = Reply,
        }));
        return 0;
    }

    private int Custom(IReadOnlyList<string> argv, string sid, Action<string> line, Action<string> error)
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

    private int Qwen(IReadOnlyList<string> argv, string sid, Action<string> line, Action<string> error)
    {
        var thread = After(argv, "--resume") ?? "thread-" + sid;
        line(PyJson.Line(new JsonObject { ["type"] = "system", ["subtype"] = "init", ["session_id"] = thread }));
        if (FailTurn)
        {
            line(PyJson.Line(new JsonObject
            {
                ["type"] = "result",
                ["subtype"] = "error_during_execution",
                ["is_error"] = true,
                ["session_id"] = thread,
                ["error"] = new JsonObject { ["message"] = "model refused" },
            }));
            error("qwen: model refused");
            return 1;
        }

        line(PyJson.Line(new JsonObject
        {
            ["type"] = "assistant",
            ["session_id"] = thread,
            ["message"] = new JsonObject
            {
                ["content"] = new JsonArray(
                    new JsonObject
                    {
                        ["type"] = "tool_use",
                        ["name"] = "run_shell_command",
                        ["input"] = new JsonObject { ["command"] = "git status" },
                    },
                    new JsonObject { ["type"] = "text", ["text"] = Reply }),
            },
        }));
        line(PyJson.Line(new JsonObject
        {
            ["type"] = "result",
            ["subtype"] = "success",
            ["is_error"] = false,
            ["session_id"] = thread,
            ["usage"] = new JsonObject { ["input_tokens"] = 1200, ["cache_read_input_tokens"] = 200, ["output_tokens"] = 300 },
        }));
        return 0;
    }

    private int Antigravity(IReadOnlyList<string> argv, string sid, Action<string> line, Action<string> error)
    {
        var thread = After(argv, "--conversation") ?? "thread-" + sid;
        line(PyJson.Line(new JsonObject { ["type"] = "init" }));
        if (FailTurn)
        {
            line(PyJson.Line(new JsonObject
            {
                ["type"] = "result",
                ["conversation_id"] = thread,
                ["status"] = "ERROR",
                ["error"] = new JsonObject { ["message"] = "model refused" },
            }));
            error("agy: model refused");
            return 1;
        }

        line(PyJson.Line(new JsonObject
        {
            ["type"] = "step_update",
            ["conversation_id"] = thread,
            ["step_index"] = 0,
            ["tool_info"] = new JsonObject { ["name"] = "run_command", ["parameters"] = new JsonObject { ["CommandLine"] = "git status" } },
            ["state"] = "DONE",
        }));
        var half = Reply.Length / 2;
        foreach (var chunk in new[] { Reply[..half], Reply[half..] })
        {
            line(PyJson.Line(new JsonObject
            {
                ["type"] = "step_update",
                ["conversation_id"] = thread,
                ["step_index"] = 1,
                ["text_delta"] = chunk,
            }));
        }

        line(PyJson.Line(new JsonObject
        {
            ["type"] = "result",
            ["conversation_id"] = thread,
            ["status"] = "SUCCESS",
            ["usage"] = new JsonObject
            {
                ["input_tokens"] = 1200,
                ["cache_read_tokens"] = 200,
                ["output_tokens"] = 250,
                ["thinking_tokens"] = 50,
            },
        }));
        return 0;
    }
}
