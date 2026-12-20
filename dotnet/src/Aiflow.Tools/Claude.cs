using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary>The background sessions of Claude Code, as the queue uses them (the methods of <c>Claude</c> with Python's names).</summary>
public interface IClaude
{
    /// <summary><c>agents()</c>: the sessions of the project by their short id (<c>claude agents --json</c>).</summary>
    IReadOnlyDictionary<string, JsonObject> Agents();

    /// <summary>
    /// <c>launch</c>: starts a background session; returns its short id (null on failure) and the output of claude.
    /// <paramref name="window"/> is the context window in tokens (0: the default); a null <paramref name="prompt"/>
    /// starts the session without a model turn; <paramref name="system"/> is added to the system prompt. A null
    /// <paramref name="agent"/> starts the plain Claude Code session (no <c>--agent</c>). Each of
    /// <paramref name="dirs"/> is an <c>--add-dir</c>: a folder outside the working copy the session may use.
    /// </summary>
    (string? Sid, string Output) Launch(string? agent, string name, string? prompt, string? model = null, string? effort = null,
        string? mode = null, string? worktree = null, long window = 0, string? system = null, IReadOnlyList<string>? dirs = null);

    /// <summary>
    /// <c>resume</c>: wakes the session <paramref name="sessionId"/> with <paramref name="prompt"/> in the folder
    /// <paramref name="cwd"/> (the project root when it does not exist), with the model and effort it had. A null
    /// <paramref name="prompt"/> brings the conversation back without a model turn. <paramref name="dirs"/>: as in
    /// <see cref="Launch"/>.
    /// </summary>
    (string? Sid, string Output) Resume(string sessionId, string? prompt, string? mode = null, string? cwd = null,
        string? model = null, string? effort = null, long window = 0, string? name = null, IReadOnlyList<string>? dirs = null);

    /// <summary><c>logs</c>: the end of the session's log (6000 characters).</summary>
    string Logs(string sid);

    /// <summary><c>stop</c>.</summary>
    bool Stop(string sid);

    /// <summary>
    /// <c>attached</c>: where the session is open (<c>claude attach &lt;sid&gt;</c> runs): nowhere, only in panel consoles
    /// (<see cref="PanelAttaches"/>) or in an external terminal.
    /// </summary>
    Attachment Attached(string sid);

    /// <summary><c>rm</c>.</summary>
    bool Rm(string sid);
}

/// <summary><c>Claude</c> of <c>aiflow_tools.py</c>: the <c>claude</c> program.</summary>
public sealed partial class Claude : IClaude
{
    private static readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyDictionary<string, JsonObject> Sessions)> Recent = new();

    private readonly RunProcess _run;
    private readonly TimeProvider _clock;

    /// <summary>
    /// <paramref name="bin"/> is the path of claude; <paramref name="run"/> replaces <see cref="ProcessRunner.Default"/>,
    /// <paramref name="env"/> replaces <see cref="ClaudeEnv.Env"/>.
    /// </summary>
    public Claude(string root, string bin, RunProcess? run = null, IReadOnlyDictionary<string, string>? env = null,
        TimeProvider? clock = null)
    {
        Root = root;
        Bin = bin;
        Env = env ?? ClaudeEnv.Env();
        _run = run ?? ProcessRunner.Default;
        _clock = clock ?? TimeProvider.System;
    }

    public string Root { get; }

    public string Bin { get; }

    public IReadOnlyDictionary<string, string> Env { get; }

    /// <summary><c>Claude(root)</c>: claude from PATH (<see cref="ProcessRunner.Need"/>).</summary>
    public static Claude Create(string root) => new(root, ProcessRunner.Need("claude"));

    /// <summary>
    /// <c>settled_session</c>: a session that ended its turn (status <c>idle</c>) but called itself <c>working</c> (it
    /// waits for something outside) has finished its turn for the queue: <c>state</c> <c>done</c>,
    /// <c>said_working</c> true. Other sessions come back as they are.
    /// </summary>
    public static JsonObject SettledSession(JsonObject e)
    {
        if (Py.AsString(e["state"]) == "working" && Py.AsString(e["status"]) == "idle")
        {
            var copy = (JsonObject)e.DeepClone();
            copy["state"] = "done";
            copy["said_working"] = true;
            return copy;
        }

        return e;
    }

    /// <summary>
    /// <c>recent_agents</c>: the last answer of <c>claude agents</c> for the project in this process (when, sessions);
    /// null when there was none.
    /// </summary>
    public static (DateTimeOffset At, IReadOnlyDictionary<string, JsonObject> Sessions)? RecentAgents(string root) =>
        Recent.TryGetValue(AgentsKey(root), out var hit) ? hit : null;

    public IReadOnlyDictionary<string, JsonObject> Agents()
    {
        var p = _run([Bin, "agents", "--json", "--all", "--cwd", Root], Root, 60, Env);
        if (p.ExitCode != 0)
        {
            throw new AiflowError("claude agents --json: " + Head(Or(p.Stderr, p.Stdout).Trim(), 300));
        }

        var text = p.Stdout.Trim();
        var start = text.IndexOf('[', StringComparison.Ordinal);
        var data = start >= 0 ? PyJson.Parse(text[start..]) : new JsonArray();
        var output = new Dictionary<string, JsonObject>();
        if (data is JsonArray items)
        {
            foreach (var e in items.OfType<JsonObject>())
            {
                if (Py.Truthy(e["id"]))
                {
                    output[Py.Str(e["id"])] = SettledSession(e);
                }
            }
        }

        Recent[AgentsKey(Root)] = (Time.Now(_clock), output);
        return output;
    }

    public (string? Sid, string Output) Launch(string? agent, string name, string? prompt, string? model = null,
        string? effort = null, string? mode = null, string? worktree = null, long window = 0, string? system = null,
        IReadOnlyList<string>? dirs = null)
    {
        var cmd = new List<string> { Bin, "--bg" };
        AddDirs(cmd, dirs);
        if (agent is not null)
        {
            cmd.AddRange(["--agent", agent]);
        }

        cmd.AddRange(["--name", name, "--settings", ClaudeEnv.SessionSettings]);
        if (window != 0)
        {
            cmd.AddRange(["--autocompact", window.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }

        if (!string.IsNullOrEmpty(worktree))
        {
            // a working copy of its own per task (.claude/worktrees/<id>); a new launch with the same name takes it again
            cmd.AddRange(["--worktree", worktree]);
        }

        AddOptions(cmd, mode, model, effort);
        if (!string.IsNullOrEmpty(system))
        {
            cmd.AddRange(["--append-system-prompt", system]);
        }

        if (prompt is not null)
        {
            cmd.Add(prompt);
        }

        var p = _run(cmd, Root, 180, Env);
        var output = p.Stdout + p.Stderr;
        return (p.ExitCode == 0 ? ShortId(output) : null, output.Trim());
    }

    public (string? Sid, string Output) Resume(string sessionId, string? prompt, string? mode = null, string? cwd = null,
        string? model = null, string? effort = null, long window = 0, string? name = null, IReadOnlyList<string>? dirs = null)
    {
        var cmd = new List<string> { Bin, "--resume", sessionId, "--bg" };
        AddDirs(cmd, dirs);
        cmd.AddRange(["--settings", ClaudeEnv.SessionSettings]);
        if (!string.IsNullOrEmpty(name))
        {
            // without a name Claude Code names the resumed session after the topic, and the task's tab is lost
            cmd.AddRange(["--name", name]);
        }

        if (window != 0)
        {
            cmd.AddRange(["--autocompact", window.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }

        AddOptions(cmd, mode, model, effort);
        var where = !string.IsNullOrEmpty(cwd) && Directory.Exists(cwd) ? cwd : Root;
        if (prompt is not null)
        {
            cmd.Add(prompt);
        }

        var p = _run(cmd, where, 180, Env);
        var output = p.Stdout + p.Stderr;
        return (p.ExitCode == 0 ? ShortId(output) : null, output.Trim());
    }

    public string Logs(string sid)
    {
        var stdout = _run([Bin, "logs", sid], Root, 30, Env).Stdout;
        return stdout.Length > 6000 ? stdout[^6000..] : stdout;
    }

    public bool Stop(string sid) => _run([Bin, "stop", sid], Root, 60, Env).ExitCode == 0;

    public Attachment Attached(string sid) => AttachProbe.Find(sid, PanelAttaches.Pids(PanelAttaches.DefaultPath(), sid));

    public bool Rm(string sid) => _run([Bin, "rm", sid], Root, 60, Env).ExitCode == 0;

    internal static string Head(string s, int n) => s.Length <= n ? s : s[..n];

    internal static string Or(string a, string b) => a.Length > 0 ? a : b;

    private static void AddOptions(List<string> cmd, string? mode, string? model, string? effort)
    {
        if (!string.IsNullOrEmpty(mode))
        {
            cmd.AddRange(["--permission-mode", mode]);
        }

        if (!string.IsNullOrEmpty(model))
        {
            cmd.AddRange(["--model", model]);
        }

        if (!string.IsNullOrEmpty(effort))
        {
            cmd.AddRange(["--effort", effort]);
        }
    }

    // --add-dir is variadic and swallows every following token up to the next option: the callers put it early,
    // right before another option (--name, --agent, --settings), never right before the positional prompt
    private static void AddDirs(List<string> cmd, IReadOnlyList<string>? dirs)
    {
        foreach (var dir in dirs ?? [])
        {
            cmd.AddRange(["--add-dir", dir]);
        }
    }

    private static string? ShortId(string output)
    {
        var m = ShortIdRegex().Match(output);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string AgentsKey(string root) => ClaudeEnv.NormCase(Path.GetFullPath(root));

    [GeneratedRegex(@"backgrounded\W+([0-9A-Za-z]{6,})", RegexOptions.CultureInvariant)]
    private static partial Regex ShortIdRegex();
}
