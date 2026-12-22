using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>The seam of the reviewer call of <see cref="PlanReview.Main"/>.</summary>
public delegate JsonObject PlanReviewerCall(IReviewRunner r, ReviewContext ctx, long pr, string model, string brief,
    string tmp, double idleMinutes);

/// <summary>What <see cref="PlanReview.Main"/> takes from outside; the tests give fakes.</summary>
public sealed class PlanReviewSeams
{
    /// <summary>The project root; throws <see cref="AiflowError"/> outside a repository.</summary>
    public Func<string> RepoRoot { get; init; } = () => ProcessRunner.RepoRoot();

    /// <summary>Finds a program by its name; null: there is none.</summary>
    public Func<string, string?> Which { get; init; } = ProcessRunner.Which;

    /// <summary>Finds the opencode program; null: there is none.</summary>
    public Func<string?> OpencodeExe { get; init; } = () => Opencode.Exe();

    /// <summary>Whether this opencode takes <c>--variant</c> (<see cref="Opencode.TakesVariant"/>).</summary>
    public Func<string, bool> TakesVariant { get; init; } = exe => Opencode.TakesVariant(exe);

    /// <summary>The top of the working copy (<see cref="Reviewer.WorkTop"/>).</summary>
    public Func<string> WorkTop { get; init; } = () => Reviewer.WorkTop();

    /// <summary>Makes the runner of gh and opencode: (gh, opencode, cwd).</summary>
    public Func<string, string, string, IReviewRunner> Runner { get; init; } = (gh, oc, cwd) => new ReviewRunner(gh, oc, null, cwd);

    /// <summary>The call of the plan reviewer; null: the real one.</summary>
    public PlanReviewerCall? CallReviewer { get; init; }

    /// <summary>The seams of the reviewer's holder session (<see cref="Reviewer.CallReviewer"/>); null: the real ones.</summary>
    public Aiflow.Tools.Sessions.HostedSeams? Hosted { get; init; }

    /// <summary>The clock of the result and the phase.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>
/// The review of the plan before the user sees it (<c>aiflow review-plan --pr N</c>, started by the queue). The result
/// goes to <c>.aiflow/&lt;id&gt;/plan-review.json</c> and to a PR comment. Nothing blocks: a failure is a result too.
/// </summary>
public static class PlanReview
{
    /// <summary>
    /// The first line of the PR comment. It starts with "&lt;!-- aiflow": the queue does not take it for a human
    /// comment.
    /// </summary>
    public const string Marker = "<!-- aiflow:plan-review -->";

    /// <summary>The known severities of a finding on the plan.</summary>
    public static readonly IReadOnlyList<string> Severities = ["blocking", "question", "nit"];

    private const string Usage = "usage: aiflow review-plan [-h] --pr PR";

    /// <summary>The brief of the plan reviewer: it reads the plan and the code itself.</summary>
    public static string PlanBrief(long n, JsonObject pr, string baseBranch, JsonObject? task, IEnumerable<JsonObject> others)
    {
        var title = pr.ContainsKey("title") ? JsonRead.Str(pr["title"]) : string.Empty;
        var output = new StringBuilder(
            $"# Plan in PR #{n}: {title}\n\nBase branch: {baseBranch}. The current directory is the repository. "
            + "The work has not started: the PR carries only the plan and, for a task with an interface, sometimes a UI "
            + "draft (a commit `draft: …` with a component and its Storybook stories; do not review its code). "
            + $"Read the plan: `gh pr view {n}`. Then read the repository files that the plan names, to check its "
            + "statements about the code.\n"
            + ReviewTexts.ProjectRules(baseBranch));
        var text = (JsonRead.Truthy(task?["text"]) ? JsonRead.Str(task!["text"]) : string.Empty).Trim(Reviewer.Whitespace);
        if (text.Length > 0)
        {
            output.Append("\n# Task text (what the user asked for)\n\n").Append(text).Append('\n')
                .Append(ReviewTexts.UserMessageSection(task));
        }

        var amend = ReviewTexts.FormatAmendments(task);
        if (amend.Length > 0)
        {
            output.Append('\n').Append(amend);
        }

        var list = others.ToList();
        if (list.Count > 0)
        {
            output.Append("\n# Other tasks in work\n\nA plan that changes the same area as one of them needs a note in ")
                .Append("\"Risks and overlaps\".\n\n")
                .Append(string.Join("\n", list.Select(o =>
                    $"- {JsonRead.Str(o["id"])}: {(o.ContainsKey("title") ? JsonRead.Str(o["title"]) : string.Empty)}")))
                .Append('\n');
        }

        return output.ToString();
    }

    /// <summary>
    /// The findings of the plan reviewer and its summary. An unknown severity is blocking: the planner answers it.
    /// </summary>
    public static (List<JsonObject> Findings, string Summary) NormalizePlan(JsonObject data)
    {
        var findings = new List<JsonObject>();
        if (JsonRead.Truthy(data["findings"]) && data["findings"] is JsonArray items)
        {
            foreach (var item in items)
            {
                if (item is not JsonObject f || Text(f["text"]).Length == 0)
                {
                    continue;
                }

                var sev = Text(f["severity"]).ToLowerInvariant();
                findings.Add(new JsonObject
                {
                    ["severity"] = Severities.Contains(sev) ? sev : "blocking",
                    ["section"] = Text(f["section"]),
                    ["text"] = JsonRead.Str(f["text"]).Trim(Reviewer.Whitespace),
                });
            }
        }

        return (findings, Text(data["summary"]));
    }

    /// <summary>The findings as a numbered list: "1. [blocking] (Files) text".</summary>
    public static string FormatPlanFindings(IReadOnlyList<JsonObject> findings) =>
        string.Join("\n", findings.Select((f, i) =>
        {
            var section = JsonRead.Str(f["section"]);
            return $"{(i + 1).ToString(CultureInfo.InvariantCulture)}. [{JsonRead.Str(f["severity"])}]"
                + (section.Length > 0 ? $" ({section})" : string.Empty) + $" {JsonRead.Str(f["text"])}";
        }));

    /// <summary>The PR comment of the plan review.</summary>
    public static string FormatPlanBody(IReadOnlyList<JsonObject> findings, string summary)
    {
        var head = findings.Count == 0
            ? "no findings"
            : $"findings: {findings.Count}";
        var parts = new List<string> { Marker, $"**AI plan review**: {head}", string.Empty };
        if (summary.Length > 0)
        {
            parts.AddRange([summary, string.Empty]);
        }

        if (findings.Count > 0)
        {
            parts.AddRange([FormatPlanFindings(findings), string.Empty,
                "The findings are advice: the planner answers each one, and you decide whether to approve the plan."]);
        }

        return string.Join("\n", parts);
    }

    /// <summary>
    /// The command <c>aiflow review-plan --pr N</c>. Writes the result as JSON to <paramref name="stdout"/>; the exit
    /// code is 1 for the status "error", 2 for wrong arguments, else 0.
    /// </summary>
    public static int Main(IReadOnlyList<string> argv, TextWriter stdout, TextWriter stderr, PlanReviewSeams? seams = null)
    {
        seams ??= new PlanReviewSeams();
        if (ParseArgs(argv, stdout, stderr) is not { } parsed)
        {
            return argv.Any(a => a is "-h" or "--help") ? 0 : 2;
        }

        var prNumber = parsed;
        var ctx = new ReviewContext(seams.Clock) { Pr = prNumber };
        string root;
        try
        {
            root = seams.RepoRoot();
        }
        catch (AiflowError e)
        {
            stdout.Write(AiflowJson.Line(new JsonObject { ["status"] = "error", ["message"] = e.Message }) + "\n");
            return 1;
        }

        ctx.Root = root;
        var store = new Store(root, seams.Clock);
        var cfg = store.Config();
        var task = Reviewer.FindTask(root, prNumber);
        ctx.Task = task;

        int Done(string status, JsonObject? data = null)
        {
            var output = new JsonObject { ["at"] = Time.Iso(seams.Clock), ["pr"] = prNumber, ["status"] = status };
            foreach (var (key, value) in data ?? [])
            {
                output[key] = value?.DeepClone();
            }

            ctx.SetPhase(null);
            if (task is not null)
            {
                try
                {
                    AiflowJson.Write(store.PlanReviewPath(JsonRead.Str(task["id"])), output);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    output["write_error"] = e.Message;
                }
            }

            stdout.Write(AiflowJson.Text(output));
            return status != "error" ? 0 : 1;
        }

        var gh = seams.Which("gh");
        var (tool, toolError) = ReviewerTools.Resolve(cfg, seams.Which, seams.OpencodeExe, seams.TakesVariant);
        if (string.IsNullOrEmpty(gh))
        {
            return Done("error", new JsonObject
            {
                ["message"] = tool?.IsOpencode == false ? Lang.L("нужен gh", "gh is needed") : Lang.L("нужны gh и opencode", "gh and opencode are needed"),
            });
        }

        if (tool is null)
        {
            return Done("error", new JsonObject { ["message"] = toolError });
        }

        ctx.Tool = tool;
        var r = seams.Runner(gh, tool.Exe, seams.WorkTop());
        if (ReviewerTools.LoginError(r, tool) is { } signIn)
        {
            return Done("error", new JsonObject { ["message"] = signIn });
        }

        var tmp = Directory.CreateTempSubdirectory("aiflow-plan-review-").FullName;
        try
        {
            var pr = r.GhJson("pr", "view", prNumber.ToString(CultureInfo.InvariantCulture), "--json", "state,title") as JsonObject
                ?? throw new ReviewError("'NoneType' object has no attribute 'get'");
            var state = JsonRead.AsString(pr["state"]);
            if (state != "OPEN")
            {
                var shown = pr.ContainsKey("state") ? JsonRead.Str(pr["state"]) : "None";
                return Done("error", new JsonObject
                {
                    ["message"] = Lang.L($"PR #{prNumber} не открыт: {shown}", $"PR #{prNumber} is not open: {shown}"),
                });
            }

            var tid = task is null ? null : JsonRead.Str(task["id"]);
            var others = store.Tasks().Where(o => JsonRead.Str(o["id"]) != tid
                && !(JsonRead.AsString(o["state"]) is { } s && TaskStates.Terminal.Contains(s))
                && !(JsonRead.AsString(o["kind"]) is { } k && TaskStates.TalkKinds.Contains(k)));
            var folders = Reviewer.Folders(cfg, task);
            ctx.Folders = folders.Dirs;
            ctx.BaseBranch = JsonRead.Str(cfg["base_branch"]);
            var brief = PlanBrief(prNumber, pr, ctx.BaseBranch, task, others) + folders.Block;
            var model = JsonRead.Truthy(cfg["reviewer_model"]) ? JsonRead.Str(cfg["reviewer_model"]) : string.Empty;
            var idle = JsonRead.Truthy(cfg["reviewer_idle_minutes"])
                ? double.Parse(JsonRead.Str(cfg["reviewer_idle_minutes"]), NumberStyles.Float, CultureInfo.InvariantCulture)
                : 5;
            var call = seams.CallReviewer ?? ((runner, c, n, m, b, t, i) =>
                Reviewer.CallReviewer(runner, c, n, 1, 1, m, b, t, idleMinutes: i, plan: true, hosted: seams.Hosted));
            var data = call(r, ctx, prNumber, model, brief, tmp, idle);
            var (findings, summary) = NormalizePlan(data);
            var body = Path.Combine(tmp, "plan-review.md");
            File.WriteAllText(body, AiflowJson.TextMode(FormatPlanBody(findings, summary)), new UTF8Encoding(false));
            var posted = r.GhRun(["pr", "comment", prNumber.ToString(CultureInfo.InvariantCulture), "--body-file", body],
                check: false).ExitCode == 0;
            return Done(findings.Count > 0 ? "findings" : "ok", new JsonObject
            {
                ["summary"] = summary,
                ["findings"] = new JsonArray([.. findings]),
                ["posted"] = posted,
                ["session"] = ctx.ReviewerSession,
                ["hosted_sid"] = ctx.ReviewerHostedSid,
            });
        }
        catch (Exception e)
        {
            // a failed plan review must not hold the task: the queue shows the plan to the user
            return Done("error", new JsonObject { ["message"] = Reviewer.Head(e.Message, 600) });
        }
        finally
        {
            try
            {
                Directory.Delete(tmp, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a temporary folder that cannot be deleted stays
            }
        }
    }

    /// <summary>The number of <c>--pr N</c>; null after an error or <c>-h</c> (already written).</summary>
    private static long? ParseArgs(IReadOnlyList<string> argv, TextWriter stdout, TextWriter stderr)
    {
        long? pr = null;
        for (var i = 0; i < argv.Count; i++)
        {
            var arg = argv[i];
            if (arg is "-h" or "--help")
            {
                stdout.WriteLine(Usage);
                stdout.WriteLine();
                stdout.WriteLine(Lang.L("AI-ревью плана в pull request'е", "AI review of the plan in a pull request"));
                stdout.WriteLine();
                stdout.WriteLine("options:");
                stdout.WriteLine("  -h, --help  show this help message and exit");
                stdout.WriteLine("  --pr PR");
                return null;
            }

            string? value;
            if (arg == "--pr")
            {
                if (i + 1 >= argv.Count || argv[i + 1].StartsWith('-') && !long.TryParse(argv[i + 1], CultureInfo.InvariantCulture, out _))
                {
                    return Error(stderr, "argument --pr: expected one argument");
                }

                value = argv[++i];
            }
            else if (arg.StartsWith("--pr=", StringComparison.Ordinal))
            {
                value = arg["--pr=".Length..];
            }
            else
            {
                return Error(stderr, "unrecognized arguments: " + string.Join(' ', argv.Skip(i)));
            }

            if (!long.TryParse(value.Trim().Replace("_", string.Empty, StringComparison.Ordinal), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var n))
            {
                return Error(stderr, $"argument --pr: invalid int value: {TextTools.Quoted(value)}");
            }

            pr = n;
        }

        return pr ?? Error(stderr, "the following arguments are required: --pr");
    }

    private static long? Error(TextWriter stderr, string message)
    {
        stderr.WriteLine(Usage);
        stderr.WriteLine($"aiflow review-plan: error: {message}");
        return null;
    }

    private static string Text(JsonNode? node) => (JsonRead.Truthy(node) ? JsonRead.Str(node) : string.Empty).Trim(Reviewer.Whitespace);
}
