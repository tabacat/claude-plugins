using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Testing;

/// <summary>
/// Qwen Code or Antigravity CLI for tests: a real <see cref="QwenCli"/> or <see cref="AntigravityCli"/> whose seams
/// never start a program. The CLI "is installed" at a fake path; the start of <c>aiflow agent-host</c> runs the turn at
/// once in this process (<see cref="HostedTurn.Run"/>) with a fake program that prints the stream-json events of the
/// CLI: the conversation id, the reply (in chunks for Antigravity), one shell call, the usage.
/// </summary>
public sealed class FakeAgentCli
{
    private long _nextPid = 8000;

    public FakeAgentCli(string tool, string root, string? home = null, bool runTurns = true)
    {
        Tool = tool;
        Root = root;
        RunTurns = runTurns;
        var exe = tool == CliCatalog.Antigravity ? "agy" : tool;
        Seams = new HostedSeams
        {
            Home = home,
            Aiflow = () => Installed ? ["aiflow"] : null,
            Which = name => name == exe && Installed ? "/fake/bin/" + exe : null,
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

                return new ProcessResult([.. argv], 0, string.Empty, string.Empty);
            },
            PanelRegistry = Path.Combine(home ?? AiflowPaths.Home(), "panel-attaches-test.json"),
        };
        Cli = tool switch
        {
            CliCatalog.Qwen => new QwenCli(root, Seams),
            CliCatalog.Antigravity => new AntigravityCli(root, Seams),
            _ => throw new ArgumentException("not a CLI of this fake: " + tool, nameof(tool)),
        };
    }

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
        return Tool == CliCatalog.Qwen ? Qwen(argv, sid, line, error) : Antigravity(argv, sid, line, error);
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
