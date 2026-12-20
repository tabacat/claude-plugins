using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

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
    public static JsonObject Permission(IReadOnlyList<string>? folders = null)
    {
        var output = new JsonObject
        {
            ["edit"] = "deny",
            ["webfetch"] = "deny",
            ["bash"] = new JsonObject
            {
                ["*"] = "deny",
                ["git diff*"] = "allow",
                ["git log*"] = "allow",
                ["git show*"] = "allow",
                ["gh pr view*"] = "allow",
                ["gh pr diff*"] = "allow",
            },
        };
        if (folders is { Count: > 0 })
        {
            // the patterns of opencode take forward slashes; the folder itself and everything below it
            var outside = new JsonObject();
            foreach (var folder in folders)
            {
                var path = Path.TrimEndingDirectorySeparator(folder).Replace('\\', '/');
                outside[path] = "allow";
                outside[path + "/**"] = "allow";
            }

            output["external_directory"] = outside;
        }

        return output;
    }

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
            if (PyJson.TryParse(chunk, out var data) && data is JsonObject obj)
            {
                return obj;
            }
        }

        return null;
    }

    /// <summary>
    /// <c>reviewer_prompt</c>: the instructions of the reviewer: the project's own copy
    /// (<c>.opencode/aiflow-&lt;name&gt;.md</c>), else the template embedded in the app; the frontmatter is dropped.
    /// <paramref name="name"/> is <c>reviewer</c> (code) or <c>plan-reviewer</c> (plan). <paramref name="templates"/>
    /// replaces the embedded templates with a folder.
    /// </summary>
    public static string ReviewerPrompt(string root, string name = "reviewer", string? templates = null)
    {
        var text = ReadOrNull(Path.Combine(root, ".opencode", $"aiflow-{name}.md"));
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

        return text.Trim(PyWhitespace) + "\n";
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
    /// <c>reviewer_config</c>: the environment of opencode with the agent <c>aiflow-&lt;name&gt;</c> in a separate config
    /// in <paramref name="tmp"/>: nothing is written to the repository. gh of the reviewer acts as the project's
    /// <c>gh_account</c>; <paramref name="token"/> replaces <see cref="GhAccount.Token"/>.
    /// </summary>
    public static Dictionary<string, string> ReviewerConfig(IReviewRunner r, string tmp, string name = "reviewer",
        string? templates = null, Func<string, string>? token = null, IReadOnlyList<string>? folders = null)
    {
        var agent = $"aiflow-{name}";
        var prompt = Path.Combine(tmp, $"{agent}.md");
        File.WriteAllText(prompt, PyJson.TextMode(ReviewerPrompt(r.Cwd, name, templates)), new System.Text.UTF8Encoding(false));
        var cfg = new JsonObject();
        if (r.PlainEnv.TryGetValue("OPENCODE_CONFIG", out var userCfg) && userCfg.Length > 0)
        {
            try
            {
                cfg = PyJson.Parse(File.ReadAllText(userCfg, System.Text.Encoding.UTF8)) as JsonObject ?? [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                cfg = [];
            }
        }

        if (cfg["agent"] is not JsonObject agents)
        {
            // setdefault keeps a value that is not a dict; Python then fails on it as well
            agents = [];
            if (!cfg.ContainsKey("agent"))
            {
                cfg["agent"] = agents;
            }
            else
            {
                throw new ReviewError("OPENCODE_CONFIG: \"agent\" is not an object");
            }
        }

        agents[agent] = new JsonObject
        {
            ["description"] = "Read-only ревьюер pull request'ов aiflow. Возвращает только JSON.",
            ["mode"] = "primary",
            ["prompt"] = "{file:" + prompt.Replace('\\', '/') + "}",
            ["permission"] = Permission(folders),
        };
        var path = Path.Combine(tmp, "opencode.json");
        File.WriteAllText(path, PyJson.TextMode(PyJson.Indented(cfg, 1)), new System.Text.UTF8Encoding(false));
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
            if (Py.AsString(ev["type"]) != "step_finish" || part?["tokens"] is not JsonObject t)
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
        if (model.Length > 0)
        {
            string output;
            try
            {
                output = r.Run([r.Opencode, "models"], r.PlainEnv, check: false, timeout: 90).Stdout;
            }
            catch (Exception)
            {
                output = string.Empty;
            }

            var known = Py.SplitLines(ReviewerProcess.Ansi().Replace(output, string.Empty))
                .Where(x => x.Contains('/', StringComparison.Ordinal) && !x.Trim(PyWhitespace).Contains(' ', StringComparison.Ordinal))
                .Select(x => x.Trim(PyWhitespace))
                .ToList();
            var note = Models.UnknownModelNote(model, known);
            if (note.Length > 0)
            {
                return note;
            }
        }

        for (var i = events.Count - 1; i >= 0; i--)
        {
            var ev = events[i];
            if (Py.AsString(ev["type"]) != "error")
            {
                continue;
            }

            // opencode 1: {"name", "data": {"message"}}; opencode 2: {"type", "message"}
            var e = Py.Or(ev["error"], null) as JsonObject;
            var data = Py.Or(e?["data"], null) as JsonObject;
            var msg = Py.Or(Py.Or(data?["message"], e?["message"]), e?["name"]);
            if (Py.Truthy(msg))
            {
                var text = Py.Str(msg);
                return Lang.L($"opencode сообщил об ошибке: {text}", $"opencode reported an error: {text}");
            }
        }

        return string.Empty;
    }

    /// <summary><c>events_text</c>: the answer of the model: the text parts after the last tool call.</summary>
    public static string EventsText(IEnumerable<JsonObject> events)
    {
        var texts = new List<string>();
        foreach (var ev in events)
        {
            var type = Py.AsString(ev["type"]);
            if (type == "tool_use")
            {
                texts.Clear();
            }
            else if (type == "text" && ev["part"] is JsonObject part && Py.Truthy(part["text"]))
            {
                texts.Add(Py.Str(part["text"]));
            }
        }

        return string.Join("\n", texts);
    }

    /// <summary><c>tool_note</c>: a short label of what the reviewer does, for the panel.</summary>
    public static string ToolNote(JsonObject? part)
    {
        var tool = Py.Truthy(part?["tool"]) ? Py.Str(part!["tool"]) : string.Empty;
        var args = Py.Or((Py.Or(part?["state"], null) as JsonObject)?["input"], null) as JsonObject;
        var path = Py.Or(args?["filePath"], args?["path"]); // opencode 2 names the argument path
        if (tool == "read" && Py.Truthy(path))
        {
            // the file name with either separator: a Windows path on Linux is not split on the backslash otherwise
            var name = Py.Str(path).TrimEnd('\\', '/').Split('\\', '/')[^1];
            return Lang.L("читает ", "reads ") + name;
        }

        if (tool == "bash" && Py.Truthy(args?["command"]))
        {
            var command = string.Join(' ', Py.Str(args!["command"]).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return Lang.L("выполняет ", "runs ") + Head(command, 48);
        }

        if (tool is "grep" or "glob" && Py.Truthy(args?["pattern"]))
        {
            return Lang.L("ищет ", "searches ") + Head(Py.Str(args!["pattern"]), 40);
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

        var path = Path.Combine(Store.StateDir(root), Py.Str(task["id"]), "reviewer.json");
        try
        {
            var data = PyJson.Read(path) as JsonObject;
            var runs = data?["runs"] is JsonArray list ? list.Select(x => x?.DeepClone()).ToList() : [];
            runs.Add(entry);
            PyJson.Write(path, new JsonObject { ["runs"] = new JsonArray([.. Py.Last(runs, 200)]) });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the record must not break the review
        }
    }

    /// <summary>
    /// <c>coerce_reply</c>: the answer in the schema when it differs only in the names of keys: the list under another
    /// name, the text of a finding in <c>issue</c> or <c>message</c>. An answer without a list is not accepted.
    /// </summary>
    public static JsonObject? CoerceReply(JsonNode? data, string key)
    {
        if (data is not JsonObject obj)
        {
            return null;
        }

        var result = (JsonObject)obj.DeepClone();
        if (result[key] is not JsonArray)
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
            if (c is JsonObject finding && Py.Str(Py.Or(finding["text"], "")).Trim(PyWhitespace).Length == 0)
            {
                var alt = TextAliases
                    .Select(k => Py.AsString(finding[k]))
                    .FirstOrDefault(s => s is not null && s.Trim(PyWhitespace).Length > 0)?.Trim(PyWhitespace) ?? string.Empty;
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
    /// <c>call_reviewer</c>: one answer of the reviewer; on a CLI other than OpenCode (<see cref="ReviewContext.Tool"/>)
    /// one non-interactive run, see <see cref="CallOneShot"/>. <paramref name="plan"/>: the plan reviewer (its agent,
    /// the key <c>findings</c>). <paramref name="cancel"/> answered true: <see cref="ReviewCancelled"/>.
    /// <paramref name="resume"/>: the session of the last round and its brief: it is continued first; when that fails, the
    /// usual attempts in new sessions with the full brief follow. <paramref name="stream"/> replaces
    /// <see cref="ReviewerProcess.StreamEvents"/>; <paramref name="templates"/> the templates folder.
    /// </summary>
    public static JsonObject CallReviewer(IReviewRunner r, ReviewContext ctx, long pr, long rnd, long maxRounds, string model,
        string brief, string tmp, double idleMinutes = 5, double timeoutMinutes = 45, bool plan = false,
        Func<bool>? cancel = null, (string Session, string Input)? resume = null, StreamEventsCall? stream = null,
        string? templates = null)
    {
        stream ??= (cmd, env, cwd, input, timeout, idle, onEvent, stop) =>
            ReviewerProcess.StreamEvents(cmd, env, cwd, input, timeout, idle, onEvent, stop, ctx.Clock);

        // The brief goes through stdin: the review history can be longer than the Windows command line (~32k), and a
        // file in the temp folder lies outside the project, so opencode refuses to read it (external_directory).
        var message = plan
            ? $"Review the plan in pull request #{pr}. The brief follows this message: read the plan and the "
              + "repository yourself as it says. Reply with exactly one JSON object following your instructions."
            : $"Review pull request #{pr}, round {rnd} of {maxRounds}. The brief follows this message: read the "
              + "plan and the diff yourself as it says. Reply with exactly one JSON object following your instructions.";
        if (ctx.Tool is { IsOpencode: false } other)
        {
            return CallOneShot(r, ctx, other, pr, rnd, model, message, brief, tmp, timeoutMinutes, plan, cancel, stream, templates);
        }

        var (name, key) = plan ? ("plan-reviewer", "findings") : ("reviewer", "comments");
        var env = ReviewerConfig(r, tmp, name, templates, folders: ctx.Folders);
        List<string> tail = [.. r.Private, "--agent", $"aiflow-{name}", "--format", "json"];
        if (model.Length > 0)
        {
            tail.AddRange(["--model", model]);
        }

        if (ctx.Tool is { Effort.Length: > 0 } tool)
        {
            tail.AddRange(["--variant", tool.Effort]); // the reasoning variant of the model
        }

        string[] title =
        [
            "--title",
            plan
                ? Lang.L($"aiflow: ревью плана PR #{pr}", $"aiflow: plan review of PR #{pr}")
                : Lang.L($"aiflow: ревью PR #{pr}, раунд {rnd}", $"aiflow: review of PR #{pr}, round {rnd}"),
        ];
        var pure = new List<string>();
        var last = string.Empty;
        var err = string.Empty;
        IReadOnlyList<JsonObject> events = [];

        (int Code, string Text, string? Session, long Steps) OneRun(List<string> cmd, string text, int attempt, bool repair,
            string? where = null)
        {
            var here = where ?? r.Cwd;
            var seen = new List<JsonObject>();
            var started = Time.Iso(ctx.Clock);

            void Progress(JsonObject ev)
            {
                seen.Add(ev);
                var type = Py.AsString(ev["type"]);
                var doing = type == "tool_use" ? ToolNote(Py.Or(ev["part"], null) as JsonObject) : null;
                if (doing is { Length: > 0 } || type == "step_finish")
                {
                    var u = EventsUsage(seen);
                    ctx.SetPhase(plan ? "plan_reviewer" : "reviewer", new JsonObject
                    {
                        ["round"] = rnd,
                        ["session"] = ev["sessionID"]?.DeepClone(),
                        ["steps"] = u["steps"]!.DeepClone(),
                        ["tokens"] = (long)u["input"]! + (long)u["output"]! + (long)u["cache_write"]!,
                        ["doing"] = doing is { Length: > 0 } ? doing : ctx.PhaseDetail("doing")?.DeepClone(),
                    });
                }
            }

            StreamResult result;
            JsonObject usage;
            try
            {
                result = stream(cmd, env, here, text, timeoutMinutes * 60, idleMinutes * 60, Progress, cancel);
                events = result.Events;
                err = result.Err;
            }
            finally
            {
                // the usage is recorded for a failed run too: its tokens are spent
                usage = EventsUsage(seen);
                var session = seen.Select(ev => ev["sessionID"]).FirstOrDefault(Py.Truthy);
                if ((long)usage["steps"]! > 0 || session is not null)
                {
                    var entry = new JsonObject
                    {
                        ["session"] = session?.DeepClone(),
                        ["round"] = rnd,
                        ["attempt"] = attempt,
                        ["at"] = started,
                        ["pr"] = pr,
                        ["model"] = model.Length > 0 ? model : "opencode",
                        ["dir"] = PyPath.Pure(here),
                    };
                    if (plan)
                    {
                        entry["kind"] = "plan";
                    }

                    if (repair)
                    {
                        entry["repair"] = true;
                    }

                    if (attempt == 0)
                    {
                        entry["resumed"] = true;
                    }

                    foreach (var (k, v) in usage)
                    {
                        entry[k] = v?.DeepClone();
                    }

                    RecordReviewer(ctx.Root, ctx.Task, entry);
                    ctx.ReviewerSession = session is null ? null : Py.Str(session);
                }
            }

            var sessionId = seen.Select(ev => ev["sessionID"]).FirstOrDefault(Py.Truthy);
            var answer = EventsText(result.Events);
            return (result.Code, answer.Length > 0 ? answer : result.Other, sessionId is null ? null : Py.Str(sessionId),
                (long)usage["steps"]!);
        }

        string? resumeDir = null;
        if (resume is { } back)
        {
            // opencode keeps a session under the folder it was started in. A round started from a subfolder and
            // continued from the root made opencode start a second instance there: the model answered under the
            // subfolder, `opencode run` listened to the root and never ended. So the session is continued from its own
            // folder when that is inside the working copy; from a foreign folder it is not continued.
            var where = SessionDirectory(r, back.Session);
            if (where is { Length: > 0 } && !SameDir(where, r.Cwd))
            {
                if (Inside(where, r.Cwd) && Directory.Exists(where))
                {
                    resumeDir = where;
                }
                else
                {
                    resume = null;
                }
            }
        }

        var attempts = new List<int>();
        if (resume is not null)
        {
            attempts.Add(0);
        }

        attempts.AddRange(Enumerable.Range(1, ParseAttempts));
        foreach (var attempt in attempts)
        {
            int code;
            string? session;
            long steps;
            if (attempt == 0)
            {
                // the continuation of the last round's session
                var again = $"Continue the review of pull request #{pr}: round {rnd} of {maxRounds}. The brief follows this "
                    + "message. Reply with exactly one JSON object following your instructions.";
                try
                {
                    (code, last, session, steps) = OneRun([r.Opencode, "run", again, "--session", resume!.Value.Session, .. tail],
                        resume.Value.Input, attempt, false, resumeDir);
                }
                catch (Exception e) when (e is ReviewerStalled or RunTimeoutException)
                {
                    continue; // a hung continuation: a new session with the full brief, not a failed review
                }
            }
            else
            {
                (code, last, session, steps) = OneRun([r.Opencode, "run", .. pure, message, .. tail, .. title], brief, attempt, false);
            }

            var data = CoerceReply(ExtractJson(last), key);
            if (data is not null)
            {
                return data;
            }

            if (session is { Length: > 0 } && (steps > 0 || last.Trim(PyWhitespace).Length > 0))
            {
                // The model worked, but its answer is not in the schema: the turn ended on a refused tool call or with
                // text in another form. The same session is asked to send the answer: a minute, not a new review.
                var (_, fixedText, _, _) = OneRun(
                    [r.Opencode, "run", .. pure, RepairMessage(key, last.Trim(PyWhitespace).Length > 0), "--session", session, .. tail],
                    string.Empty, attempt, true);
                data = CoerceReply(ExtractJson(fixedText), key);
                if (data is not null)
                {
                    return data;
                }

                last = fixedText.Trim(PyWhitespace).Length > 0 ? fixedText : last;
            }
            else if (code != 0 && last.Trim(PyWhitespace).Length == 0 && pure.Count == 0 && attempt != 0 && r.Private.Count == 0)
            {
                // opencode failed before the model answered. A built-in plugin of opencode can break in the project
                // folder; the reviewer needs none of them, so the next attempt runs without them. opencode 2 has no --pure.
                pure = ["--pure"];
            }
        }

        var why = ReviewerFailure(r, model, events);
        if (why.Length > 0)
        {
            throw new ReviewError(why);
        }

        var end = last.Trim(PyWhitespace).Length > 0 ? Tail(last, 2000) : Lang.L("(пусто)", "(empty)");
        throw new ReviewError(Lang.L("ревьюер не вернул валидный JSON. Конец вывода:\n",
                "the reviewer did not return valid JSON. The end of the output:\n") + end
            + (err.Length > 0 ? $"\nstderr opencode: {Tail(err, 800)}" : string.Empty));
    }

    /// <summary>
    /// <c>session_directory</c>: the folder opencode keeps the session under; null when it is not known (the session is
    /// not listed, opencode did not answer).
    /// </summary>
    public static string? SessionDirectory(IReviewRunner r, string session)
    {
        JsonArray rows;
        try
        {
            var output = r.Run([r.Opencode, "session", "list", .. r.Private, "--format", "json", "-n", "200"], r.PlainEnv,
                check: false, timeout: 60).Stdout;
            var at = output.IndexOf('[', StringComparison.Ordinal);
            if (at < 0)
            {
                return null;
            }

            if (PyJson.Parse(output[at..]) is not JsonArray list)
            {
                return null;
            }

            rows = list;
        }
        catch (Exception)
        {
            return null;
        }

        foreach (var x in rows)
        {
            if (x is JsonObject row && Py.AsString(row["id"]) == session)
            {
                var dir = Py.Truthy(row["directory"]) ? Py.Str(row["directory"]) : string.Empty;
                return dir.Length > 0 ? dir : null;
            }
        }

        return null;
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
            full = PyPath.Resolve(p);
            if (OperatingSystem.IsWindows() && full.Contains('~', StringComparison.Ordinal) && Directory.Exists(full))
            {
                full = LongPath(full);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            full = Path.GetFullPath(p);
        }

        full = PyPath.Pure(full);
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

        var top = p.Stdout.Trim(PyWhitespace);
        return p.ExitCode == 0 && top.Length > 0 ? PyPath.Pure(top) : here;
    }

    /// <summary><c>find_task</c>: the task of the PR.</summary>
    public static JsonObject? FindTask(string root, long pr) =>
        new Store(root).Tasks().FirstOrDefault(t => Py.Int(t["pr"]) == pr && t["pr"] is JsonValue v
            && v.GetValueKind() == JsonValueKind.Number);

    internal static readonly char[] PyWhitespace = [' ', '\t', '\n', '\r', '\v', '\f', '\x1c', '\x1d', '\x1e', '\x1f', '\x85', '\xa0', '\u1680',
        '\u2000', '\u2001', '\u2002', '\u2003', '\u2004', '\u2005', '\u2006', '\u2007', '\u2008', '\u2009', '\u200a',
        '\u2028', '\u2029', '\u202f', '\u205f', '\u3000'];

    internal static string Head(string s, int n) => s.Length <= n ? s : s[..n];

    internal static string Tail(string s, int n) => s.Length <= n ? s : s[^n..];

    private static long IntOr0(JsonNode? node) => Py.Truthy(node) ? Py.Int(node) ?? 0 : 0;

    private static double FloatOr0(JsonNode? node)
    {
        if (!Py.Truthy(node))
        {
            return 0;
        }

        if (node is JsonValue v && v.GetValueKind() == JsonValueKind.Number)
        {
            return double.Parse(PyJson.NumberText(v), CultureInfo.InvariantCulture);
        }

        return double.TryParse(Py.Str(node).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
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
