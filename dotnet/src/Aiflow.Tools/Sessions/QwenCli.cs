using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// Qwen Code as a session CLI, in a holder (<see cref="HolderCli"/>, <c>launch.harness</c> <c>acp</c>): the holder runs
/// <c>qwen --acp --approval-mode &lt;mode&gt;</c> and talks to it over the Agent Client Protocol; a command or a write
/// that the approval mode does not allow is an ask of the session. Its settings come from a file of the session,
/// <c>&lt;sid&gt;.job/settings.json</c>,
/// given as the system settings (<c>QWEN_CODE_SYSTEM_SETTINGS_PATH</c>): the system settings of the machine, if any, with
/// the aiflow hooks, the aiflow MCP server, the folder marked trusted for this run and the context files of the included
/// folders loaded. The rules of the agent are <c>&lt;sid&gt;.job/QWEN.md</c>, a context file of the included job folder:
/// they are added to the CLI's own prompt, the system prompt stays. Nothing goes into the user's home.
/// </summary>
public sealed class QwenCli(string root, HostedSeams? seams = null) : HolderCli(root, seams)
{
    /// <summary>The variable that names the system settings file of Qwen Code.</summary>
    public const string SettingsVariable = "QWEN_CODE_SYSTEM_SETTINGS_PATH";

    /// <summary>The tools of Qwen Code the search guard and the write fence see: the shell and the file writes.</summary>
    public const string GuardedTools = "run_shell_command|write_file|edit|replace";

    public override string Tool => CliCatalog.Qwen;

    /// <summary>ACP has no message into a running prompt: the holder sends it after the turn.</summary>
    public override bool SteersMidTurn => false;

    protected override IReadOnlyList<string>? Program() => NpmProgram("qwen", "@qwen-code/qwen-code", "cli.js");

    /// <summary>The approval mode of Qwen Code for the mode of an aiflow session, as Claude Code takes it.</summary>
    public static string ApprovalMode(string? mode) => mode switch
    {
        "bypassPermissions" => "yolo",
        "acceptEdits" => "auto-edit",
        "plan" => "plan",
        _ => "default",
    };

    protected override JsonObject LaunchOf(JsonObject record)
    {
        var model = JsonRead.AsString(record["model"]);
        var argv = Argv(ApprovalMode(JsonRead.AsString(record["mode"])), model, JsonRead.Str(record["sid"]), Dirs(record));
        return AcpLaunch("qwen", argv, JsonRead.Str(record["cwd"]), TurnEnv(record), model);
    }

    /// <summary>
    /// The reviewer in a holder: the approval mode <c>plan</c> (Qwen Code only reads), its instructions as the
    /// <c>QWEN.md</c> of the job folder and the settings of the session without the aiflow hooks and MCP server.
    /// </summary>
    public override JsonObject? ReviewerLaunch(ReviewerSpec spec)
    {
        var argv = Argv("plan", spec.Model, spec.Sid, spec.Folders);
        var job = HostedSessions.JobDir(spec.Sid, Home);
        WriteFiles(job, spec.Instructions, Settings(SystemSettings(job, spec.UserEnv?.GetValueOrDefault(SettingsVariable)), null));
        var env = spec.EnvObject();
        env[SettingsVariable] = SettingsPath(spec.Sid);
        return AcpLaunch("qwen", argv, spec.Cwd, env, spec.Model);
    }

    private List<string> Argv(string approval, string? model, string sid, IEnumerable<string> dirs)
    {
        var program = Program() ?? throw new AiflowError(Lang.L("qwen не найден", "qwen is not found"));
        List<string> argv = [.. program, "--acp", "--approval-mode", approval];
        if (model is { Length: > 0 })
        {
            argv.AddRange(["-m", model]);
        }

        argv.AddRange(["--include-directories", string.Join(",", dirs.Prepend(HostedSessions.JobDir(sid, Home)))]);
        return argv;
    }

    public override JsonObject TurnEnv(JsonObject record)
    {
        var env = base.TurnEnv(record);
        env[SettingsVariable] = SettingsPath(JsonRead.Str(record["sid"]));
        return env;
    }

    protected override string Instructions(LaunchSpec spec, string sid) => AgentInstructions(spec);

    /// <summary>The settings file of the session.</summary>
    public string SettingsPath(string sid) => Path.Combine(HostedSessions.JobDir(sid, Home), "settings.json");

    protected override void Prepare(JsonObject record)
    {
        var sid = JsonRead.Str(record["sid"]);
        var job = HostedSessions.JobDir(sid, Home);
        var system = SystemSettings(job, Environment.GetEnvironmentVariable(SettingsVariable));
        WriteFiles(job, JsonRead.Str(JsonRead.Or(record["instructions"], JsonValue.Create(string.Empty))), Settings(system, Seams.Aiflow()));
    }

    // the settings and the rules of a session in its job folder
    private static void WriteFiles(string job, string instructions, JsonObject settings)
    {
        Directory.CreateDirectory(job);
        AiflowJson.Write(Path.Combine(job, "settings.json"), settings);
        File.WriteAllText(Path.Combine(job, "QWEN.md"), instructions);
    }

    /// <summary>
    /// The settings of the session: <paramref name="system"/> (the machine's system settings) with the aiflow hooks added
    /// to the hooks there, the aiflow MCP server, the folder trust off for this run and the context files of the included
    /// folders loaded.
    /// </summary>
    public JsonObject Settings(JsonObject? system, IReadOnlyList<string>? aiflow)
    {
        var settings = system is null ? new JsonObject() : (JsonObject)system.DeepClone();
        var context = Child(settings, "context");
        context["loadFromIncludeDirectories"] = true;
        context["loadMemoryFromIncludeDirectories"] = true; // the name of the key in the versions after Gemini CLI's
        Child(Child(settings, "security"), "folderTrust")["enabled"] = false;
        if (aiflow is not { Count: > 0 })
        {
            return settings;
        }

        Child(settings, "mcpServers")["aiflow"] = new JsonObject
        {
            ["command"] = aiflow[0],
            ["args"] = new JsonArray([.. aiflow.Skip(1).Append("mcp").Select(a => (JsonNode?)a)]),
        };
        var hooks = Child(settings, "hooks");
        void Add(string evt, string? matcher, string name)
        {
            if (hooks[evt] is not JsonArray list)
            {
                hooks[evt] = list = [];
            }

            var group = new JsonObject();
            if (matcher is not null)
            {
                group["matcher"] = matcher;
            }

            group["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = HookCommand(aiflow, name) });
            list.Add(group);
        }

        Add("PreToolUse", GuardedTools, "search-guard");
        Add("PostToolUse", null, "inbox");
        Add("PostToolUse", GuardedTools, "search-guard");
        Add("UserPromptSubmit", null, "prompt");
        Add("Stop", null, "inbox");
        return settings;
    }

    // the system settings the session file replaces: the file `own` (the variable of the user's environment), else the default
    // place of the platform; a file of an aiflow session is never taken
    private static JsonObject? SystemSettings(string job, string? own)
    {
        var path = own is { Length: > 0 }
            && !own.Contains(Path.Combine("sessions", "hosted"), StringComparison.OrdinalIgnoreCase)
            && !own.StartsWith(job, StringComparison.OrdinalIgnoreCase)
            ? own
            : OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "qwen-code", "settings.json")
            : OperatingSystem.IsMacOS() ? "/Library/Application Support/QwenCode/settings.json"
            : "/etc/qwen-code/settings.json";
        try
        {
            return File.Exists(path) ? AiflowJson.Read(path) as JsonObject : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static JsonObject Child(JsonObject parent, string key)
    {
        if (parent[key] is not JsonObject child)
        {
            parent[key] = child = [];
        }

        return child;
    }
}
