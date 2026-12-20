using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools.Sessions;

namespace Aiflow.Testing;

/// <summary>
/// Codex for tests: a real <see cref="CodexCli"/> whose seams never start a program. <c>codex</c> "is installed" at a
/// fake path; the start of <c>aiflow agent-host</c> runs the turn at once in this process (<see cref="HostedTurn.Run"/>)
/// with a fake program that prints the events of <c>codex exec --json</c>: a thread, the reply, the usage.
/// </summary>
public sealed class FakeCodex
{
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
                if (argv.Count > 2 && argv[^3] == "add")
                {
                    Directory.CreateDirectory(argv[^1]);
                }

                return new ProcessResult([.. argv], 0, string.Empty, string.Empty);
            },
            PanelRegistry = Path.Combine(home ?? AiflowPaths.Home(), "panel-attaches-test.json"),
        };
        Cli = new CodexCli(root, Seams);
    }

    public string Root { get; }

    public HostedSeams Seams { get; }

    public CodexCli Cli { get; }

    /// <summary>Whether <c>codex</c> (and aiflow) are found.</summary>
    public bool Installed { get; set; } = true;

    /// <summary>False: a started turn stays running (its host "works") until <see cref="Finish"/>.</summary>
    public bool RunTurns { get; set; }

    /// <summary>The reply of the agent in a turn.</summary>
    public string Reply { get; set; } = "done";

    /// <summary>A turn ends with <c>turn.failed</c> and a non-zero code.</summary>
    public bool FailTurn { get; set; }

    /// <summary>Every turn started: sid, argv of codex, prompt, folder.</summary>
    public List<JsonObject> Turns { get; } = [];

    /// <summary>The short commands (<c>git worktree add</c>).</summary>
    public List<List<string>> Commands { get; } = [];

    public HashSet<long> Live { get; } = [];

    public List<long> Killed { get; } = [];

    /// <summary>Runs the pending turn of <paramref name="sid"/> (after a start with <see cref="RunTurns"/> false).</summary>
    public JsonObject? Finish(string sid) => HostedTurn.Run(sid, Seams.Home, Exec);

    private long? Spawn(IReadOnlyList<string> cmd, string cwd, string logDir)
    {
        var sid = cmd[^1];
        var turn = HostedSessions.Read(sid, Seams.Home)?["turn"] as JsonObject;
        Turns.Add(new JsonObject
        {
            ["sid"] = sid,
            ["argv"] = turn?["argv"]?.DeepClone(),
            ["prompt"] = turn?["prompt"]?.DeepClone(),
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

    private int Exec(IReadOnlyList<string> argv, string cwd, IReadOnlyDictionary<string, string> env, string stdin,
        Action<string> line, Action<string> error)
    {
        var sid = env.TryGetValue("AIFLOW_SESSION", out var s) ? s : string.Empty;
        var resume = argv.ToList().IndexOf("resume");
        var thread = resume >= 0 ? argv[resume + 1] : "thread-" + sid;
        line(PyJson.Line(new JsonObject { ["type"] = "thread.started", ["thread_id"] = thread }));
        line(PyJson.Line(new JsonObject { ["type"] = "turn.started" }));
        if (FailTurn)
        {
            line(PyJson.Line(new JsonObject { ["type"] = "turn.failed", ["error"] = new JsonObject { ["message"] = "model refused" } }));
            error("codex: model refused");
            return 1;
        }

        line(PyJson.Line(new JsonObject
        {
            ["type"] = "item.completed",
            ["item"] = new JsonObject { ["id"] = "item_0", ["type"] = "agent_message", ["text"] = Reply },
        }));
        line(PyJson.Line(new JsonObject
        {
            ["type"] = "turn.completed",
            ["usage"] = new JsonObject { ["input_tokens"] = 1200, ["cached_input_tokens"] = 200, ["output_tokens"] = 300 },
        }));
        return 0;
    }
}
