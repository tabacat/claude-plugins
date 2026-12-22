using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// The Codex CLI as a session CLI, in a holder (<see cref="HolderCli"/>): the holder runs a private
/// <c>codex app-server</c> and talks JSON-RPC with it on stdio. The settings go ready in <c>launch.codex</c>: the params
/// of <c>thread/start</c> / <c>thread/resume</c> (the folder, the model, the sandbox, the approval policy, the rules of
/// the agent as developer instructions, and <c>config</c> with typed values under dotted keys: the network and the
/// writable roots of the sandbox, the context ceiling, the aiflow MCP server and the aiflow hooks) and the extras of
/// <c>turn/start</c> (the effort of the catalogue levels). The sandbox is <c>workspace-write</c> with the approval policy
/// <c>on-request</c>: codex asks before it leaves the sandbox, and the session waits for a human;
/// <c>bypassPermissions</c> is <c>danger-full-access</c> with no approvals.
/// </summary>
public sealed partial class CodexCli(string root, HostedSeams? seams = null) : HolderCli(root, seams)
{
    /// <summary>The <c>launch.harness</c> of a codex session.</summary>
    public const string HarnessName = "codex";

    public override string Tool => CliCatalog.Codex;

    /// <summary>The program of codex; null when it is not installed.</summary>
    protected override IReadOnlyList<string>? Program() => Seams.Which("codex") is { } exe ? ProgramOf(exe, Seams.Which) : null;

    /// <summary>
    /// The program of the codex found at <paramref name="exe"/>. An npm shim on Windows runs through <c>cmd</c>: the
    /// script of the package runs with node instead, so the holder starts a real process and can stop it.
    /// </summary>
    public static IReadOnlyList<string> ProgramOf(string exe, Func<string, string?> which) =>
        NpmScript(exe, "codex", "@openai/codex", Path.Combine("bin", "codex.js"), which);

    protected override JsonObject LaunchOf(JsonObject record)
    {
        var program = Program() ?? throw new AiflowError(Lang.L("codex не найден", "codex is not found"));
        var cwd = JsonRead.Str(record["cwd"]);
        var version = Version(program, cwd);
        var effort = Effort(JsonRead.AsString(record["effort"]));
        var thread = Thread(record);
        return new JsonObject
        {
            ["harness"] = HarnessName,
            ["serve_argv"] = Strings([.. program, "app-server"]),
            ["cwd"] = cwd,
            ["env"] = TurnEnv(record),
            ["model"] = JsonRead.AsString(record["model"]) is { Length: > 0 } model ? model : null,
            ["effort"] = effort,
            ["major"] = Major(version),
            ["version"] = version,
            ["codex"] = new JsonObject
            {
                ["thread"] = thread,
                ["turn"] = effort is null ? new JsonObject() : new JsonObject { ["effort"] = effort },
            },
        };
    }

    /// <summary>
    /// The params of <c>thread/start</c> and <c>thread/resume</c> for the session of <paramref name="record"/>: the folder,
    /// the model, the sandbox and the approval policy of the mode, the instructions and the config.
    /// </summary>
    public JsonObject Thread(JsonObject record)
    {
        var sid = JsonRead.Str(record["sid"]);
        var full = JsonRead.AsString(record["mode"]) == "bypassPermissions";
        var config = new JsonObject();
        if (!full)
        {
            config["sandbox_workspace_write.network_access"] = true;
            config["sandbox_workspace_write.writable_roots"] = Strings(Dirs(record).Prepend(HostedSessions.JobDir(sid, Home)));
        }

        if (JsonRead.Int(record["window"]) is { } window and > 0)
        {
            config["model_auto_compact_token_limit"] = window;
        }

        if (Seams.Aiflow() is { Count: > 0 } aiflow)
        {
            config["mcp_servers.aiflow.command"] = aiflow[0];
            config["mcp_servers.aiflow.args"] = Strings(aiflow.Skip(1).Append("mcp"));
            config["hooks"] = Hooks(aiflow);
        }

        var thread = new JsonObject
        {
            ["cwd"] = JsonRead.Str(record["cwd"]),
            ["sandbox"] = full ? "danger-full-access" : "workspace-write",
            ["approvalPolicy"] = full ? "never" : "on-request",
            ["config"] = config,
        };
        if (JsonRead.AsString(record["model"]) is { Length: > 0 } model)
        {
            thread["model"] = model;
        }

        if (JsonRead.AsString(record["instructions"]) is { Length: > 0 } instructions)
        {
            thread["developerInstructions"] = instructions;
        }

        return thread;
    }

    /// <summary>
    /// The launch of one read-only reviewer turn (<c>aiflow-holder once</c>) in the review checkout <paramref name="cwd"/>:
    /// a new thread that is not kept (<c>ephemeral</c>), the sandbox <c>read-only</c> and no approvals.
    /// </summary>
    public static JsonObject ReviewLaunch(IReadOnlyList<string> program, string model, string effort, string cwd)
    {
        var level = Effort(effort);
        var thread = new JsonObject
        {
            ["cwd"] = cwd,
            ["sandbox"] = "read-only",
            ["approvalPolicy"] = "never",
            ["ephemeral"] = true,
        };
        if (model.Length > 0)
        {
            thread["model"] = model;
        }

        return new JsonObject
        {
            ["harness"] = HarnessName,
            ["serve_argv"] = Strings([.. program, "app-server"]),
            ["cwd"] = cwd,
            ["model"] = model.Length > 0 ? model : null,
            ["effort"] = level,
            ["major"] = 0,
            ["codex"] = new JsonObject
            {
                ["thread"] = thread,
                ["turn"] = level is null ? new JsonObject() : new JsonObject { ["effort"] = level },
            },
        };
    }

    /// <summary>
    /// The aiflow hooks for Codex, as the JSON of its <c>hooks</c> table: the search guard before and after the shell and
    /// the patches, the amendments inbox after a tool and at the end of a turn, the prompts of the user. Each runs
    /// <c>aiflow hook &lt;name&gt; --cli codex</c>.
    /// </summary>
    public static JsonObject Hooks(IReadOnlyList<string> aiflow)
    {
        var exe = string.Join(' ', aiflow.Select(a => a.Contains(' ', StringComparison.Ordinal) ? $"\"{a}\"" : a));
        JsonObject Group(string? matcher, params string[] names)
        {
            var group = new JsonObject();
            if (matcher is not null)
            {
                group["matcher"] = matcher;
            }

            group["hooks"] = new JsonArray([.. names.Select(n => (JsonNode?)new JsonObject
            {
                ["type"] = "command",
                ["command"] = $"{exe} hook {n} --cli codex",
            })]);
            return group;
        }

        const string Tools = "Bash|shell|apply_patch|Edit|Write";
        return new JsonObject
        {
            ["PreToolUse"] = new JsonArray(Group(Tools, "search-guard")),
            ["PostToolUse"] = new JsonArray(Group(null, "inbox"), Group(Tools, "search-guard")),
            ["UserPromptSubmit"] = new JsonArray(Group(null, "prompt")),
            ["Stop"] = new JsonArray(Group(null, "inbox")),
        };
    }

    /// <summary>
    /// The instructions of the session: the preamble of Codex, the rules of the aiflow agent and the text of the
    /// launch, also written to <c>&lt;home&gt;/app/&lt;version&gt;/cli/codex/&lt;role&gt;.md</c>.
    /// </summary>
    protected override string Instructions(LaunchSpec spec, string sid) => AgentInstructions(spec);

    /// <summary>The major version of a <c>codex --version</c> text (<c>codex-cli 0.179.0</c> → 0); 0 when it has none.</summary>
    public static int Major(string? version) =>
        version is not null && VersionNumber().Match(version) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var major)
            ? major
            : 0;

    // the full `codex --version` text, for the errors of the holder; null when codex does not answer
    private string? Version(IReadOnlyList<string> program, string cwd)
    {
        try
        {
            var r = Seams.Run([.. program, "--version"], Directory.Exists(cwd) ? cwd : Root, 30, null);
            return r.ExitCode == 0 && r.Stdout.Trim() is { Length: > 0 } text ? text.Split('\n')[0].Trim() : null;
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or RunTimeoutException)
        {
            return null;
        }
    }

    // an effort of the catalogue levels of codex, else none
    private static string? Effort(string? effort) =>
        effort is { Length: > 0 } && (CliCatalog.Find(CliCatalog.Codex)?.Efforts ?? []).Contains(effort) ? effort : null;

    private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode?)v)]);

    [GeneratedRegex(@"(\d+)\.\d+")]
    private static partial Regex VersionNumber();
}
