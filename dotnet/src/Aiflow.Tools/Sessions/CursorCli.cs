using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// Cursor CLI (<c>cursor-agent</c>) as a session CLI, in a holder (<see cref="HolderCli"/>, <c>launch.harness</c>
/// <c>acp</c>): the holder runs <c>cursor-agent [--model m] [--force] --trust acp</c> and talks to it over the Agent
/// Client Protocol; its questions, plans and the commands it may not run alone are asks of the session. The rules of the
/// agent are <c>&lt;sid&gt;.job/instructions.md</c>; the first prompt of a conversation opens with a line that names that
/// file (<c>launch.preface</c>), and the holder puts a long prompt into a file of the job folder.
/// <c>--force</c> (every command and write without asking) only in the mode <c>bypassPermissions</c>; in the other modes
/// the allow rules of the session (the shell; the writes in the working copy, the job folder and the attached folders,
/// none in the mode <c>plan</c>) are <c>&lt;cwd&gt;/.cursor/cli.json</c>, the only config place the CLI reads besides
/// the user's own: written only when the project does not track that file, kept out of the commits through
/// <c>info/exclude</c>, removed with the session. Cursor runs no aiflow hooks and reports no tokens.
/// </summary>
public sealed class CursorCli(string root, HostedSeams? seams = null) : HolderCli(root, seams)
{
    /// <summary>The config file of the working copy with the allow rules, relative to it.</summary>
    public const string ConfigFile = ".cursor/cli.json";

    // the record key: the session wrote its rules into the config of the working copy (a session always in the mode
    // bypassPermissions never did, and its removal leaves that file alone)
    private const string RulesWritten = "cursor_rules";

    public override string Tool => CliCatalog.Cursor;

    /// <summary>ACP has no message into a running prompt: the holder sends it after the turn.</summary>
    public override bool SteersMidTurn => false;

    protected override IReadOnlyList<string>? Program() => Seams.Which("cursor-agent") is { } exe ? [exe] : null;

    protected override JsonObject LaunchOf(JsonObject record)
    {
        var force = Py.AsString(record["mode"]) == "bypassPermissions";
        return Launch(Py.Str(record["sid"]), Py.AsString(record["model"]), force, Py.Str(record["cwd"]), TurnEnv(record));
    }

    /// <summary>
    /// The reviewer in a holder: no <c>--force</c> and no allow rules, so every command and write is an ask, which the
    /// review rejects. Its instructions are the rules file of the session.
    /// </summary>
    public override JsonObject? ReviewerLaunch(ReviewerSpec spec)
    {
        var launch = Launch(spec.Sid, spec.Model, force: false, spec.Cwd, spec.EnvObject());
        Directory.CreateDirectory(HostedSessions.JobDir(spec.Sid, Home));
        File.WriteAllText(RulesPath(spec.Sid), spec.Instructions);
        return launch;
    }

    private JsonObject Launch(string sid, string? model, bool force, string cwd, JsonObject env)
    {
        var program = Program() ?? throw new AiflowError(Lang.L("cursor-agent не найден", "cursor-agent is not found"));
        List<string> argv = [.. program];
        if (model is { Length: > 0 })
        {
            argv.AddRange(["--model", model]);
        }

        if (force)
        {
            argv.Add("--force");
        }

        argv.AddRange(["--trust", "acp"]); // nobody can answer the question about the trust of the folder over ACP
        var launch = AcpLaunch("cursor", argv, cwd, env, model);
        launch["preface"] = $"Your binding instructions are in the file {RulesPath(sid)}. Read the whole file first and follow it "
            + "for the whole conversation.\n\n";
        launch["prompt_dir"] = HostedSessions.JobDir(sid, Home);
        return launch;
    }

    protected override string Instructions(LaunchSpec spec, string sid) => AgentInstructions(spec);

    /// <summary>The rules of the session as a file.</summary>
    public string RulesPath(string sid) => Path.Combine(HostedSessions.JobDir(sid, Home), "instructions.md");

    protected override void Prepare(JsonObject record)
    {
        WriteRules(record, "instructions.md");
        var cwd = Py.Str(record["cwd"]);
        if (Py.AsString(record["mode"]) == "bypassPermissions" || !Directory.Exists(cwd))
        {
            return;
        }

        if (Tracked(cwd, ConfigFile))
        {
            throw new IOException(Lang.L(
                $"проект хранит {ConfigFile} в git: aiflow не пишет туда правила сессии Cursor — уберите файл из git или выберите режим bypassPermissions",
                $"the project tracks {ConfigFile} in git: aiflow does not write the rules of the Cursor session there — untrack the file or choose the mode bypassPermissions"));
        }

        var path = Path.Combine(cwd, ".cursor", "cli.json");
        JsonObject file;
        try
        {
            file = File.Exists(path) && PyJson.Read(path) is JsonObject read ? read : [];
        }
        catch (System.Text.Json.JsonException)
        {
            file = [];
        }

        if (file["permissions"] is not JsonObject permissions)
        {
            file["permissions"] = permissions = [];
        }

        if (permissions["allow"] is not JsonArray allow)
        {
            permissions["allow"] = allow = [];
        }

        if (permissions["deny"] is not JsonArray)
        {
            permissions["deny"] = new JsonArray();
        }

        foreach (var rule in Rules(record))
        {
            if (!allow.Any(a => Py.AsString(a) == rule))
            {
                allow.Add(rule);
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        PyJson.Write(path, file);
        Exclude(cwd, ConfigFile);
        if (!Py.Truthy(record[RulesWritten]))
        {
            record[RulesWritten] = true;
            HostedSessions.Update(Py.Str(record["sid"]), r => r[RulesWritten] = true, Home);
        }
    }

    /// <summary>
    /// The allow rules of the session: any shell command; the writes in the working copy, the job folder and the
    /// attached folders, none in the mode <c>plan</c>.
    /// </summary>
    public IReadOnlyList<string> Rules(JsonObject record)
    {
        List<string> rules = ["Shell(*)"];
        if (Py.AsString(record["mode"]) == "plan")
        {
            return rules;
        }

        rules.Add("Write(**)");
        rules.AddRange(FolderRules(record));
        return rules;
    }

    // the writes in the job folder and the attached folders
    private IEnumerable<string> FolderRules(JsonObject record) =>
        Dirs(record).Prepend(HostedSessions.JobDir(Py.Str(record["sid"]), Home))
            .Select(folder => $"Write({Path.TrimEndingDirectorySeparator(folder).Replace('\\', '/')}/**)");

    // the rules of the session leave the config of the working copy (the next turn of another session there writes its
    // own again); a file left with nothing else in it goes
    protected override void Removing(JsonObject record)
    {
        var cwd = Py.Str(record["cwd"]);
        var path = Path.Combine(cwd, ".cursor", "cli.json");
        if (!Py.Truthy(record[RulesWritten]) || cwd.Length == 0 || !File.Exists(path) || Tracked(cwd, ConfigFile))
        {
            return;
        }

        JsonObject file;
        try
        {
            if (PyJson.Read(path) is not JsonObject read)
            {
                return;
            }

            file = read;
        }
        catch (System.Text.Json.JsonException)
        {
            return;
        }

        // the folder rules of this session go; the shared ones (no folder) stay while another session needs them
        var mine = FolderRules(record).ToHashSet(StringComparer.Ordinal);
        var permissions = file["permissions"] as JsonObject;
        if (permissions?["allow"] is JsonArray allow)
        {
            foreach (var rule in allow.Where(a => Py.AsString(a) is { } s && mine.Contains(s)).ToList())
            {
                allow.Remove(rule);
            }
        }

        var empty = file.Count == 1 && permissions is { Count: <= 2 }
            && (permissions["allow"] as JsonArray ?? []).All(a => Py.AsString(a) is "Shell(*)" or "Write(**)")
            && (permissions["deny"] as JsonArray ?? []).Count == 0;
        if (empty && !OtherSessions(record, cwd))
        {
            File.Delete(path);
        }
        else
        {
            PyJson.Write(path, file);
        }
    }

    // another Cursor session of aiflow works in the same folder (the planner and the worker share a working copy)
    private bool OtherSessions(JsonObject record, string cwd) => HostedSessions.All(Home).Any(r =>
        Py.AsString(r["tool"]) == Tool && Py.AsString(r["sid"]) != Py.AsString(record["sid"])
        && string.Equals(Py.AsString(r["cwd"]), cwd, StringComparison.OrdinalIgnoreCase));
}
