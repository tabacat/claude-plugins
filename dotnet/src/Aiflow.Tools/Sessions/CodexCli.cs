using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// The Codex CLI as a session CLI. A turn is <c>codex exec --json … -</c> (the next one <c>codex exec … resume
/// &lt;thread&gt; -</c>), the prompt on stdin; the interactive conversation is <c>codex resume &lt;thread&gt;</c> with the
/// same settings. Settings go as <c>-c key=value</c> (TOML values): the sandbox (<c>workspace-write</c>, network on, the
/// job folder and the attached folders writable; <c>danger-full-access</c> only for <c>bypassPermissions</c>), no
/// approvals, the model, the effort of the catalogue levels, the context ceiling, the rules of the agent as added
/// developer instructions, the aiflow MCP server and the aiflow hooks.
/// </summary>
public sealed class CodexCli(string root, HostedSeams? seams = null) : HostedCli(root, seams)
{
    public override string Tool => CliCatalog.Codex;

    /// <summary>The program of codex. An npm shim on Windows runs through <c>cmd</c>, whose command line is 8 KB: the
    /// script of the package runs with node instead, so the instructions fit.</summary>
    protected override IReadOnlyList<string>? Program()
    {
        var exe = Seams.Which("codex");
        if (exe is null)
        {
            return null;
        }

        if (OperatingSystem.IsWindows() && Path.GetExtension(exe).ToLowerInvariant() is ".cmd" or ".bat" or ".ps1")
        {
            var dir = Path.GetDirectoryName(exe)!;
            var script = Path.Combine(dir, "node_modules", "@openai", "codex", "bin", "codex.js");
            var node = File.Exists(Path.Combine(dir, "node.exe")) ? Path.Combine(dir, "node.exe") : Seams.Which("node");
            if (File.Exists(script) && node is not null)
            {
                return [node, script];
            }
        }

        return [exe];
    }

    public override IReadOnlyList<string> TurnArgs(JsonObject record)
    {
        List<string> args = ["exec", "--json", "--skip-git-repo-check", "-C", Py.Str(record["cwd"])];
        args.AddRange(Settings(record, exec: true));
        if (Py.AsString(record["thread_id"]) is { Length: > 0 } thread)
        {
            args.AddRange(["resume", thread]);
        }

        args.Add("-");
        return args;
    }

    public override IReadOnlyList<string>? InteractiveArgs(JsonObject record) =>
        Py.AsString(record["thread_id"]) is { Length: > 0 } thread
            ? ["resume", thread, "-C", Py.Str(record["cwd"]), .. Settings(record, exec: false)]
            : null;

    // the -c set of a turn and of the interactive conversation
    private List<string> Settings(JsonObject record, bool exec)
    {
        var sid = Py.Str(record["sid"]);
        var full = Py.AsString(record["mode"]) == "bypassPermissions";
        List<string> args = [];
        void Set(string key, string toml) => args.AddRange(["-c", $"{key}={toml}"]);

        Set("sandbox_mode", Toml(full ? "danger-full-access" : "workspace-write"));
        Set("approval_policy", Toml("never"));
        if (!full)
        {
            Set("sandbox_workspace_write.network_access", "true");
            var roots = new List<string> { HostedSessions.JobDir(sid, Home) };
            roots.AddRange((record["dirs"] as JsonArray ?? []).Select(d => Py.Str(d)).Where(d => d.Length > 0));
            Set("sandbox_workspace_write.writable_roots", "[" + string.Join(", ", roots.Select(Toml)) + "]");
        }

        if (Py.AsString(record["model"]) is { Length: > 0 } model)
        {
            Set("model", Toml(model));
        }

        if (Py.AsString(record["effort"]) is { Length: > 0 } effort
            && (CliCatalog.Find(CliCatalog.Codex)?.Efforts ?? []).Contains(effort))
        {
            Set("model_reasoning_effort", Toml(effort));
        }

        if (Py.Int(record["window"]) is { } window and > 0)
        {
            Set("model_auto_compact_token_limit", window.ToString(CultureInfo.InvariantCulture));
        }

        if (Py.AsString(record["instructions"]) is { Length: > 0 } instructions)
        {
            Set("developer_instructions", Toml(instructions));
        }

        if (Seams.Aiflow() is { Count: > 0 } aiflow)
        {
            Set("mcp_servers.aiflow.command", Toml(aiflow[0]));
            Set("mcp_servers.aiflow.args", "[" + string.Join(", ", aiflow.Skip(1).Append("mcp").Select(Toml)) + "]");
            Set("hooks", Hooks(aiflow));
        }

        if (exec)
        {
            foreach (var dir in (record["dirs"] as JsonArray ?? []).Select(d => Py.Str(d)).Where(d => d.Length > 0))
            {
                args.AddRange(["--add-dir", dir]);
            }
        }

        return args;
    }

    /// <summary>
    /// The aiflow hooks for Codex, as a TOML table: the search guard before and after the shell and the patches, the
    /// amendments inbox after a tool and at the end of a turn, the prompts of the user. Each runs
    /// <c>aiflow hook &lt;name&gt; --cli codex</c>.
    /// </summary>
    public static string Hooks(IReadOnlyList<string> aiflow)
    {
        var exe = string.Join(' ', aiflow.Select(a => a.Contains(' ', StringComparison.Ordinal) ? $"\"{a}\"" : a));
        string Group(string? matcher, params string[] names) =>
            "{" + (matcher is null ? string.Empty : $"matcher = {Toml(matcher)}, ") + "hooks = ["
            + string.Join(", ", names.Select(n => $"{{type = \"command\", command = {Toml($"{exe} hook {n} --cli codex")}}}")) + "]}";
        const string Tools = "Bash|shell|apply_patch|Edit|Write";
        return "{PreToolUse = [" + Group(Tools, "search-guard") + "], "
            + "PostToolUse = [" + Group(null, "inbox") + ", " + Group(Tools, "search-guard") + "], "
            + "UserPromptSubmit = [" + Group(null, "prompt") + "], "
            + "Stop = [" + Group(null, "inbox") + "]}";
    }

    /// <summary>
    /// The instructions of the session: the preamble of Codex, the rules of the aiflow agent and the text of the
    /// launch, also written to <c>&lt;home&gt;/app/&lt;version&gt;/cli/codex/&lt;role&gt;.md</c>.
    /// </summary>
    protected override string Instructions(LaunchSpec spec, string sid)
    {
        var parts = new List<string> { AppFiles.Text(AppFiles.CliPreamble(Tool)).Trim() };
        var agent = spec.Agent is { Length: > 0 } a ? a[(a.IndexOf(':', StringComparison.Ordinal) + 1)..] : null;
        if (agent is not null && AppFiles.AgentRules(agent) is { } rules)
        {
            parts.Add(rules);
        }

        if (spec.System is { Length: > 0 } system)
        {
            parts.Add(system.Trim());
        }

        var text = string.Join("\n\n", parts) + "\n";
        try
        {
            AppFiles.CliInstructions(Tool, agent ?? "coordinator", text, Seams.Home);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the copy is for reading only: the session gets the text itself
        }

        return text;
    }

    /// <summary>A TOML basic string.</summary>
    public static string Toml(string value)
    {
        var b = new StringBuilder("\"");
        foreach (var c in value)
        {
            b.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when c < 0x20 || c == 0x7f => $"\\u{(int)c:X4}",
                _ => c.ToString(),
            });
        }

        return b.Append('"').ToString();
    }
}
