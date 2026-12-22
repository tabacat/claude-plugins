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

    /// <summary>The start of the code search rule: what to read in full and what not to search with Bash.</summary>
    public const string SearchHead =
        "How to search the code. There are two cases. "
        + "1) A file that you change, or that your decision depends on: read it yourself, one time, in full, with Read. "
        + "2) A question about the code base (where is X declared, who calls or creates X, every usage of a symbol, "
        + "how many places; for example \"every place that creates TaxonRefDto\"): do not answer it with grep, git grep, "
        + "sed or cat through Bash. Their full output stays in your context and you pay for it in each later request. ";

    /// <summary>The part of the code search rule about one symbol: the LSP tool first.</summary>
    public const string LspRule =
        "For one symbol (where it is declared, its signature, who calls or implements it, every usage) use the "
        + "LSP tool first: workspaceSymbol, goToDefinition, findReferences, documentSymbol give a few exact lines "
        + "in one call. It is deferred: load it one time with ToolSearch, `select:LSP`. ";

    /// <summary>
    /// The longest task text in the first message, in code points; a longer task goes as the path of its file.
    /// </summary>
    public const int TaskInlineMax = 12000;

    /// <summary>The line after the task text; <see cref="WithSearchRule"/> puts the rules after it.</summary>
    public const string TaskEnd = "(end of the task)";

    /// <summary>What the field <c>user_message</c> of a task is and how it relates to the field <c>text</c>.</summary>
    public const string UserMessageRule =
        "The field user_message is the user's own messages, as written, from which the coordinator made this task; "
        + "the field text is the coordinator's wording and can omit things. The task is what the user asked in "
        + "user_message (text adds the coordinator's clarifications): do not drop a request because text does not have it. "
        + "Ignore only what is clearly not about this task (a question about the queue state, a greeting).";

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
            : " aiflow refuses a search for a symbol over a directory or the whole tree in this session (git grep, "
              + "grep -r, rg, the Grep tool): the refusal names what still works.";

    /// <summary>
    /// The code search rule of the first message of a session. With <c>explorer: project</c> the tools of aiflow are
    /// not named: the project's CLAUDE.md and agents decide.
    /// </summary>
    public static string SearchRule(JsonObject cfg)
    {
        if (ExplorerMode(cfg) == "project")
        {
            return SearchHead + LspRule + "A bigger question (several symbols, how a flow goes through the "
                + "code): the way the project CLAUDE.md says, to the subagent or the tool that "
                + "it names (several questions in parallel)." + GuardNote(cfg);
        }

        return SearchHead + LspRule + "A bigger question (several symbols, how a flow goes through the code): the "
            + "aiflow:explorer subagent, several in parallel." + GuardNote(cfg);
    }

    /// <summary>
    /// The task right in the first message: its text, the user's messages, the design link. A task longer than
    /// <see cref="TaskInlineMax"/> code points goes as the path of its file.
    /// </summary>
    public static string TaskText(Store store, JsonObject t)
    {
        var text = StrOr(t["text"]);
        var parts = new List<string> { $"Task text:\n{text.Trim()}" };
        var said = ServiceBlocks().Replace(StrOr(t["user_message"]), string.Empty).Trim();
        if (said.Length > 0 && !text.Contains(said, StringComparison.Ordinal))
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
        var allowed = Items(t["allowed_protected_paths"]).Select(JsonRead.Str).ToList();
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
            + "<glob>: <why>\": the user allows the path, and aiflow wakes you.\n";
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

        var allowed = Items(t["allowed_protected_paths"]).Select(JsonRead.Str).ToList();
        return "Protected paths of the project (protected_paths): " + string.Join(", ", prot) + "."
            + (allowed.Count > 0 ? " This task may change: " + string.Join(", ", allowed) + "." : string.Empty)
            + " Only the user allows a protected path. If the task needs a change in one that it may not change, do not "
            + "leave that change out of the plan or the instructions: ask the user for the path in your last message, "
            + $"with the reason and the command on its own line: aiflow allow-path {JsonRead.Str(t["id"])} '<glob>'.\n";
    }

    /// <summary>Who "coordinator" is, and how a task session hands work to it.</summary>
    public const string CoordinatorRule =
        "The user's words \"coordinator\" and \"orchestrator\" («координатор», «оркестратор») always mean the "
        + "orchestrator of this project: the chat that puts tasks into its queue. To hand it work (\"write to the "
        + "coordinator\", \"let it give out the tasks\"), queue the tasks yourself: read `aiflow status --intake-rules`, "
        + "then `aiflow enqueue` (JSON on stdin); to add to a queued task: `aiflow amend <id> --file <file>`. This works "
        + "also when its chat is closed. Then tell the user what you queued. Do not look for a chat or a session name in "
        + "the code, the state files or the session list, and do not send messages to other sessions: SendMessage is "
        + "only for your own subagents. The chat aiflow-home belongs to the user: never write to it.";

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

    /// <summary><see cref="UserMessageRule"/> for a task with <c>user_message</c>.</summary>
    public static string UserMessageNote(JsonObject t) => JsonRead.Truthy(t["user_message"]) ? UserMessageRule + "\n" : string.Empty;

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

    // Claude Code service blocks are not the user's words (tasks before 0.2.165)
    [GeneratedRegex(@"<(task-notification|system-reminder)>.*?</\1>\s*", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ServiceBlocks();
}
