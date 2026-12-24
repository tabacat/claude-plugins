using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools.Sessions;

namespace Aiflow.Testing;

/// <summary>
/// Codex for tests: a real <see cref="CodexCli"/> whose seams never start a program. <c>codex</c> "is installed" at a
/// fake path and answers <c>--version</c>; the session runs in a fake holder: its start writes the record fields of the
/// holder and runs the first message, a message over its channel runs a turn, and each turn appends the unified event
/// log as the holder writes it from <c>codex app-server</c> (the message, a shell call, the reply, the usage).
/// </summary>
public sealed class FakeCodex
{
    /// <summary>The program of the session holder this fake "installs".</summary>
    public const string HolderExe = "/fake/bin/aiflow-holder";

    private long _nextPid = 7000;

    public FakeCodex(string root, string? home = null, bool runTurns = true)
    {
        Root = root;
        RunTurns = runTurns;
        Seams = new HostedSeams
        {
            Home = home,
            Aiflow = () => Installed ? ["aiflow"] : null,
            Which = name => name == "codex" && Installed ? "/fake/bin/codex" : null,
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
                if (argv.Contains("--detach"))
                {
                    Directory.CreateDirectory(argv.SkipWhile(a => a != "--detach").ElementAt(1));
                }

                if (argv.Count == 2 && argv[1] == "--version")
                {
                    return new ProcessResult([.. argv], 0, Version + "\n", string.Empty);
                }

                return new ProcessResult([.. argv], 0, string.Empty, string.Empty);
            },
            PanelRegistry = Path.Combine(home ?? AiflowPaths.Home(), "panel-attaches-test.json"),
            Holder = _ => Installed ? (HolderExe, null) : (null, "no holder"),
            Channel = HolderCommand,
        };
        Cli = new CodexCli(root, Seams);
    }

    public string Root { get; }

    public HostedSeams Seams { get; }

    public CodexCli Cli { get; }

    /// <summary>The answer of <c>codex --version</c>.</summary>
    public string Version { get; set; } = "codex-cli 0.179.0";

    /// <summary>Whether <c>codex</c> (and aiflow) are found.</summary>
    public bool Installed { get; set; } = true;

    /// <summary>False: a started turn stays running (its holder "works") until <see cref="Finish"/>.</summary>
    public bool RunTurns { get; set; }

    /// <summary>
    /// The holder stays up after its turn (an idle session with a live holder, which takes the next message over its
    /// channel); false: it closes after each turn, as after the idle minutes.
    /// </summary>
    public bool KeepHolder { get; set; }

    /// <summary>The reply of the agent in a turn.</summary>
    public string Reply { get; set; } = "done";

    /// <summary>A turn ends with a failed <c>turn/completed</c>.</summary>
    public bool FailTurn { get; set; }

    /// <summary>Runs when a holder of the session is spawned, before anything else of it.</summary>
    public Action<string>? Spawning { get; set; }

    /// <summary>Every turn started: sid, the holder command and the launch at a start, prompt, environment, folder.</summary>
    public List<JsonObject> Turns { get; } = [];

    /// <summary>The commands the holders got over their channel.</summary>
    public List<JsonObject> Channel { get; } = [];

    /// <summary>The short commands (<c>git worktree add</c>, <c>codex --version</c>).</summary>
    public List<List<string>> Commands { get; } = [];

    public HashSet<long> Live { get; } = [];

    public List<long> Killed { get; } = [];

    /// <summary>Runs the pending turn of <paramref name="sid"/> (after a start with <see cref="RunTurns"/> false).</summary>
    public JsonObject? Finish(string sid)
    {
        var record = HostedSessions.Read(sid, Seams.Home);
        var message = _accepted.Remove(sid, out var accepted) ? accepted : (null, "queue");
        HolderTurn(sid, message.Text, message.Source);
        if (!KeepHolder && JsonRead.Int(record?["pid"]) is { } pid)
        {
            Live.Remove(pid);
            HostedSessions.Update(sid, r => r["holder"] = null, Seams.Home);
        }

        return HostedSessions.Read(sid, Seams.Home);
    }

    // the messages that a holder has accepted, whose turn runs until Finish
    private readonly Dictionary<string, (string? Text, string Source)> _accepted = new(StringComparer.Ordinal);

    // the holder: it is up, writes its own fields, runs the first message and closes
    private long? Spawn(IReadOnlyList<string> cmd, string cwd, ProcessWatch watch)
    {
        var sid = cmd[^1];
        Spawning?.Invoke(sid);
        var record = HostedSessions.Read(sid, Seams.Home)!;
        var launch = record["launch"] as JsonObject;
        var (prompt, source) = FakeAgentCli.Joined(HolderStart.Pending(record));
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
            HolderStart.Clear(r); // the agent has accepted the messages, the start is done
            r["pid"] = pid;
            r["holder"] = new JsonObject { ["pid"] = pid, ["channel"] = "fake-" + sid, ["protocol"] = 1, ["exe"] = cmd[0], ["token"] = "t" };
        }, Seams.Home);
        if (prompt is null || !RunTurns)
        {
            _accepted[sid] = (prompt, source);
            return pid;
        }

        HolderTurn(sid, prompt, source);
        if (!KeepHolder)
        {
            Live.Remove(pid);
            HostedSessions.Update(sid, r => r["holder"] = null, Seams.Home);
        }

        return pid;
    }

    // a command over the channel of a live holder: a message runs a turn at once
    private JsonObject HolderCommand(JsonObject record, JsonObject command)
    {
        Channel.Add((JsonObject)command.DeepClone());
        if (JsonRead.AsString(command["cmd"]) == "send")
        {
            var sid = JsonRead.Str(record["sid"]);
            Turns.Add(new JsonObject { ["sid"] = sid, ["prompt"] = command["text"]?.DeepClone(), ["source"] = command["source"]?.DeepClone() });
            if (RunTurns)
            {
                HolderTurn(sid, JsonRead.AsString(command["text"]), JsonRead.AsString(command["source"]) ?? "queue");
            }
        }

        return new JsonObject { ["ok"] = true };
    }

    // one turn as the holder logs it from codex app-server: the message, a shell call, the reply, the usage of the turn
    private void HolderTurn(string sid, string? text, string source)
    {
        var log = HostedSessions.EventLog(sid, Seams.Home);
        var old = File.Exists(log) ? File.ReadAllLines(log).Where(l => l.Length > 0).ToList() : [];
        var turn = old.Count(l => l.Contains("\"turn_start\"", StringComparison.Ordinal)) + 1;
        var seq = old.Count;
        var model = JsonRead.AsString((HostedSessions.Read(sid, Seams.Home)?["launch"] as JsonObject)?["model"]);
        var at = Time.Iso();
        var lines = new List<JsonObject>
        {
            new() { ["kind"] = "turn_start", ["model"] = model, ["effort"] = null, ["agent"] = null },
            new() { ["kind"] = "user", ["id"] = $"u{turn}", ["text"] = text ?? string.Empty, ["source"] = source },
        };
        if (FailTurn)
        {
            lines.Add(new JsonObject { ["kind"] = "turn_end", ["reason"] = "error", ["error"] = "model refused" });
        }
        else
        {
            lines.Add(new JsonObject
            {
                ["kind"] = "tool",
                ["id"] = $"call_{turn}",
                ["name"] = "shell",
                ["title"] = "git status",
                ["input"] = new JsonObject { ["command"] = "git status", ["cwd"] = Root },
                ["status"] = "done",
                ["output"] = string.Empty,
            });
            lines.Add(new JsonObject { ["kind"] = "text", ["id"] = $"msg_{turn}", ["text"] = Reply });
            lines.Add(new JsonObject
            {
                ["kind"] = "usage",
                ["id"] = $"turn_{turn}:usage",
                ["input"] = 1200,
                ["output"] = 250,
                ["reasoning"] = 50,
                ["cache_read"] = 200,
                ["cache_write"] = 0,
                ["cost"] = 0,
                ["context"] = 1200,
            });
            lines.Add(new JsonObject { ["kind"] = "turn_end", ["reason"] = "stop" });
        }

        using (var writer = File.AppendText(log))
        {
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

        HostedSessions.Update(sid, r =>
        {
            r["status"] = FailTurn ? HostedSessions.Failed : HostedSessions.Idle;
            r["error"] = FailTurn ? "model refused" : null;
            r["thread_id"] ??= "thread-" + sid;
            r["turn_at"] = at;
            r["ended_at"] = at;
        }, Seams.Home);
    }
}
