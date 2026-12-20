using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// Qwen Code as a session CLI. A turn is <c>qwen -p &lt;prompt&gt; --output-format stream-json --approval-mode yolo</c>
/// (the next one with <c>--resume &lt;session&gt;</c>); the interactive conversation is <c>qwen --resume &lt;session&gt;</c>
/// with the same flags and environment. Its settings come from a file of the session, <c>&lt;sid&gt;.job/settings.json</c>,
/// given as the system settings (<c>QWEN_CODE_SYSTEM_SETTINGS_PATH</c>): the system settings of the machine, if any, with
/// the aiflow hooks, the aiflow MCP server, the folder marked trusted for this run and the context files of the included
/// folders loaded. The rules of the agent are <c>&lt;sid&gt;.job/QWEN.md</c>, a context file of the included job folder:
/// they are added to the CLI's own prompt, the system prompt stays. Nothing goes into the user's home.
/// </summary>
public sealed class QwenCli(string root, HostedSeams? seams = null) : HostedCli(root, seams)
{
    /// <summary>The variable that names the system settings file of Qwen Code.</summary>
    public const string SettingsVariable = "QWEN_CODE_SYSTEM_SETTINGS_PATH";

    /// <summary>The tools of Qwen Code the search guard and the write fence see: the shell and the file writes.</summary>
    public const string GuardedTools = "run_shell_command|write_file|edit|replace";

    public override string Tool => CliCatalog.Qwen;

    protected override bool PromptInArgs => true;

    protected override IReadOnlyList<string>? Program() => NpmProgram("qwen", "@qwen-code/qwen-code", "cli.js");

    public override IReadOnlyList<string> TurnArgs(JsonObject record, string prompt)
    {
        List<string> args = ["-p", prompt, "--output-format", "stream-json"];
        args.AddRange(Common(record));
        return args;
    }

    public override IReadOnlyList<string>? InteractiveArgs(JsonObject record) =>
        Py.AsString(record["thread_id"]) is { Length: > 0 } ? Common(record) : null;

    // the flags of a turn and of the interactive conversation: no approvals, the conversation, the model, the folders
    private List<string> Common(JsonObject record)
    {
        List<string> args = ["--approval-mode", "yolo"];
        if (Py.AsString(record["thread_id"]) is { Length: > 0 } thread)
        {
            args.AddRange(["--resume", thread]);
        }

        if (Py.AsString(record["model"]) is { Length: > 0 } model)
        {
            args.AddRange(["-m", model]);
        }

        var folders = new List<string> { HostedSessions.JobDir(Py.Str(record["sid"]), Home) };
        folders.AddRange(Dirs(record));
        args.AddRange(["--include-directories", string.Join(",", folders)]);
        return args;
    }

    public override JsonObject TurnEnv(JsonObject record)
    {
        var env = base.TurnEnv(record);
        env[SettingsVariable] = SettingsPath(Py.Str(record["sid"]));
        return env;
    }

    protected override string Instructions(LaunchSpec spec, string sid) => AgentInstructions(spec);

    /// <summary>The settings file of the session.</summary>
    public string SettingsPath(string sid) => Path.Combine(HostedSessions.JobDir(sid, Home), "settings.json");

    protected override void Prepare(JsonObject record)
    {
        var sid = Py.Str(record["sid"]);
        var job = HostedSessions.JobDir(sid, Home);
        Directory.CreateDirectory(job);
        PyJson.Write(SettingsPath(sid), Settings(SystemSettings(job), Seams.Aiflow()));
        File.WriteAllText(Path.Combine(job, "QWEN.md"), Py.Str(Py.Or(record["instructions"], JsonValue.Create(string.Empty))));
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

    // the system settings the session file replaces: the file the variable names for aiflow itself, else the default
    // place of the platform; a file of an aiflow session is never taken
    private static JsonObject? SystemSettings(string job)
    {
        var path = Environment.GetEnvironmentVariable(SettingsVariable) is { Length: > 0 } own
            && !own.Contains(Path.Combine("sessions", "hosted"), StringComparison.OrdinalIgnoreCase)
            && !own.StartsWith(job, StringComparison.OrdinalIgnoreCase)
            ? own
            : OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "qwen-code", "settings.json")
            : OperatingSystem.IsMacOS() ? "/Library/Application Support/QwenCode/settings.json"
            : "/etc/qwen-code/settings.json";
        try
        {
            return File.Exists(path) ? PyJson.Read(path) as JsonObject : null;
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
