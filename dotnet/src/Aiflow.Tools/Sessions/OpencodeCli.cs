using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// opencode as a session CLI, in a holder (<see cref="HolderCli"/>): the holder runs a private
/// <c>opencode serve</c> (opencode 2: <c>--hostname 127.0.0.1 --port 0</c>; opencode 1: <c>--port 0</c>) and talks to
/// it over HTTP; <c>launch.major</c> picks its adapter. The model, the <c>plan</c> agent for the mode <c>plan</c> and
/// the effort as the variant go with each prompt. The config of the session is <c>&lt;sid&gt;.job/opencode.json</c>,
/// given to the server as <c>OPENCODE_CONFIG</c> (merged over the user's own): the rules file of the session as
/// <c>instructions</c>, the aiflow MCP server, and the permissions: everything is allowed in the working copy, the job
/// folder and the attached folders, any other folder is denied unless the mode is <c>bypassPermissions</c>. Nothing
/// goes into the project or the user's opencode config.
/// </summary>
public sealed class OpencodeCli(string root, HostedSeams? seams = null) : HolderCli(root, seams)
{
    /// <summary>The variable that names the config file of opencode.</summary>
    public const string ConfigVariable = "OPENCODE_CONFIG";

    public override string Tool => CliCatalog.Opencode;

    // the settings planner_context and worker_context are for the windows of Claude Code
    protected override long? OwnWindow => 200_000;

    private string? Exe() => Seams.OpencodeExe is { } exe ? exe() : Opencode.Exe(Seams.Which);

    protected override IReadOnlyList<string>? Program() => Exe() is { } exe ? [exe] : null;

    protected override JsonObject LaunchOf(JsonObject record)
    {
        var exe = Exe() ?? throw new AiflowError(Lang.L("opencode не найден", "opencode is not found"));
        var major = Opencode.Major(exe, Seams.Run);
        if (major < 1)
        {
            throw new AiflowError(Lang.L($"не удалось узнать версию opencode ({exe} --version)",
                $"could not tell the version of opencode ({exe} --version)"));
        }

        IEnumerable<string> argv = major >= 2
            ? [exe, "serve", "--hostname", "127.0.0.1", "--port", "0"]
            : [exe, "serve", "--port", "0"];
        var effort = Py.AsString(record["effort"]) is { Length: > 0 } e && (CliCatalog.Find(Tool)?.Efforts ?? []).Contains(e) ? e : null;
        return new JsonObject
        {
            ["serve_argv"] = new JsonArray([.. argv.Select(a => (JsonNode?)a)]),
            ["cwd"] = record["cwd"]?.DeepClone(),
            ["env"] = TurnEnv(record),
            ["model"] = Py.AsString(record["model"]) is { Length: > 0 } model ? model : null,
            ["agent"] = Py.AsString(record["mode"]) == "plan" ? "plan" : null,
            ["variant"] = effort,
            ["effort"] = effort,
            ["major"] = major,
            ["version"] = Opencode.Version(exe, Seams.Run),
        };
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
