using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// Antigravity CLI (<c>agy</c>) as a session CLI. A turn is <c>agy -p &lt;prompt&gt; --output-format stream-json</c>
/// (the next one with <c>--conversation &lt;id&gt;</c>); the interactive conversation is <c>agy --conversation &lt;id&gt;</c>
/// with the same flags. The job folder and the attached folders are added (<c>--add-dir</c>); <c>--settings</c> names a
/// file of the session that marks the working folder trusted for this run. No approvals: <c>plan</c> runs as
/// <c>--mode plan</c>, every other mode with <c>--dangerously-skip-permissions</c>. The rules of the agent open the
/// prompt of the first turn (the conversation keeps them), or, when they are too long for a command line, the prompt
/// names their file <c>&lt;sid&gt;.job/aiflow-rules.md</c>. The aiflow hooks and MCP server are the group <c>aiflow</c>
/// of <c>&lt;cwd&gt;/.agents/hooks.json</c> and <c>mcp_config.json</c>, merged into the files (other groups kept) and
/// kept out of the commits of the task through <c>info/exclude</c>.
/// </summary>
public sealed class AntigravityCli(string root, HostedSeams? seams = null) : HostedCli(root, seams)
{
    /// <summary>The name of the group of aiflow in the hooks and MCP files of the project.</summary>
    public const string Group = "aiflow";

    /// <summary>The tools of Antigravity the search guard and the write fence see: the shell and the file writes.</summary>
    public const string GuardedTools = "run_command|write_file|edit_file";

    /// <summary>The longest rules put into the first prompt; longer ones are read from their file.</summary>
    public const int InlineRules = 24_000;

    public override string Tool => CliCatalog.Antigravity;

    protected override bool PromptInArgs => true;

    protected override IReadOnlyList<string>? Program() => Seams.Which("agy") is { } exe ? [exe] : null;

    public override IReadOnlyList<string> TurnArgs(JsonObject record, string prompt)
    {
        var text = Py.AsString(record["thread_id"]) is { Length: > 0 } ? prompt : FirstPrompt(record, prompt);
        List<string> args = ["-p", text, "--output-format", "stream-json"];
        args.AddRange(Common(record));
        return args;
    }

    public override IReadOnlyList<string>? InteractiveArgs(JsonObject record) =>
        Py.AsString(record["thread_id"]) is { Length: > 0 } ? Common(record) : null;

    // the flags of a turn and of the interactive conversation
    private List<string> Common(JsonObject record)
    {
        var sid = Py.Str(record["sid"]);
        List<string> args = [];
        if (Py.AsString(record["thread_id"]) is { Length: > 0 } thread)
        {
            args.AddRange(["--conversation", thread]);
        }

        if (Py.AsString(record["model"]) is { Length: > 0 } model)
        {
            args.AddRange(["--model", model]);
        }

        if (Py.AsString(record["effort"]) is { Length: > 0 } effort && (CliCatalog.Find(Tool)?.Efforts ?? []).Contains(effort))
        {
            args.AddRange(["--effort", effort]);
        }

        args.AddRange(Py.AsString(record["mode"]) == "plan" ? ["--mode", "plan"] : ["--dangerously-skip-permissions"]);
        args.AddRange(["--add-dir", HostedSessions.JobDir(sid, Home)]);
        foreach (var dir in Dirs(record))
        {
            args.AddRange(["--add-dir", dir]);
        }

        args.AddRange(["--settings", SettingsPath(sid)]);
        return args;
    }

    // the prompt of the first turn: the rules first, or the file to read first when they are long
    private string FirstPrompt(JsonObject record, string prompt)
    {
        var rules = Py.AsString(record["instructions"])?.Trim() ?? string.Empty;
        if (rules.Length == 0)
        {
            return prompt;
        }

        var head = rules.Length <= InlineRules
            ? "<aiflow-instructions>\n" + rules + "\n</aiflow-instructions>"
            : $"Your instructions are in the file {RulesPath(Py.Str(record["sid"]))}. Read the whole file first and follow it for the "
                + "whole conversation.";
        return head + "\n\n" + prompt;
    }

    protected override string Instructions(LaunchSpec spec, string sid) => AgentInstructions(spec);

    /// <summary>The settings file of the session.</summary>
    public string SettingsPath(string sid) => Path.Combine(HostedSessions.JobDir(sid, Home), "settings.json");

    /// <summary>The rules of the session as a file.</summary>
    public string RulesPath(string sid) => Path.Combine(HostedSessions.JobDir(sid, Home), "aiflow-rules.md");

    protected override void Prepare(JsonObject record)
    {
        var sid = Py.Str(record["sid"]);
        var cwd = Py.Str(record["cwd"]);
        Directory.CreateDirectory(HostedSessions.JobDir(sid, Home));
        PyJson.Write(SettingsPath(sid), new JsonObject { ["trustedWorkspaces"] = new JsonArray(cwd) });
        File.WriteAllText(RulesPath(sid), Py.Str(Py.Or(record["instructions"], JsonValue.Create(string.Empty))));
        if (Seams.Aiflow() is not { Count: > 0 } aiflow || !Directory.Exists(cwd))
        {
            return;
        }

        var folder = Path.Combine(cwd, ".agents");
        Directory.CreateDirectory(folder);
        Merge(Path.Combine(folder, "hooks.json"), file => file[Group] = Hooks(aiflow));
        Merge(Path.Combine(folder, "mcp_config.json"), file =>
        {
            if (file["mcpServers"] is not JsonObject servers)
            {
                file["mcpServers"] = servers = [];
            }

            servers[Group] = new JsonObject
            {
                ["command"] = aiflow[0],
                ["args"] = new JsonArray([.. aiflow.Skip(1).Append("mcp").Select(a => (JsonNode?)a)]),
            };
        });
        Exclude(cwd, ".agents/hooks.json");
        Exclude(cwd, ".agents/mcp_config.json");
    }

    /// <summary>
    /// The group of aiflow in <c>.agents/hooks.json</c>: the search guard before and after the shell and the file writes,
    /// the amendments inbox after a tool and at the end of a turn, the prompts of the user (<c>PreInvocation</c>). Each
    /// runs <c>aiflow hook &lt;name&gt; --cli antigravity</c>, which has no opinion outside an aiflow session.
    /// </summary>
    public JsonObject Hooks(IReadOnlyList<string> aiflow)
    {
        JsonArray Groups(string? matcher, params string[] names) => [.. names.Select(name =>
        {
            var group = new JsonObject();
            if (matcher is not null)
            {
                group["matcher"] = matcher;
            }

            group["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = HookCommand(aiflow, name), ["timeout"] = 30 });
            return (JsonNode?)group;
        })];

        var post = Groups(null, "inbox");
        post.Add(Groups(GuardedTools, "search-guard")[0]!.DeepClone());
        return new JsonObject
        {
            ["PreToolUse"] = Groups(GuardedTools, "search-guard"),
            ["PostToolUse"] = post,
            ["PreInvocation"] = Groups(null, "prompt"),
            ["Stop"] = Groups(null, "inbox"),
        };
    }

    // reads a JSON file of the project (missing or damaged: empty), changes it and writes it back
    private static void Merge(string path, Action<JsonObject> change)
    {
        JsonObject file;
        try
        {
            file = File.Exists(path) && PyJson.Read(path) is JsonObject read ? read : [];
        }
        catch (System.Text.Json.JsonException)
        {
            file = [];
        }

        var before = file.ToJsonString();
        change(file);
        if (file.ToJsonString() != before || !File.Exists(path))
        {
            PyJson.Write(path, file);
        }
    }

    /// <summary>
    /// Keeps <paramref name="file"/> (relative to the working copy <paramref name="cwd"/>) out of the commits: a line in
    /// <c>info/exclude</c> of the repository, unless the project tracks the file (then the preamble tells the agent not to
    /// stage its change).
    /// </summary>
    public void Exclude(string cwd, string file)
    {
        if (Seams.Run(["git", "-C", cwd, "ls-files", "--error-unmatch", file], cwd, 30, null).ExitCode == 0)
        {
            return;
        }

        var common = Seams.Run(["git", "-C", cwd, "rev-parse", "--git-common-dir"], cwd, 30, null);
        if (common.ExitCode != 0 || common.Stdout.Trim() is not { Length: > 0 } dir)
        {
            return; // not a repository: nothing is committed
        }

        var exclude = Path.Combine(Path.GetFullPath(Path.Combine(cwd, dir)), "info", "exclude");
        var line = "/" + file;
        var lines = File.Exists(exclude) ? File.ReadAllLines(exclude) : [];
        if (lines.Any(l => l.Trim() == line))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
        var text = File.Exists(exclude) ? File.ReadAllText(exclude) : string.Empty;
        File.WriteAllText(exclude, text + (text.Length > 0 && !text.EndsWith('\n') ? "\n" : string.Empty) + line + "\n");
    }
}
