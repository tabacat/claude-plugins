using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Review;

/// <summary>
/// The opencode reviewer of <c>review.py</c>: its config and instructions, one call with its retries, its events,
/// usage and records.
/// </summary>
public static partial class Reviewer
{
    /// <summary><c>PARSE_ATTEMPTS</c>: new sessions of one call.</summary>
    public const int ParseAttempts = 3;

    /// <summary><c>LIST_ALIASES</c>: the names models give the list of findings.</summary>
    public static readonly IReadOnlyList<string> ListAliases = ["comments", "findings", "issues", "problems"];

    /// <summary><c>TEXT_ALIASES</c>: the names models give the text of a finding.</summary>
    public static readonly IReadOnlyList<string> TextAliases = ["text", "issue", "message", "comment", "description", "body", "problem"];

    /// <summary>
    /// <c>REVIEWER_PERMISSION</c>: the reviewer only reads. <paramref name="folders"/>: the attached folders it may
    /// read outside the repository (<c>external_directory</c>); edit and bash stay denied there too.
    /// </summary>
    public static JsonObject Permission(IReadOnlyList<string>? folders = null) => OpencodeCli.ReviewerPermission(folders);

    /// <summary>
    /// The attached folders of the reviewer role that exist: the block of its brief (a folder whose modification is
    /// later than the one recorded at the planner launch is marked) and the folders its permission allows.
    /// </summary>
    public static FolderLaunch Folders(JsonObject cfg, JsonObject? task) =>
        AttachedFolders.ForRole(cfg, "reviewer", task is null ? null : AttachedFolders.TimesOf(task));

    /// <summary>
    /// <c>extract_json</c>: the JSON object of the answer: the last <c>```json</c> block that parses, else the text from
    /// the first <c>{</c> to the last <c>}</c>.
    /// </summary>
    public static JsonObject? ExtractJson(string text)
    {
        var candidates = JsonBlock().Matches(text).Select(m => m.Groups[1].Value).Reverse().ToList();
        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}');
        if (start != -1 && end > start)
        {
            candidates.Add(text[start..(end + 1)]);
        }

        foreach (var chunk in candidates)
        {
            if (AiflowJson.TryParse(chunk, out var data) && data is JsonObject obj)
            {
                return obj;
            }
        }

        return null;
    }

    /// <summary>
    /// <c>reviewer_prompt</c>: the instructions of the reviewer: the project's own copy
    /// (<c>.opencode/aiflow-&lt;name&gt;.md</c>) of <paramref name="baseBranch"/>, never the one of the reviewed working
    /// copy; else the template embedded in the app; the frontmatter is dropped. <paramref name="name"/> is
    /// <c>reviewer</c> (code) or <c>plan-reviewer</c> (plan). <paramref name="templates"/> replaces the embedded
    /// templates with a folder.
    /// </summary>
    public static string ReviewerPrompt(IReviewRunner r, string? baseBranch, string name = "reviewer", string? templates = null)
    {
        var text = OfBase(r, baseBranch, $".opencode/aiflow-{name}.md");
        if (text is null && templates is not null)
        {
            text = ReadOrNull(Path.Combine(templates, $"{name}.md"));
        }

        if (text is null && templates is null && AppFiles.Names.Contains($"templates/{name}.md"))
        {
            text = AppFiles.Text($"templates/{name}.md");
        }

        if (text is null)
        {
            throw new ReviewError(Lang.L("нет инструкций ревьюера: шаблон не найден",
                "no reviewer instructions: the template is not found"));
        }

        // read_text translates line ends to \n
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (text.StartsWith("---", StringComparison.Ordinal) && Count(text, "---") >= 2)
        {
            var first = text.IndexOf("---", 3, StringComparison.Ordinal);
            text = text[(first + 3)..];
        }

        return text.Trim(Whitespace) + "\n";
    }

    // the file of the base branch on the remote; null: there is none (or it is empty), or git gives no answer
    private static string? OfBase(IReviewRunner r, string? baseBranch, string path)
    {
        if (string.IsNullOrEmpty(baseBranch))
        {
            return null;
        }

        try
        {
            var shown = r.Run(["git", "show", $"origin/{baseBranch}:{path}"], r.PlainEnv, check: false, timeout: 30);
            return shown.ExitCode == 0 && shown.Stdout.Trim(Whitespace).Length > 0 ? shown.Stdout : null;
        }
        catch (Exception e) when (e is IOException or RunTimeoutException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string? ReadOrNull(string path)
    {
        try
        {
            return File.ReadAllText(path, System.Text.Encoding.UTF8);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// <c>reviewer_config</c>: the environment of opencode 1 with the agent <c>aiflow-&lt;name&gt;</c> in a separate
    /// config in <paramref name="tmp"/> (<see cref="OpencodeCli.ReviewerConfig"/>): nothing is written to the repository.
    /// The instructions are those of <paramref name="baseBranch"/> (<see cref="ReviewerPrompt"/>). gh of the reviewer acts as the project's <c>gh_account</c>; <paramref name="token"/> replaces
    /// <see cref="GhAccount.Token"/>. The reviewer itself runs in a holder (<see cref="OpencodeCli.ReviewerLaunch"/>).
    /// </summary>
    public static Dictionary<string, string> ReviewerConfig(IReviewRunner r, string? baseBranch, string tmp, string name = "reviewer",
        string? templates = null, Func<string, string>? token = null, IReadOnlyList<string>? folders = null)
    {
        var agent = $"aiflow-{name}";
        var prompt = Path.Combine(tmp, $"{agent}.md");
        var instructions = ReviewerPrompt(r, baseBranch, name, templates);
        File.WriteAllText(prompt, AiflowJson.TextMode(instructions), new System.Text.UTF8Encoding(false));
        r.PlainEnv.TryGetValue(OpencodeCli.ConfigVariable, out var userCfg);
        JsonObject cfg;
        try
        {
            cfg = OpencodeCli.ReviewerConfig(OpencodeCli.UserConfig(userCfg), agent, prompt, instructions, folders ?? [], tmp, v2: false);
        }
        catch (AiflowError e)
        {
            throw new ReviewError(e.Message);
        }

        var path = Path.Combine(tmp, "opencode.json");
        File.WriteAllText(path, AiflowJson.TextMode(AiflowJson.Indented(cfg, 1)), new System.Text.UTF8Encoding(false));
        var (env, _) = GhAccount.Env(["gh"], r.Cwd, r.PlainEnv, token);
        var output = new Dictionary<string, string>(env ?? r.PlainEnv, StringComparer.OrdinalIgnoreCase)
        {
            ["OPENCODE_CONFIG"] = path,
        };
        return output;
    }

    /// <summary><c>events_usage</c>: tokens and price of one opencode run, summed over its steps (<c>step_finish</c>).</summary>
    public static JsonObject EventsUsage(IEnumerable<JsonObject> events)
    {
        long input = 0, output = 0, cacheRead = 0, cacheWrite = 0, steps = 0;
        var cost = 0.0;
        foreach (var ev in events)
        {
            var part = ev["part"] as JsonObject;
            if (JsonRead.AsString(ev["type"]) != "step_finish" || part?["tokens"] is not JsonObject t)
            {
                continue;
            }

            var cache = t["cache"] as JsonObject;
            input += IntOr0(t["input"]);
            output += IntOr0(t["output"]) + IntOr0(t["reasoning"]); // reasoning is paid as output
            cacheRead += IntOr0(cache?["read"]);
            cacheWrite += IntOr0(cache?["write"]);
            cost += FloatOr0(part["cost"]);
            steps++;
        }

        return new JsonObject
        {
            ["input"] = input,
            ["output"] = output,
            ["cache_read"] = cacheRead,
            ["cache_write"] = cacheWrite,
            ["cost"] = cost,
            ["steps"] = steps,
        };
    }

    /// <summary>
    /// <c>reviewer_failure</c>: the cause of a failed reviewer when it can be named: an unknown model (opencode answers
    /// a wrong name only with "Unexpected server error") or an error opencode reported.
    /// </summary>
    public static string ReviewerFailure(IReviewRunner r, string model, IReadOnlyList<JsonObject> events)
    {
        var note = UnknownModel(r, model);
        if (note.Length > 0)
        {
            return note;
        }

        for (var i = events.Count - 1; i >= 0; i--)
        {
            var ev = events[i];
            if (JsonRead.AsString(ev["type"]) != "error")
            {
                continue;
            }

            // opencode 1: {"name", "data": {"message"}}; opencode 2: {"type", "message"}
            var e = JsonRead.Or(ev["error"], null) as JsonObject;
            var data = JsonRead.Or(e?["data"], null) as JsonObject;
            var msg = JsonRead.Or(JsonRead.Or(data?["message"], e?["message"]), e?["name"]);
            if (JsonRead.Truthy(msg))
            {
                var text = JsonRead.Str(msg);
                return Lang.L($"opencode сообщил об ошибке: {text}", $"opencode reported an error: {text}");
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// The note that <paramref name="model"/> is not a model opencode knows (<c>opencode models</c>, without the config of
    /// the project, as the reviewer runs; opencode answers a wrong name only with "Unexpected server error"); "" when it
    /// is known, not given or the list is not available.
    /// </summary>
    public static string UnknownModel(IReviewRunner r, string model)
    {
        if (model.Length == 0)
        {
            return string.Empty;
        }

        var env = new Dictionary<string, string>(r.PlainEnv, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in OpencodeCli.ReviewerVariables)
        {
            env[key] = value;
        }

        string output;
        try
        {
            output = r.Run([r.Opencode, "models"], env, check: false, timeout: 90).Stdout;
        }
        catch (Exception)
        {
            output = string.Empty;
        }

        var known = TextTools.SplitLines(ReviewerProcess.Ansi().Replace(output, string.Empty))
            .Where(x => x.Contains('/', StringComparison.Ordinal) && !x.Trim(Whitespace).Contains(' ', StringComparison.Ordinal))
            .Select(x => x.Trim(Whitespace))
            .ToList();
        return Models.UnknownModelNote(model, known);
    }

    /// <summary><c>events_text</c>: the answer of the model: the text parts after the last tool call.</summary>
    public static string EventsText(IEnumerable<JsonObject> events)
    {
        var texts = new List<string>();
        foreach (var ev in events)
        {
            var type = JsonRead.AsString(ev["type"]);
            if (type == "tool_use")
            {
                texts.Clear();
            }
            else if (type == "text" && ev["part"] is JsonObject part && JsonRead.Truthy(part["text"]))
            {
                texts.Add(JsonRead.Str(part["text"]));
            }
        }

        return string.Join("\n", texts);
    }

    /// <summary><c>tool_note</c>: a short label of what the reviewer does, for the panel.</summary>
    public static string ToolNote(JsonObject? part)
    {
        var tool = JsonRead.Truthy(part?["tool"]) ? JsonRead.Str(part!["tool"]) : string.Empty;
        var args = JsonRead.Or((JsonRead.Or(part?["state"], null) as JsonObject)?["input"], null) as JsonObject;
        var path = JsonRead.Or(JsonRead.Or(args?["filePath"], args?["file_path"]), args?["path"]); // Claude Code: file_path, opencode 2: path
        if (tool == "read" && JsonRead.Truthy(path))
        {
            // the file name with either separator: a Windows path on Linux is not split on the backslash otherwise
            var name = JsonRead.Str(path).TrimEnd('\\', '/').Split('\\', '/')[^1];
            return Lang.L("читает ", "reads ") + name;
        }

        if (tool == "bash" && JsonRead.Truthy(args?["command"]))
        {
            var command = string.Join(' ', JsonRead.Str(args!["command"]).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return Lang.L("выполняет ", "runs ") + Head(command, 48);
        }

        if (tool is "grep" or "glob" && JsonRead.Truthy(args?["pattern"]))
        {
            return Lang.L("ищет ", "searches ") + Head(JsonRead.Str(args!["pattern"]), 40);
        }

        return tool.Length > 0 ? tool : Lang.L("думает", "thinking");
    }

    /// <summary>
    /// <c>record_reviewer</c>: appends a reviewer run to <c>.aiflow/&lt;id&gt;/reviewer.json</c> (the last 200): the queue
    /// counts the usage by it, the panel opens the opencode session.
    /// </summary>
    public static void RecordReviewer(string? root, JsonObject? task, JsonObject entry)
    {
        if (root is null || task is null)
        {
            return;
        }

        var path = Path.Combine(Store.StateDir(root), JsonRead.Str(task["id"]), "reviewer.json");
        try
        {
            var data = AiflowJson.Read(path) as JsonObject;
            var runs = data?["runs"] is JsonArray list ? list.Select(x => x?.DeepClone()).ToList() : [];
            runs.Add(entry);
            AiflowJson.Write(path, new JsonObject { ["runs"] = new JsonArray([.. TextTools.Last(runs, 200)]) });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the record must not break the review
        }
    }

    /// <summary>
    /// <c>coerce_reply</c>: the answer in the schema when it differs only in the names of keys: the list under another
    /// name, the text of a finding in <c>issue</c> or <c>message</c>. An answer without a list is not accepted. In a code
    /// review (<c>comments</c>) the findings under every known list name count, and an answer that has text or an object
    /// where a list belongs is not accepted: a finding must not be lost.
    /// </summary>
    public static JsonObject? CoerceReply(JsonNode? data, string key)
    {
        if (data is not JsonObject obj)
        {
            return null;
        }

        var result = (JsonObject)obj.DeepClone();
        if (key == "comments")
        {
            if (ListAliases.Any(k => result[k] is JsonObject { Count: > 0 }
                || JsonRead.AsString(result[k])?.Trim(Whitespace).Length > 0))
            {
                return null;
            }

            var lists = ListAliases.Select(k => result[k]).OfType<JsonArray>().ToList();
            if (lists.Count == 0)
            {
                return null;
            }

            var all = new List<JsonNode?>();
            foreach (var item in lists.SelectMany(l => l))
            {
                if (!all.Any(x => JsonNode.DeepEquals(x, item)))
                {
                    all.Add(item); // the same list under two names is one list
                }
            }

            result[key] = new JsonArray([.. all.Select(x => x?.DeepClone())]);
        }
        else if (result[key] is not JsonArray)
        {
            var other = ListAliases.FirstOrDefault(k => k != key && result[k] is JsonArray);
            if (other is null)
            {
                return null;
            }

            result[key] = result[other]!.DeepClone();
        }

        var items = new JsonArray();
        foreach (var item in (JsonArray)result[key]!)
        {
            var c = item?.DeepClone();
            if (c is JsonObject finding && (JsonRead.AsString(finding["text"]) ?? string.Empty).Trim(Whitespace).Length == 0)
            {
                var alt = TextAliases
                    .Select(k => JsonRead.AsString(finding[k]))
                    .FirstOrDefault(s => s is not null && s.Trim(Whitespace).Length > 0)?.Trim(Whitespace) ?? string.Empty;
                if (alt.Length > 0)
                {
                    finding["text"] = alt;
                }
            }

            items.Add(c);
        }

        result[key] = items;
        return result;
    }

    /// <summary><c>repair_message</c>: asks the same session to send its answer in the schema.</summary>
    public static string RepairMessage(string key, bool hadText)
    {
        var what = hadText
            ? "Your last reply was not accepted: it is not one JSON object in the form your instructions give."
            : "Your turn ended without the reply. If a tool call was rejected, do not repeat it: work only inside "
              + "this repository, with the tools you are allowed.";
        return $"{what} Do not start the review again. Complete it if it is not complete, then reply with exactly one "
            + $"JSON object and nothing else. It must have the key \"{key}\" (a list, empty if you have none) and the "
            + "other keys from your instructions.";
    }

    /// <summary>
    /// <c>call_reviewer</c>: one answer of the reviewer. A CLI whose sessions run in a holder and that has a reviewer
    /// there (<see cref="HolderCli.ReviewerLaunch"/>: OpenCode, Claude Code, Qwen Code) runs it as a holder session of its own, see
    /// <see cref="CallHosted"/>; any other CLI (<see cref="ReviewContext.Tool"/>) one non-interactive run, see
    /// <see cref="CallOneShot"/>. <paramref name="plan"/>: the plan reviewer (its agent, the key <c>findings</c>).
    /// <paramref name="cancel"/> answered true: <see cref="ReviewCancelled"/>. <paramref name="resume"/>: the holder
    /// session of the last round and its brief: it is continued first; when that fails, the usual attempts in new
    /// sessions with the full brief follow. <paramref name="stream"/> replaces <see cref="ReviewerProcess.StreamEvents"/>
    /// of a one-shot run; <paramref name="templates"/> the templates folder; <paramref name="hosted"/> the seams of the
    /// holder CLI; <paramref name="sleep"/> the pause between two reads of the event log; <paramref name="holder"/> the
    /// holder CLI itself instead of the one of <see cref="ReviewContext.Tool"/>.
    /// </summary>
    public static JsonObject CallReviewer(IReviewRunner r, ReviewContext ctx, long pr, long rnd, long maxRounds, string model,
        string brief, string tmp, double idleMinutes = 5, double timeoutMinutes = 45, bool plan = false,
        Func<bool>? cancel = null, (string HostedSid, string Input)? resume = null, StreamEventsCall? stream = null,
        string? templates = null, HostedSeams? hosted = null, Action<TimeSpan>? sleep = null, HolderCli? holder = null)
    {
        stream ??= (cmd, env, cwd, input, timeout, idle, onEvent, stop) =>
            ReviewerProcess.StreamEvents(cmd, env, cwd, input, timeout, idle, onEvent, stop, ctx.Clock);

        // The brief follows the message in the same text: a file in the temp folder lies outside the project, so the CLI
        // refuses to read it (external_directory).
        var message = plan
            ? $"Review the plan in pull request #{pr}. The brief follows this message: read the plan and the "
              + "repository yourself as it says. Reply with exactly one JSON object following your instructions."
            : $"Review pull request #{pr}, round {rnd} of {maxRounds}. The brief follows this message: read the "
              + "plan and the diff yourself as it says. Reply with exactly one JSON object following your instructions.";
        var name = plan ? "plan-reviewer" : "reviewer";
        if ((holder ?? ReviewerHolder(r, ctx, hosted)) is { } cli)
        {
            if (resume is { } back && Resumable(cli, back.HostedSid, r.Cwd))
            {
                // the CLI has a reviewer in a holder: the session of the last round is one
                return CallHosted(r, ctx, cli, null, pr, rnd, maxRounds, model, message, brief, idleMinutes, timeoutMinutes, plan,
                    cancel, resume, templates, sleep);
            }

            // the sid first: the launch writes the reviewer's files into its job folder
            var sid = HostedSessions.NewSid(cli.Tool);
            var (launch, error) = HostedLaunch(cli, HostedSpec(r, ctx, sid, name, model, templates));
            if (launch is not null || error is not null)
            {
                return CallHosted(r, ctx, cli, (sid, launch, error), pr, rnd, maxRounds, model, message, brief, idleMinutes,
                    timeoutMinutes, plan, cancel, null, templates, sleep);
            }
        }

        if (ctx.Tool is { IsOpencode: false } other)
        {
            return CallOneShot(r, ctx, other, pr, rnd, model, message, brief, tmp, timeoutMinutes, plan, cancel, stream, templates);
        }

        throw new ReviewError(Lang.L("ревьюер opencode не может работать в держателе сессии",
            "the opencode reviewer cannot run in a session holder"));
    }

    /// <summary>
    /// <c>norm_dir</c>: a path for comparison: <c>realpath</c> (it opens the short Windows names, C:\Users\RUNNER~1),
    /// and <c>normcase</c> on Windows.
    /// </summary>
    public static string NormDir(string p)
    {
        string full;
        try
        {
            full = RealPath.Resolve(p);
            if (OperatingSystem.IsWindows() && full.Contains('~', StringComparison.Ordinal) && Directory.Exists(full))
            {
                full = LongPath(full);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            full = Path.GetFullPath(p);
        }

        full = RealPath.Pure(full);
        return OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
    }

    /// <summary><c>same_dir</c>.</summary>
    public static bool SameDir(string a, string b) => NormDir(a) == NormDir(b);

    /// <summary><c>inside</c>: <paramref name="path"/> is <paramref name="root"/> or a folder in it.</summary>
    public static bool Inside(string path, string root)
    {
        var p = NormDir(path);
        var r = NormDir(root);
        return p == r || p.StartsWith(r.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>work_top</c>: the top of the working copy the review runs from; outside git, the folder itself. opencode keeps
    /// a session under the folder it started in, so the reviewer always starts from here.
    /// </summary>
    public static string WorkTop(string? cwd = null)
    {
        var here = cwd ?? Directory.GetCurrentDirectory();
        ProcessResult p;
        try
        {
            p = ProcessRunner.Start(["git", "rev-parse", "--show-toplevel"], here, 30);
        }
        catch (Exception e) when (e is FileNotFoundException or RunTimeoutException or IOException
            or System.ComponentModel.Win32Exception or DirectoryNotFoundException)
        {
            return here;
        }

        var top = p.Stdout.Trim(Whitespace);
        return p.ExitCode == 0 && top.Length > 0 ? RealPath.Pure(top) : here;
    }

    /// <summary><c>find_task</c>: the task of the PR.</summary>
    public static JsonObject? FindTask(string root, long pr) =>
        new Store(root).Tasks().FirstOrDefault(t => JsonRead.Int(t["pr"]) == pr && t["pr"] is JsonValue v
            && v.GetValueKind() == JsonValueKind.Number);

    internal static readonly char[] Whitespace = [' ', '\t', '\n', '\r', '\v', '\f', '\x1c', '\x1d', '\x1e', '\x1f', '\x85', '\xa0', '\u1680',
        '\u2000', '\u2001', '\u2002', '\u2003', '\u2004', '\u2005', '\u2006', '\u2007', '\u2008', '\u2009', '\u200a',
        '\u2028', '\u2029', '\u202f', '\u205f', '\u3000'];

    internal static string Head(string s, int n) => s.Length <= n ? s : s[..n];

    internal static string Tail(string s, int n) => s.Length <= n ? s : s[^n..];

    private static long IntOr0(JsonNode? node) => JsonRead.Truthy(node) ? JsonRead.Int(node) ?? 0 : 0;

    private static double FloatOr0(JsonNode? node)
    {
        if (!JsonRead.Truthy(node))
        {
            return 0;
        }

        if (node is JsonValue v && v.GetValueKind() == JsonValueKind.Number)
        {
            return double.Parse(AiflowJson.NumberText(v), CultureInfo.InvariantCulture);
        }

        return double.TryParse(JsonRead.Str(node).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }

    private static int Count(string text, string part)
    {
        var n = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
        {
            n++;
        }

        return n;
    }

    private static string LongPath(string path)
    {
        // realpath opens the 8.3 names: walk the parts and take each name as the folder lists it
        var root = Path.GetPathRoot(path) ?? string.Empty;
        var current = root;
        foreach (var part in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var found = new DirectoryInfo(current).EnumerateFileSystemInfos(part).FirstOrDefault();
            current = Path.Combine(current, found?.Name ?? part);
        }

        return current;
    }

    [GeneratedRegex(@"```(?:json)?\s*(\{.*?\})\s*```", RegexOptions.Singleline)]
    private static partial Regex JsonBlock();
}
