using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// Antigravity CLI (<c>agy</c>) as a session CLI, in a holder (<see cref="HolderCli"/>, <c>launch.harness</c>
/// <c>antigravity</c>): the holder runs one <c>agy --input-format stream-json --output-format stream-json</c> process per
/// open session, writes each message as one stdin line and reads the events of each turn up to its <c>result</c>; a new
/// holder adds <c>--conversation &lt;thread_id&gt;</c>. The job folder and the attached folders are added
/// (<c>--add-dir</c>); <c>--settings</c> names a file of the session that marks the working folder trusted. No approvals:
/// in headless mode agy asks nothing, so <c>plan</c> runs as <c>--mode plan</c> and every other mode with
/// <c>--dangerously-skip-permissions</c>; a tool that needs an approval is refused by agy (a <c>soft_deny</c> notice).
/// The rules of the agent open the first message (the conversation keeps them), or, when they are too long, the message
/// names their file <c>&lt;sid&gt;.job/aiflow-rules.md</c>. The aiflow hooks and MCP server are the group <c>aiflow</c>
/// of <c>&lt;cwd&gt;/.agents/hooks.json</c> and <c>mcp_config.json</c>, merged into the files (other groups kept) and
/// kept out of the commits of the task through <c>info/exclude</c>. agy takes no message in the middle of a turn
/// (<see cref="SteersMidTurn"/>): an amendment reaches a running turn through the inbox hook.
/// </summary>
public sealed partial class AntigravityCli(string root, HostedSeams? seams = null) : HolderCli(root, seams)
{
    /// <summary>The name of the group of aiflow in the hooks and MCP files of the project.</summary>
    public const string Group = "aiflow";

    /// <summary>The tools of Antigravity the search guard and the write fence see: the shell and the file writes.</summary>
    public const string GuardedTools = "run_command|write_file|edit_file";

    /// <summary>The longest rules put into the first message; longer ones are read from their file.</summary>
    public const int InlineRules = 24_000;

    /// <summary>The harness of the holder for agy.</summary>
    public const string Harness = "antigravity";

    /// <summary>
    /// The oldest agy the holder runs: 1.1.1 prints to a piped stdout on Windows and sends server errors to stderr with a
    /// non-zero exit.
    /// </summary>
    public static readonly Version MinVersion = new(1, 1, 1);

    // what the probe of an agy program found (null: it can run sessions), per program and the time of its file
    private static readonly ConcurrentDictionary<string, string?> Probes = new();

    public override string Tool => CliCatalog.Antigravity;

    /// <summary>agy reads the next stdin line after its turn: a message to a running turn would wait for its end.</summary>
    public override bool SteersMidTurn => false;

    protected override IReadOnlyList<string>? Program() => Seams.Which("agy") is { } exe ? [exe] : null;

    protected override JsonObject LaunchOf(JsonObject record)
    {
        var exe = Seams.Which("agy") ?? throw new AiflowError(Lang.L("agy не найден", "agy is not found"));
        if (Probe(exe) is { } error)
        {
            throw new AiflowError(error);
        }

        var sid = Py.Str(record["sid"]);
        List<string> argv = [exe, "--input-format", "stream-json", "--output-format", "stream-json"];
        if (Py.AsString(record["model"]) is { Length: > 0 } model)
        {
            argv.AddRange(["--model", model]);
        }

        var effort = Py.AsString(record["effort"]) is { Length: > 0 } e && (CliCatalog.Find(Tool)?.Efforts ?? []).Contains(e) ? e : null;
        if (effort is not null)
        {
            argv.AddRange(["--effort", effort]);
        }

        argv.AddRange(Py.AsString(record["mode"]) == "plan" ? ["--mode", "plan"] : ["--dangerously-skip-permissions"]);
        argv.AddRange(["--add-dir", HostedSessions.JobDir(sid, Home)]);
        foreach (var dir in Dirs(record))
        {
            argv.AddRange(["--add-dir", dir]);
        }

        argv.AddRange(["--settings", SettingsPath(sid)]);
        return new JsonObject
        {
            ["harness"] = Harness,
            ["serve_argv"] = new JsonArray([.. argv.Select(a => (JsonNode?)a)]),
            ["cwd"] = record["cwd"]?.DeepClone(),
            ["env"] = TurnEnv(record),
            ["model"] = Py.AsString(record["model"]) is { Length: > 0 } m ? m : null,
            ["effort"] = effort,
        };
    }

    /// <summary>
    /// Why this agy cannot run sessions in the holder, or null: older than <see cref="MinVersion"/>, a version that
    /// cannot be read, or no <c>--input-format</c> in its help. Kept per program and the time of its file (an update in
    /// place is asked again); a program that is no file is asked each time.
    /// </summary>
    public string? Probe(string exe)
    {
        var key = ProbeKey(exe);
        if (key is not null && Probes.TryGetValue(key, out var known))
        {
            return known;
        }

        string? error;
        try
        {
            error = ReadProbe(exe);
        }
        catch (Exception x) when (x is FileNotFoundException or RunTimeoutException or AiflowError or IOException
            or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return Lang.L($"не удалось запустить {exe}: {x.Message}", $"could not run {exe}: {x.Message}");
        }

        if (key is not null)
        {
            Probes[key] = error;
        }

        return error;
    }

    private string? ReadProbe(string exe)
    {
        var version = Seams.Run([exe, "--version"], null, 30, null);
        var match = VersionRegex().Match(version.Stdout + "\n" + version.Stderr);
        if (!match.Success || !Version.TryParse(match.Value, out var found))
        {
            return Lang.L($"не удалось узнать версию agy ({exe} --version)", $"could not tell the version of agy ({exe} --version)");
        }

        if (found < MinVersion)
        {
            return Lang.L($"agy {found} слишком старый: нужен {MinVersion} или новее; обновите его",
                $"agy {found} is too old: {MinVersion} or newer is needed; update it");
        }

        var help = Seams.Run([exe, "--help"], null, 30, null);
        return (help.Stdout + "\n" + help.Stderr).Contains("--input-format", StringComparison.Ordinal)
            ? null
            : Lang.L("у этого agy нет --input-format stream-json; обновите его", "this agy has no --input-format stream-json; update it");
    }

    // the program and the time of its file; null for a program that is no file
    private static string? ProbeKey(string exe)
    {
        try
        {
            return File.Exists(exe) ? $"{exe}|{File.GetLastWriteTimeUtc(exe).Ticks}" : null;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The first message of a new conversation: the rules first, or the file to read first when they are long.</summary>
    protected override string FirstMessage(JsonObject record, string text)
    {
        var rules = Py.AsString(record["instructions"])?.Trim() ?? string.Empty;
        if (rules.Length == 0)
        {
            return text;
        }

        var head = rules.Length <= InlineRules
            ? "<aiflow-instructions>\n" + rules + "\n</aiflow-instructions>"
            : $"Your instructions are in the file {RulesPath(Py.Str(record["sid"]))}. Read the whole file first and follow it for the "
                + "whole conversation.";
        return head + "\n\n" + text;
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

    [GeneratedRegex(@"\d+\.\d+\.\d+")]
    private static partial Regex VersionRegex();
}
