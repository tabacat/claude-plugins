using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Queue.Prompts;

/// <summary>
/// The texts that start and wake the sessions of tasks, and what goes into them: the search rule, the task text, the
/// dependencies of the task, the neighbour projects, the user's amendments.
/// </summary>
public static partial class Prompts
{
    /// <summary>Who answers questions about the code.</summary>
    public static readonly IReadOnlyList<string> Explorers = ["aiflow", "project"];

    /// <summary>The start of the code search rule: what to read in full, and the LSP tool for one symbol.</summary>
    public const string SearchHead =
        "How to search the code. A file that you change, or that your decision depends on: read it yourself, one time, in "
        + "full, with Read. Where a symbol is declared, who calls or implements it, every usage: the LSP tool (deferred: "
        + "load it with ToolSearch, `select:LSP`). ";

    /// <summary>The end of the code search rule: why not with Bash.</summary>
    public const string SearchTail =
        " Do not answer such questions with grep, sed or cat through Bash: you pay for their full output in each later request.";

    /// <summary>
    /// The longest task text in the first message, in code points; a longer task goes as the path of its file.
    /// </summary>
    public const int TaskInlineMax = 12000;

    /// <summary>The line after the task text; <see cref="WithSearchRule"/> puts the rules after it.</summary>
    public const string TaskEnd = "(end of the task)";

    /// <summary>What the field <c>user_message</c> of a task is and how it relates to the field <c>text</c>.</summary>
    public const string UserMessageRule =
        "user_message is the user's own words, text is the coordinator's wording and can omit things: do everything that "
        + "the user asked. Ignore only what is clearly not about this task.";

    /// <summary>The setting <c>explorer</c>: <c>aiflow</c> (also for an unknown value) or <c>project</c>.</summary>
    public static string ExplorerMode(JsonObject cfg)
    {
        var v = JsonRead.Str(JsonRead.Or(cfg["explorer"], "aiflow")).ToLowerInvariant();
        return Explorers.Contains(v) ? v : "aiflow";
    }

    /// <summary>
    /// The search hook mode <c>note</c>, <c>deny</c> or <c>off</c>. <c>true</c> of an earlier version is the default
    /// (<c>deny</c>), <c>false</c> is off.
    /// </summary>
    public static string GuardMode(JsonObject cfg)
    {
        var node = cfg.TryGetPropertyValue("search_guard", out var value) ? value : "deny";
        if (node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.False)
        {
            return "off";
        }

        var s = JsonRead.Str(node).ToLowerInvariant();
        return s is "off" or "false" or "none" ? "off" : s == "note" ? "note" : "deny";
    }

    /// <summary>The session is told in advance that a symbol search over the tree is refused.</summary>
    public static string GuardNote(JsonObject cfg) =>
        GuardMode(cfg) != "deny"
            ? string.Empty
            : " aiflow refuses a search for a symbol over a directory or the whole tree: the refusal names what still works.";

    /// <summary>
    /// The code search rule of the first message of a session. With <c>explorer: project</c> the tools of aiflow are
    /// not named: the project's CLAUDE.md and agents decide.
    /// </summary>
    public static string SearchRule(JsonObject cfg)
    {
        if (ExplorerMode(cfg) == "project")
        {
            return SearchHead + "A bigger question: the subagent or the tool that the project CLAUDE.md names, several "
                + "questions in parallel." + SearchTail + GuardNote(cfg);
        }

        return SearchHead + "A bigger question: the aiflow:explorer subagent, several in parallel." + SearchTail + GuardNote(cfg);
    }

    /// <summary>
    /// The task right in the first message: its text, the user's messages, the design link. A task longer than
    /// <see cref="TaskInlineMax"/> code points goes as the path of its file.
    /// </summary>
    public static string TaskText(Store store, JsonObject t)
    {
        var text = StrOr(t["text"]);
        var parts = new List<string> { $"Task text:\n{text.Trim()}" };
        var said = OwnWords(t);
        if (said.Length > 0)
        {
            parts.Add($"user_message (the user's own messages, as written):\n{said}");
        }

        if (JsonRead.Truthy(t["ui"]))
        {
            parts.Add($"ui (link to the design artifact for the interface): {JsonRead.Str(t["ui"])}");
        }

        var body = string.Join("\n\n", parts);
        if (CodePoints(body) > TaskInlineMax)
        {
            return $"Task file: {store.TaskPath(JsonRead.Str(t["id"]))}. The task is too long for this message: read its fields "
                + "text, user_message and ui.\n";
        }

        return $"{body}\n{TaskEnd}\n";
    }

    /// <summary>
    /// The user's messages of the task; empty when <c>text</c> has the same words, also when it only splits them into a
    /// list.
    /// </summary>
    private static string OwnWords(JsonObject t)
    {
        var said = ServiceBlocks().Replace(StrOr(t["user_message"]), string.Empty).Trim();
        return Words(StrOr(t["text"])).Contains(Words(said), StringComparison.Ordinal) ? string.Empty : said;

        static string Words(string s) => $" {string.Join(' ', Word().Matches(ListMarks().Replace(s, string.Empty)).Select(m => m.Value))} ";
    }

    /// <summary>
    /// The setting <c>test_command</c>, the test command of the project, its whitespace collapsed; empty when not set.
    /// </summary>
    public static string TestCommand(JsonObject cfg) => string.Join(' ', SplitWords(StrOr(cfg["test_command"])));

    /// <summary>The rule that tests run only with <c>test_command</c>; empty without the setting.</summary>
    public static string TestRule(JsonObject cfg)
    {
        var cmd = TestCommand(cfg);
        if (cmd.Length == 0)
        {
            return string.Empty;
        }

        var where = cmd.Contains("{args}", StringComparison.Ordinal)
            ? "In place of {args} put what you would give the test runner (a test project, a filter)"
            : "Add what you would give the test runner (a test project, a filter) at its end";
        return $"Tests of this project run only with this command (test_command in .aiflow/config.json): `{cmd}`. "
            + $"{where}; with nothing it runs all the tests. Never run a test runner directly (dotnet test, pytest, "
            + "npm test, vitest, go test and the like), also not for one test: aiflow refuses it. The build, the "
            + "linter and the type check run as usual.";
    }

    /// <summary>
    /// The protected paths of the project and those this task may change, from the project setting (not the default
    /// list of the worker's rules).
    /// </summary>
    public static string ProtectedNote(JsonObject t, JsonObject cfg)
    {
        var prot = Items(cfg["protected_paths"]).Select(JsonRead.Str).ToList();
        var allowed = AllowedPaths(t);
        if (prot.Count == 0)
        {
            return "The project has no protected paths (protected_paths is empty): change any file the plan needs, "
                + "also .github/, configs, lock files and migrations, without asking.\n";
        }

        var note = "Protected paths of the project (protected_paths): " + string.Join(", ", prot) + ".";
        if (allowed.Count > 0)
        {
            note += " This task may change: " + string.Join(", ", allowed) + ".";
        }

        return note + " Other files are not protected. A change that the task needs in a protected path that it may "
            + "not change: do not leave it out and do not revert it. Report blocked with the summary \"protected path "
            + "<glob>: <why>\": " + (JsonRead.Truthy(t["goal"]) ? "aiflow answers by itself (this task belongs to a goal)" : "the user allows the path")
            + ", and aiflow wakes you." + KeptPathsNote(t, cfg) + "\n";
    }

    // the paths this task may change: allowed by the user, or by aiflow to a task of a goal
    private static List<string> AllowedPaths(JsonObject t) =>
        [.. Items(t["allowed_protected_paths"]).Concat(Items(t["goal_allowed_paths"])).Select(JsonRead.Str).Distinct()];

    // the paths that a task of a goal does not get at night
    private static string KeptPathsNote(JsonObject t, JsonObject cfg) =>
        JsonRead.Truthy(t["goal"]) && Items(cfg["goal_keep_paths"]).Select(JsonRead.Str).ToList() is { Count: > 0 } kept
            ? $" Only the user allows these paths, and nobody is there now: {string.Join(", ", kept)}. Do the task without them "
              + "if you can."
            : string.Empty;

    /// <summary>
    /// The answer to a session that asked for protected paths: which it may change now, who allowed them, and for a task
    /// of a goal the paths that it does not get.
    /// </summary>
    public static string PathsAllowedPrompt(JsonObject t, JsonObject cfg, IReadOnlyList<string> paths)
    {
        var id = JsonRead.Str(t["id"]);
        var byUser = Items(t["allowed_protected_paths"]).Select(JsonRead.Str).ToList();
        var byAiflow = Items(t["goal_allowed_paths"]).Select(JsonRead.Str).Any(p => paths.Contains(p) && !byUser.Contains(p));
        if (!byAiflow)
        {
            return $"The user allowed these protected paths for task {id}: {string.Join(", ", paths)}. You can change them now. "
                + "Continue the work.";
        }

        var refused = ProtectedPaths.WantedPaths(t, null, cfg);
        return $"aiflow itself, not a person, allowed these protected paths for task {id}, because it belongs to a goal that runs "
            + $"unattended: {string.Join(", ", paths)}. You can change them now. "
            + (refused.Count > 0
                ? $"Not allowed: {string.Join(", ", refused)}. Only the user allows them, and nobody is there now: do the task without "
                  + "them, and say in the PR what is left. "
                : string.Empty)
            + "Continue the work.";
    }

    /// <summary>
    /// The protected paths for the planner: a plan that needs one asks the user for it with the plan, so that the worker
    /// does not stop at the file later. Nothing when the project has no protected paths.
    /// </summary>
    public static string PlannerProtectedNote(JsonObject t, JsonObject cfg)
    {
        var prot = Items(cfg["protected_paths"]).Select(JsonRead.Str).ToList();
        if (prot.Count == 0)
        {
            return string.Empty;
        }

        var allowed = AllowedPaths(t);
        var head = "Protected paths of the project (protected_paths): " + string.Join(", ", prot) + "."
            + (allowed.Count > 0 ? " This task may change: " + string.Join(", ", allowed) + "." : string.Empty);
        if (JsonRead.Truthy(t["goal"]))
        {
            return head + " aiflow allows a path to this task by itself, because the task belongs to a goal. If the task needs a "
                + "change in a path that it may not change, do not leave that change out: name the path in your last message, "
                + $"with the reason, on its own line: protected path '<glob>': <why>.{KeptPathsNote(t, cfg)}\n";
        }

        return head
            + " Only the user allows a protected path. If the task needs a change in one that it may not change, do not "
            + "leave that change out of the plan or the instructions: ask the user for the path in your last message, "
            + $"with the reason and the command on its own line: aiflow allow-path {JsonRead.Str(t["id"])} '<glob>'.\n";
    }

    /// <summary>Who "coordinator" is, and how a task session hands work to it.</summary>
    public const string CoordinatorRule =
        "The user's words \"coordinator\" and \"orchestrator\" («координатор», «оркестратор») mean the orchestrator of this "
        + "project. To hand it work, queue the tasks yourself, also when its chat is closed: `aiflow status --intake-rules`, "
        + "then `aiflow enqueue` (JSON on stdin), or `aiflow amend <id> --file <file>` for a queued task. Then tell the user "
        + "what you queued. Do not look for its chat and do not write to other sessions, never to aiflow-home: SendMessage "
        + "is only for your own subagents.";

    /// <summary>
    /// Puts the search rule, the test rule and <see cref="CoordinatorRule"/> right after the task, before the paths and
    /// the reports: at the end of a long message they were not noticed. Every first message of a task session goes
    /// through here.
    /// </summary>
    public static string WithSearchRule(string prompt, JsonObject cfg)
    {
        var rule = string.Join("\n", new[] { SearchRule(cfg), TestRule(cfg), CoordinatorRule }.Where(x => x.Length > 0));
        var at = prompt.IndexOf(TaskEnd, StringComparison.Ordinal);
        if (at == -1)
        {
            at = prompt.IndexOf("Task file", StringComparison.Ordinal);
        }

        var end = at != -1 ? prompt.IndexOf('\n', at) : -1;
        if (end == -1)
        {
            return rule + "\n" + prompt;
        }

        return prompt[..(end + 1)] + rule + "\n" + prompt[(end + 1)..];
    }

    /// <summary><see cref="UserMessageRule"/> when the message has the field <c>user_message</c>.</summary>
    public static string UserMessageNote(JsonObject t) => OwnWords(t).Length > 0 ? UserMessageRule + "\n" : string.Empty;

    // the value as text; a missing, empty, zero or false value is ""
    private static string StrOr(JsonNode? node) => JsonRead.Truthy(node) ? JsonRead.Str(node) : string.Empty;

    // the value of the key as text: a missing key is the fallback, a present null is "None"
    private static string Get(JsonObject t, string key, string fallback = "") =>
        t.TryGetPropertyValue(key, out var value) ? JsonRead.Str(value) : fallback;

    // the items of a list setting; a value that is not a list is no items
    private static IEnumerable<JsonNode?> Items(JsonNode? node) => JsonRead.Or(node, null) as JsonArray ?? [];

    // the words between runs of white space, no empty ones
    private static string[] SplitWords(string s) => s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    // the length in code points, not UTF-16 units
    private static int CodePoints(string s) => s.EnumerateRunes().Count();

    // the first n code points
    private static string HeadCodePoints(string s, int n) => string.Concat(s.EnumerateRunes().Take(n).Select(r => r.ToString()));

    // the numbers and the dashes of a list
    [GeneratedRegex(@"^\s*(\d+[.)]|[-*•])\s+", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ListMarks();

    // a word, or a run of signs that carries a meaning (a path, an operator)
    [GeneratedRegex(@"[\p{L}\p{N}]+|[^\p{L}\p{N}\s.,;:!?]+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    // Claude Code service blocks are not the user's words (tasks before 0.2.165)
    [GeneratedRegex(@"<(task-notification|system-reminder)>.*?</\1>\s*", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ServiceBlocks();
}
