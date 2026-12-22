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

    /// <summary>
    /// The variables of every opencode process of a review: opencode loads no config, plugins or instruction files of the
    /// working copy (the first name is of opencode 1, the second of opencode 2).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> ReviewerVariables = new Dictionary<string, string>
    {
        ["OPENCODE_DISABLE_PROJECT_CONFIG"] = "1",
        ["OPENCODE_CONFIG_PROJECT_DISABLE"] = "1",
    };

    public override string Tool => CliCatalog.Opencode;

    // the settings planner_context and worker_context are for the windows of Claude Code
    protected override long? OwnWindow => 200_000;

    private string? Exe() => Seams.OpencodeExe is { } exe ? exe() : Opencode.Exe(Seams.Which);

    protected override IReadOnlyList<string>? Program() => Exe() is { } exe ? [exe] : null;

    // the program and its major version, or why there is none
    private (string Exe, int Major) Server()
    {
        var exe = Exe() ?? throw new AiflowError(Lang.L("opencode не найден", "opencode is not found"));
        var major = Opencode.Major(exe, Seams.Run);
        if (major < 1)
        {
            throw new AiflowError(Lang.L($"не удалось узнать версию opencode ({exe} --version)",
                $"could not tell the version of opencode ({exe} --version)"));
        }

        return (exe, major);
    }

    private static JsonArray ServeArgv(string exe, int major)
    {
        IEnumerable<string> argv = major >= 2
            ? [exe, "serve", "--hostname", "127.0.0.1", "--port", "0"]
            : [exe, "serve", "--port", "0"];
        return new JsonArray([.. argv.Select(a => (JsonNode?)a)]);
    }

    protected override JsonObject LaunchOf(JsonObject record)
    {
        var (exe, major) = Server();
        var effort = JsonRead.AsString(record["effort"]) is { Length: > 0 } e && (CliCatalog.Find(Tool)?.Efforts ?? []).Contains(e) ? e : null;
        return new JsonObject
        {
            ["serve_argv"] = ServeArgv(exe, major),
            ["cwd"] = record["cwd"]?.DeepClone(),
            ["env"] = TurnEnv(record),
            ["model"] = JsonRead.AsString(record["model"]) is { Length: > 0 } model ? model : null,
            ["agent"] = JsonRead.AsString(record["mode"]) == "plan" ? "plan" : null,
            ["variant"] = effort,
            ["effort"] = effort,
            ["major"] = major,
            ["version"] = Opencode.Version(exe, Seams.Run),
        };
    }

    public override JsonObject TurnEnv(JsonObject record)
    {
        var env = base.TurnEnv(record);
        env[ConfigVariable] = ConfigPath(JsonRead.Str(record["sid"]));
        return env;
    }

    protected override string Instructions(LaunchSpec spec, string sid) => AgentInstructions(spec);

    /// <summary>The config file of the session.</summary>
    public string ConfigPath(string sid) => Path.Combine(HostedSessions.JobDir(sid, Home), "opencode.json");

    protected override void Prepare(JsonObject record)
    {
        var rules = WriteRules(record, "instructions.md");
        AiflowJson.Write(ConfigPath(JsonRead.Str(record["sid"])), Config(record, rules, Seams.Aiflow()));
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
        if (JsonRead.AsString(record["mode"]) == "bypassPermissions")
        {
            outside.Add(("*", "allow"));
        }
        else
        {
            outside.Add(("*", "deny"));
            foreach (var folder in Dirs(record).Prepend(HostedSessions.JobDir(JsonRead.Str(record["sid"]), Home)))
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

    /// <summary>
    /// The reviewer in a holder: <c>aiflow-&lt;name&gt;.md</c> (its instructions) and <c>opencode.json</c> (the agent
    /// <c>aiflow-&lt;name&gt;</c> over the user's own <c>OPENCODE_CONFIG</c>, see <see cref="ReviewerConfig"/>) in the job
    /// folder of the session; the launch runs the server with that config, without the project's own
    /// (<see cref="ReviewerVariables"/>), and every prompt with the agent, the model and the effort as the variant.
    /// </summary>
    public override JsonObject? ReviewerLaunch(ReviewerSpec spec)
    {
        var (exe, major) = Server();
        var job = HostedSessions.JobDir(spec.Sid, Home);
        Directory.CreateDirectory(job);
        var prompt = Path.Combine(job, spec.Agent + ".md");
        File.WriteAllText(prompt, spec.Instructions.Replace("\r\n", "\n", StringComparison.Ordinal), new System.Text.UTF8Encoding(false));
        var config = ReviewerConfig(UserConfig(spec.UserEnv?.GetValueOrDefault(ConfigVariable)), spec.Agent, prompt, spec.Instructions, spec.Folders, job, major >= 2);
        var path = Path.Combine(job, "opencode.json");
        AiflowJson.Write(path, config);
        var env = new JsonObject();
        foreach (var (k, v) in spec.Env.Concat(ReviewerVariables))
        {
            env[k] = v;
        }

        env[ConfigVariable] = path;
        var effort = spec.Effort.Length > 0 ? spec.Effort : null;
        return new JsonObject
        {
            ["serve_argv"] = ServeArgv(exe, major),
            ["cwd"] = spec.Cwd,
            ["env"] = env,
            ["model"] = spec.Model.Length > 0 ? spec.Model : null,
            ["agent"] = spec.Agent,
            ["variant"] = effort,
            ["effort"] = effort,
            ["major"] = major,
        };
    }

    /// <summary>The config of the file <paramref name="path"/> (the user's <c>OPENCODE_CONFIG</c>); empty when it cannot be read.</summary>
    public static JsonObject UserConfig(string? path)
    {
        if (path is not { Length: > 0 })
        {
            return [];
        }

        try
        {
            return AiflowJson.Parse(File.ReadAllText(path, System.Text.Encoding.UTF8)) as JsonObject ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// The permission of the reviewer on opencode 1: it only reads. <paramref name="folders"/>: the attached folders it
    /// may read outside the repository (<c>external_directory</c>); edit and bash stay denied there too.
    /// </summary>
    public static JsonObject ReviewerPermission(IReadOnlyList<string>? folders = null)
    {
        var bash = new JsonObject();
        foreach (var (pattern, effect) in ReviewerCommands)
        {
            bash[pattern] = effect;
        }

        var output = new JsonObject
        {
            ["edit"] = "deny",
            ["webfetch"] = "deny",
            ["task"] = "deny",
            ["bash"] = bash,
        };
        if (folders is { Count: > 0 })
        {
            // the folder itself and everything below it
            var outside = new JsonObject();
            foreach (var folder in folders)
            {
                var path = Slash(Path.TrimEndingDirectorySeparator(folder));
                outside[path] = "allow";
                outside[path + "/**"] = "allow";
            }

            output["external_directory"] = outside;
        }

        return output;
    }

    /// <summary>
    /// The shell rules of the reviewer for both versions of opencode, in their order (the last match wins): everything is
    /// denied, the read-only commands are allowed as whole words, then the forms of them that do more than print are denied.
    /// </summary>
    public static readonly IReadOnlyList<(string Pattern, string Effect)> ReviewerCommands = ReviewerRules();

    private static List<(string Pattern, string Effect)> ReviewerRules()
    {
        List<(string Pattern, string Effect)> rules = [("*", "deny")];
        foreach (var command in new[] { "git diff", "git log", "git show", "gh pr view", "gh pr diff" })
        {
            rules.AddRange([(command, "allow"), (command + " *", "allow")]);
        }

        // these keep the allowed commands to printing. opencode (1 and 2) splits a chain of commands itself and compares the
        // text of each command as it is written: every part needs its own allow, so the separators need no rule. No rule for
        // a backslash alone either: opencode reads it as a slash, and every path would match
        rules.AddRange(new[] { "--output", ">", "$", "`", "{" }.Select(part => ($"*{part}*", "deny")));
        rules.AddRange(from start in new[] { "-", "--", "--o", "--ou", "--out", "--outp", "--outpu" }
                       from quote in new[] { "\"", "'", "\\" }
                       select ($"*{start}{quote}*", "deny"));
        return rules;
    }

    /// <summary>
    /// The config of the reviewer over the user's <paramref name="user"/>. opencode 1: <c>agent.&lt;agent&gt;</c> with
    /// <c>prompt</c> <c>{file:…}</c>, <c>mode: primary</c> and the map <see cref="ReviewerPermission"/>. opencode 2 (its
    /// <c>docs/migrate-v1</c>): <c>agents.&lt;agent&gt;</c> with <c>system</c> (the text: the docs do not promise
    /// <c>{file:…}</c> there), <c>mode: primary</c> and <c>permissions</c>, a list of <c>{action, resource, effect}</c>
    /// where the last match wins: edit, webfetch and subagents denied, the shell by <see cref="ReviewerCommands"/>, any
    /// folder outside the working copy denied but the attached ones and the job folder <paramref name="job"/>.
    /// </summary>
    public static JsonObject ReviewerConfig(JsonObject user, string agent, string promptFile, string instructions,
        IReadOnlyList<string> folders, string job, bool v2)
    {
        var config = (JsonObject)user.DeepClone();
        var key = v2 ? "agents" : "agent";
        if (config[key] is not JsonObject agents)
        {
            if (config.ContainsKey(key) && config[key] is not null)
            {
                throw new AiflowError($"OPENCODE_CONFIG: \"{key}\" is not an object");
            }

            agents = [];
            config[key] = agents;
        }

        const string Description = "Read-only ревьюер pull request'ов aiflow. Возвращает только JSON.";
        if (!v2)
        {
            agents[agent] = new JsonObject
            {
                ["description"] = Description,
                ["mode"] = "primary",
                ["prompt"] = "{file:" + Slash(promptFile) + "}",
                ["permission"] = ReviewerPermission(folders),
            };
            return config;
        }

        static JsonObject Rule(string action, string resource, string effect) =>
            new() { ["action"] = action, ["resource"] = resource, ["effect"] = effect };
        var rules = new JsonArray
        {
            Rule("edit", "*", "deny"),
            Rule("webfetch", "*", "deny"),
            Rule("subagent", "*", "deny"),
        };
        foreach (var (pattern, effect) in ReviewerCommands)
        {
            rules.Add(Rule("shell", pattern, effect));
        }

        rules.Add(Rule("external_directory", "*", "deny"));
        foreach (var folder in folders.Append(job))
        {
            var path = Slash(Path.TrimEndingDirectorySeparator(folder));
            rules.Add(Rule("external_directory", path, "allow"));
            rules.Add(Rule("external_directory", path + "/*", "allow"));
            rules.Add(Rule("external_directory", path + "/**", "allow"));
        }

        agents[agent] = new JsonObject
        {
            ["description"] = Description,
            ["mode"] = "primary",
            ["system"] = instructions,
            ["permissions"] = rules,
        };
        return config;
    }

    // the patterns and paths of opencode take forward slashes
    private static string Slash(string path) => path.Replace('\\', '/');
}
