using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// opencode as a session CLI. A turn is <c>opencode run --format json &lt;message&gt;</c> with the prompt on stdin (the
/// short message points at it: a long prompt does not fit a Windows command line), the next one with
/// <c>--session &lt;id&gt;</c>; <c>--model</c>, <c>--agent plan</c> for the mode <c>plan</c>, the effort as
/// <c>--variant</c> when the installed opencode takes it, and the flags of <see cref="Opencode.Private"/> (opencode 2 runs
/// its own server, so it sees the config). The interactive conversation is the TUI <c>opencode -s &lt;id&gt;</c> with the
/// same flags and environment. The config of the session is <c>&lt;sid&gt;.job/opencode.json</c>, given as
/// <c>OPENCODE_CONFIG</c> (merged over the user's own): the rules file of the session as <c>instructions</c>, the aiflow
/// MCP server, and the permissions: everything is allowed in the working copy, the job folder and the attached folders,
/// any other folder is denied unless the mode is <c>bypassPermissions</c>. Nothing goes into the project or the user's
/// opencode config. opencode runs no aiflow hooks: amendments come with the next turn.
/// </summary>
public sealed class OpencodeCli(string root, HostedSeams? seams = null) : HostedCli(root, seams)
{
    /// <summary>The variable that names the config file of opencode.</summary>
    public const string ConfigVariable = "OPENCODE_CONFIG";

    /// <summary>The positional message of a turn: the prompt itself follows it on stdin.</summary>
    public const string Message = "Your message follows this line. Act on it.";

    public override string Tool => CliCatalog.Opencode;

    private string? Exe() => Seams.OpencodeExe is { } exe ? exe() : Opencode.Exe(Seams.Which);

    protected override IReadOnlyList<string>? Program() => Exe() is { } exe ? [exe] : null;

    public override IReadOnlyList<string> TurnArgs(JsonObject record, string prompt)
    {
        var exe = Exe();
        List<string> args = ["run", .. Private(exe), "--format", "json"];
        if (Py.AsString(record["thread_id"]) is { Length: > 0 } thread)
        {
            args.AddRange(["--session", thread]);
        }

        args.AddRange(Common(record));
        if (Py.AsString(record["effort"]) is { Length: > 0 } effort && (CliCatalog.Find(Tool)?.Efforts ?? []).Contains(effort)
            && exe is not null && Opencode.TakesVariant(exe, Seams.Run))
        {
            args.AddRange(["--variant", effort]);
        }

        args.Add(Message);
        return args;
    }

    public override IReadOnlyList<string>? InteractiveArgs(JsonObject record) =>
        Py.AsString(record["thread_id"]) is { Length: > 0 } thread ? [.. Private(Exe()), "-s", thread, .. Common(record)] : null;

    private IReadOnlyList<string> Private(string? exe) => exe is null ? [] : Opencode.Private(exe, Seams.Run);

    // the flags of a turn and of the TUI: the model, the plan agent
    private static List<string> Common(JsonObject record)
    {
        List<string> args = [];
        if (Py.AsString(record["model"]) is { Length: > 0 } model)
        {
            args.AddRange(["--model", model]);
        }

        if (Py.AsString(record["mode"]) == "plan")
        {
            args.AddRange(["--agent", "plan"]);
        }

        return args;
    }

    public override JsonObject TurnEnv(JsonObject record)
    {
        var env = base.TurnEnv(record);
        env[ConfigVariable] = ConfigPath(Py.Str(record["sid"]));
        return env;
    }

    protected override string Instructions(LaunchSpec spec, string sid) => AgentInstructions(spec);

    /// <summary>The config file of the session.</summary>
    public string ConfigPath(string sid) => Path.Combine(HostedSessions.JobDir(sid, Home), "opencode.json");

    protected override void Prepare(JsonObject record)
    {
        var rules = WriteRules(record, "instructions.md");
        PyJson.Write(ConfigPath(Py.Str(record["sid"])), Config(record, rules, Seams.Aiflow()));
    }

    /// <summary>
    /// The config of the session: the rules file <paramref name="rules"/>, the aiflow MCP server and the permissions of
    /// the mode. opencode 1 reads <c>permission</c> with a pattern map for <c>external_directory</c> and
    /// <c>mcp.&lt;name&gt;</c> with <c>enabled</c>; opencode 2 reads <c>permissions</c>, a list of
    /// <c>{action, resource, effect}</c> rules (<c>bash</c> is <c>shell</c>), and <c>mcp.servers.&lt;name&gt;</c> with
    /// <c>disabled</c> (its migration guide, <c>docs/migrate-v1</c>). In both the last matching rule wins.
    /// </summary>
    public JsonObject Config(JsonObject record, string rules, IReadOnlyList<string>? aiflow)
    {
        var v2 = Exe() is { } exe && Opencode.Major(exe, Seams.Run) >= 2;
        var config = new JsonObject
        {
            ["$schema"] = "https://opencode.ai/config.json",
            ["instructions"] = new JsonArray(Slash(rules)),
        };
        if (aiflow is { Count: > 0 })
        {
            var server = new JsonObject
            {
                ["type"] = "local",
                ["command"] = new JsonArray([.. aiflow.Append("mcp").Select(a => (JsonNode?)a)]),
            };
            server[v2 ? "disabled" : "enabled"] = !v2;
            config["mcp"] = v2 ? new JsonObject { ["servers"] = new JsonObject { ["aiflow"] = server } } : new JsonObject { ["aiflow"] = server };
        }

        // the folders outside the working copy: any in the mode bypassPermissions, else the job folder and the attached ones
        List<(string Resource, string Effect)> outside = [];
        if (Py.AsString(record["mode"]) == "bypassPermissions")
        {
            outside.Add(("*", "allow"));
        }
        else
        {
            outside.Add(("*", "deny"));
            foreach (var folder in Dirs(record).Prepend(HostedSessions.JobDir(Py.Str(record["sid"]), Home)))
            {
                var path = Slash(Path.TrimEndingDirectorySeparator(folder));
                outside.AddRange([(path, "allow"), (path + "/*", "allow"), (path + "/**", "allow")]);
            }
        }

        if (v2)
        {
            static JsonObject Rule(string action, string resource, string effect) =>
                new() { ["action"] = action, ["resource"] = resource, ["effect"] = effect };
            config["permissions"] = new JsonArray([
                Rule("edit", "*", "allow"),
                Rule("shell", "*", "allow"),
                Rule("webfetch", "*", "allow"),
                .. outside.Select(o => Rule("external_directory", o.Resource, o.Effect)),
            ]);
            return config;
        }

        JsonNode external = outside is [("*", var all)] ? all : new JsonObject();
        if (external is JsonObject map)
        {
            foreach (var (resource, effect) in outside)
            {
                map[resource] = effect;
            }
        }

        config["permission"] = new JsonObject
        {
            ["edit"] = "allow",
            ["bash"] = "allow",
            ["webfetch"] = "allow",
            ["external_directory"] = external,
        };
        return config;
    }

    // the patterns and paths of opencode take forward slashes
    private static string Slash(string path) => path.Replace('\\', '/');
}
