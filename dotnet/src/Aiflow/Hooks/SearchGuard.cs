using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Hooks;

/// <summary>
/// <c>search_guard.py</c>: the <c>aiflow hook search-guard</c> hook (PreToolUse and PostToolUse; Bash, PowerShell, Grep
/// and the write tools). In the main session of an aiflow task it stops a search for a symbol over the code tree (deny) or
/// adds a reminder after it (note), as the <c>mode</c> of the session's guard file says. In every task session, its
/// subagents included, it keeps writes inside the worktree (<see cref="WriteFence"/>) and, when the project has a
/// <c>test_command</c>, refuses a direct run of a test runner. Anything unclear lets the call through.
/// </summary>
public static partial class SearchGuard
{
    /// <summary>The comment that lets a search through: the subagent did not answer.</summary>
    public const string Mark = "explore failed";

    // the options of grep and rg that take a value, not a pattern or a path
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "-e", "-f", "-A", "-B", "-C", "-m", "-g", "-t", "-T", "--max-depth", "--max-count", "--glob", "--type",
        "--include", "--exclude", "--exclude-dir", "--color", "--threads",
    };

    // the test runner is the first word of the command (after wrappers such as timeout and npx) and, for some, the next
    private static readonly HashSet<string> Wrappers = new(StringComparer.Ordinal)
    {
        "command", "time", "env", "nice", "nohup", "npx", "pnpx", "bunx", "exec", "xvfb-run",
    };

    private static readonly HashSet<string> Runners = new(StringComparer.Ordinal)
    {
        "pytest", "py.test", "vitest", "jest", "mocha", "ava", "phpunit", "rspec", "nextest", "tox", "nox",
    };

    private static readonly Dictionary<string, string[]> RunnerVerbs = new(StringComparer.Ordinal)
    {
        ["dotnet"] = ["test", "vstest"],
        ["go"] = ["test"],
        ["cargo"] = ["test", "nextest"],
        ["deno"] = ["test"],
        ["bun"] = ["test"],
        ["npm"] = ["test", "t", "tst"],
        ["yarn"] = ["test"],
        ["pnpm"] = ["test", "t"],
        ["mvn"] = ["test", "verify"],
        ["mvnw"] = ["test", "verify"],
        ["gradle"] = ["test", "check"],
        ["gradlew"] = ["test", "check"],
        ["mix"] = ["test"],
        ["playwright"] = ["test"],
        ["ctest"] = [],
        ["swift"] = ["test"],
        ["flutter"] = ["test"],
        ["dart"] = ["test"],
    };

    /// <summary>The bodies of the heredocs of a shell line removed: they are data, not commands.</summary>
    public static string StripHeredocs(string line) => Heredocs.Strip(line);

    /// <summary>
    /// <c>symbol_like</c>: the search pattern is a name from the code (a class, a method, a function, a property), not a
    /// string or a phrase. One identifier word in CamelCase or with an underscore, or after a declaration word.
    /// </summary>
    public static bool SymbolLike(string pattern)
    {
        foreach (var part in AltSplit().Split(pattern))
        {
            var alt = RegexEscapes().Replace(part, " "); // anchors and escapes of the regular expression
            var words = HookIO.SplitWords(alt);
            var declared = false;
            while (words.Count > 0 && Declaration().IsMatch(words[0]))
            {
                declared = true;
                words.RemoveAt(0);
            }

            if (words.Count != 1)
            {
                continue; // a phrase or nothing: this is text
            }

            var word = AfterName().Replace(words[0], string.Empty).Trim('.');
            if (!Identifier().IsMatch(word) || word.Length < 3)
            {
                continue;
            }

            if (declared || word.Contains('_') || LowerThenUpper().IsMatch(word)
                || (char.IsUpper(word[0]) && !IsUpperWord(word)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary><c>commands</c>: the commands of a shell line, and whether each gets its input from a pipe; empty when the line cannot be parsed.</summary>
    public static List<(List<string> Words, bool Piped)> Commands(string line)
    {
        var text = StripHeredocs(line).Replace("\n", " ; ", StringComparison.Ordinal);
        List<string> tokens;
        try
        {
            tokens = ShellLexer.Split(text, ShellLexer.AllPunctuation);
        }
        catch (ShellSyntaxError)
        {
            return [];
        }

        var output = new List<(List<string>, bool)>();
        var words = new List<string>();
        var piped = false;
        var skip = false;
        foreach (var tok in tokens)
        {
            if (skip)
            {
                skip = false; // the target of a redirection (`2>/dev/null`, `> file`) is not a word of the command
            }
            else if (RedirectOperator().IsMatch(tok))
            {
                skip = true;
                if (words.Count > 0 && IsDigits(words[^1]))
                {
                    words.RemoveAt(words.Count - 1); // the stream number before `>`
                }
            }
            else if (IsOperator(tok))
            {
                if (words.Count > 0)
                {
                    output.Add((words, piped));
                }

                words = [];
                var joint = tok.TrimEnd('(');
                piped = joint.EndsWith("|&", StringComparison.Ordinal)
                    || (joint.EndsWith('|') && !joint.EndsWith("||", StringComparison.Ordinal));
            }
            else
            {
                words.Add(tok);
            }
        }

        if (words.Count > 0)
        {
            output.Add((words, piped));
        }

        return output;
    }

    /// <summary>
    /// <c>is_file</c>: the path names one file, not a folder or a set of files. A path that exists (from the session
    /// folder) is answered by the disk; otherwise by the look of the name.
    /// </summary>
    public static bool IsFile(string path, string? cwd = null)
    {
        if (path.IndexOfAny(['*', '?', '[']) >= 0 || path.EndsWith('/') || path.EndsWith('\\'))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(cwd))
        {
            try
            {
                var real = HookIO.Join(cwd, path);
                if (Directory.Exists(real))
                {
                    return false;
                }

                if (File.Exists(real))
                {
                    return true;
                }
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
            {
            }
        }

        return FileName().IsMatch(path);
    }

    /// <summary><c>split_args</c>: the arguments of a grep-like command as (patterns, paths).</summary>
    public static (List<string> Patterns, List<string> Paths) SplitArgs(List<string> args)
    {
        List<string>? pathsAfter = null;
        var dash = args.IndexOf("--");
        if (dash >= 0)
        {
            pathsAfter = [.. args.Skip(dash + 1).Where(a => a != "--")];
            args = args[..dash];
        }

        var patterns = new List<string>();
        var free = new List<string>();
        string? take = null;
        foreach (var a in args)
        {
            if (take is not null)
            {
                if (take is "-e" or "-f")
                {
                    patterns.Add(a);
                }

                take = null;
            }
            else if (ValueOptions.Contains(a))
            {
                take = a;
            }
            else if (a.StartsWith('-') && a != "-")
            {
                continue;
            }
            else
            {
                free.Add(a);
            }
        }

        if (patterns.Count == 0 && free.Count > 0)
        {
            patterns = [free[0]];
            free = free[1..];
        }

        return (patterns, pathsAfter ?? free);
    }

    /// <summary><c>over_tree</c>: the command searches a folder or the whole tree, not named files and not the logs.</summary>
    public static bool OverTree(List<string> paths, bool defaultTree, string? cwd = null)
    {
        if (paths.Count == 0)
        {
            return defaultTree;
        }

        return !paths.Any(p => Scratch().IsMatch(p)) && !paths.All(p => IsFile(p, cwd));
    }

    /// <summary><c>tree_search</c>: the command searches the code tree for a symbol.</summary>
    public static bool TreeSearch(List<string> words, string? cwd = null)
    {
        words = [.. words];
        while (words.Count > 0 && (Assignment().IsMatch(words[0]) || words[0] is "command" or "time" or "env" or "nice"))
        {
            words.RemoveAt(0);
        }

        if (words.Count == 0)
        {
            return false;
        }

        var name = Basename(words[0]).ToLowerInvariant();
        name = name.EndsWith(".exe", StringComparison.Ordinal) ? name[..^4] : name;
        var args = words[1..];
        List<string> patterns;
        bool tree;
        switch (name)
        {
            case "git":
                while (args.Count > 0 && args[0].StartsWith('-'))
                {
                    args = args[0] is "-C" or "-c" ? args[Math.Min(2, args.Count)..] : args[1..];
                }

                if (args.Count == 0 || args[0] != "grep")
                {
                    return false;
                }

                (patterns, var gitPaths) = SplitArgs(args[1..]);
                tree = OverTree(gitPaths, true, cwd); // git grep without paths: the whole repository
                break;
            case "grep" or "egrep" or "fgrep":
                var recursive = args.Any(a => a is "--recursive" or "--dereference-recursive" || RecursiveFlag().IsMatch(a));
                (patterns, var grepPaths) = SplitArgs(args);
                tree = recursive && OverTree(grepPaths, true, cwd);
                break;
            case "rg" or "ag" or "ack":
                (patterns, var rgPaths) = SplitArgs(args);
                tree = OverTree(rgPaths, true, cwd);
                break;
            default:
                return false;
        }

        return tree && patterns.Any(SymbolLike);
    }

    /// <summary><c>offending</c>: the text of a search for a symbol over the code tree in this call; null when there is none.</summary>
    public static string? Offending(string tool, JsonObject toolInput, string? cwd = null)
    {
        if (tool == "Grep")
        {
            var pattern = HookIO.StrOr(toolInput, "pattern");
            var path = HookIO.StrOr(toolInput, "path");
            if (SymbolLike(pattern) && OverTree(path.Length > 0 ? [path] : [], true, cwd))
            {
                return $"Grep {pattern}" + (path.Length > 0 ? $" in {path}" : string.Empty);
            }

            return null;
        }

        var line = HookIO.StrOr(toolInput, "command");
        if (!IsShell(tool) || line.Contains(Mark, StringComparison.Ordinal))
        {
            return null;
        }

        foreach (var (words, piped) in Commands(line))
        {
            if (!piped && TreeSearch(words, cwd))
            {
                return Shown(words);
            }
        }

        return null;
    }

    /// <summary><c>test_run</c>: the command itself runs a test runner on this machine (not, say, <c>docker run</c> with tests inside).</summary>
    public static bool TestRun(List<string> words)
    {
        words = [.. words];
        while (words.Count > 0)
        {
            var head = Basename(words[0]).ToLowerInvariant();
            if (Assignment().IsMatch(words[0]) || Wrappers.Contains(head))
            {
                words.RemoveAt(0);
            }
            else if (head == "timeout")
            {
                // timeout [-k 5s] [-s KILL] 20m <command>
                words.RemoveAt(0);
                while (words.Count > 0 && words[0].StartsWith('-'))
                {
                    words = words[0] is "-k" or "-s" or "--kill-after" or "--signal" ? words[Math.Min(2, words.Count)..] : words[1..];
                }

                words = words.Count > 0 ? words[1..] : words;
            }
            else if (head is "uv" or "poetry" or "pipenv" or "hatch" or "pdm" or "rye" && words.Count > 1 && words[1] == "run")
            {
                words = words[2..];
            }
            else
            {
                break;
            }
        }

        if (words.Count == 0)
        {
            return false;
        }

        var name = Basename(words[0]).ToLowerInvariant();
        foreach (var ext in new[] { ".exe", ".cmd", ".bat", ".sh" })
        {
            name = name.EndsWith(ext, StringComparison.Ordinal) ? name[..^ext.Length] : name;
        }

        var args = words.Skip(1).Where(a => !a.StartsWith('-')).ToList();
        if (Runners.Contains(name))
        {
            return true;
        }

        if (name is "python" or "python3" or "py" && words.Contains("-m"))
        {
            var i = words.IndexOf("-m");
            return i + 1 < words.Count && words[i + 1] is "pytest" or "unittest" or "nose2" or "tox";
        }

        if (name == "ctest")
        {
            return true;
        }

        if (name is "npm" or "yarn" or "pnpm" or "bun" && args.Count > 0 && args[0] == "run")
        {
            return args.Count > 1 && args[1].StartsWith("test", StringComparison.Ordinal);
        }

        return RunnerVerbs.TryGetValue(name, out var verbs) && verbs.Length > 0 && args.Count > 0 && verbs.Contains(args[0]);
    }

    /// <summary><c>test_offending</c>: the text of a direct run of a test runner in this call; null when there is none.</summary>
    public static string? TestOffending(string tool, JsonObject toolInput)
    {
        if (!IsShell(tool))
        {
            return null;
        }

        var line = HookIO.StrOr(toolInput, "command");
        if (tool == "PowerShell")
        {
            line = line.Replace('\\', '/'); // a separator of paths there, an escape for the lexer
        }

        foreach (var (words, _) in Commands(line))
        {
            if (TestRun(words))
            {
                return Shown(words);
            }
        }

        return null;
    }

    /// <summary>
    /// <c>runs_tests_here</c>: the <c>test_command</c> itself runs a runner on this machine (<c>dotnet test</c>,
    /// <c>cd t &amp;&amp; pytest</c>); then a direct run is not refused, or the project's own command would be.
    /// </summary>
    public static bool RunsTestsHere(string command) =>
        Commands(command.Replace("{args}", string.Empty, StringComparison.Ordinal)).Any(c => TestRun(c.Words));

    /// <summary><c>test_reason</c>.</summary>
    public static string TestReason(string found, string command)
    {
        var where = command.Contains("{args}", StringComparison.Ordinal) ? "in place of {args}" : "at its end";
        return $"aiflow: `{found}` runs the tests directly on this machine. Tests of this project run only with the "
            + $"command from test_command in .aiflow/config.json: `{command}`. Put the test runner's arguments (a test "
            + $"project, a filter) {where}; with nothing it runs all the tests.";
    }

    /// <summary><c>note</c>: the reminder after a search that ran. The first is full, the later ones one line.</summary>
    public static string Note(string found, string explorer, long times)
    {
        var who = Subagent(explorer);
        if (times > 1)
        {
            return $"[aiflow] Text search for a symbol over the code base again ({times} times in this session): "
                + $"one symbol — the LSP tool; more — {who}, parallel calls in one message.";
        }

        return $"[aiflow] `{found}` looked for a symbol with a text search over the code base. It ran, and its output is "
            + "now in your context for each later request. Next time: "
            + "one symbol (where it is declared, its signature, who uses it) — the LSP tool yourself, when the project has "
            + "a language server (it is deferred: load it one time with ToolSearch, `select:LSP`; then workspaceSymbol, "
            + "goToDefinition, findReferences, documentSymbol): one call, a few exact lines. "
            + $"Several symbols or a bigger question — {who}, as parallel calls in one message, and continue the work "
            + "while they run. A search for a literal string and a search limited to named files are right as they are.";
    }

    /// <summary><c>reason</c>: the text of the refusal of a search.</summary>
    public static string Reason(string found, string explorer)
    {
        var who = Subagent(explorer);
        return $"aiflow: `{found}` searches the code base for a symbol. The main session of a task does not do that: the "
            + "output stays in your context and is paid for in each later request, and a text match mixes up same-named "
            + "things. One symbol (where it is declared, its signature, who calls or implements it, every usage): the LSP "
            + "tool — workspaceSymbol, goToDefinition, findReferences, documentSymbol (it is deferred: load it one time "
            + $"with ToolSearch, `select:LSP`). Several symbols or a bigger question: {who} (Agent tool; several "
            + "questions as several calls in one message), with the exact names and what you need to know. "
            + "These still work here: Read for a file that you change; a search limited to named files "
            + "(`git grep -n X -- path/File.cs`); a filter on the output of another command; a search for a literal "
            + "string (a message, a route, a config key); a search in logs and in $CLAUDE_JOB_DIR/tmp. "
            + $"If LSP and the subagent could not answer, repeat the command with the comment `# {Mark}: <why>` at its end.";
    }

    /// <summary>
    /// <c>main</c>: the answer of the hook to one call, or null when it says nothing. <paramref name="home"/> is the
    /// aiflow home (<c>AIFLOW_HOME</c>), where <c>guard/&lt;session&gt;.json</c> marks the sessions of tasks.
    /// </summary>
    public static JsonObject? Answer(JsonObject data, string home)
    {
        var tool = HookIO.Get(data, "tool_name") is JsonValue tv && Py.AsString(tv) is { } t ? t : null;
        if (tool is null || (!IsShell(tool) && tool != "Grep" && !WriteFence.WriteTools.ContainsKey(tool)))
        {
            return null;
        }

        var sid = HookIO.StrOr(data, "session_id");
        if (!SessionId().IsMatch(sid))
        {
            return null;
        }

        var guard = Path.Combine(home, "guard");
        JsonObject info;
        try
        {
            if (HookIO.ReadJson(Path.Combine(guard, $"{sid}.json")) is not JsonObject read)
            {
                return null;
            }

            info = read;
        }
        catch (Exception e) when (IsReadError(e))
        {
            return null; // not a session of an aiflow task
        }

        var evt = HookIO.StrOr(data, "hook_event_name", "PreToolUse");
        var toolInput = HookIO.Get(data, "tool_input") as JsonObject ?? [];
        if (evt == "PreToolUse" && tool != "Grep")
        {
            // writes only inside the worktree, for subagents too
            var cwd = HookIO.StrOr(data, "cwd");
            var root = HookIO.StrOr(info, "root", cwd);
            string? outside;
            try
            {
                // the attached folders with write access are written as well
                var extra = (info["write_roots"] as JsonArray ?? []).Select(Py.AsString).OfType<string>().Where(x => x.Length > 0);
                outside = root.Length > 0 ? WriteFence.Offending(tool, toolInput, root, cwd.Length > 0 ? cwd : root, extra) : null;
            }
            catch (Exception)
            {
                outside = null; // the fence must not break the work
            }

            if (outside is not null)
            {
                return Deny(WriteFence.Reason(outside, root));
            }
        }

        if (!IsShell(tool) && tool != "Grep")
        {
            return null;
        }

        var tests = HookIO.StrOr(info, "test_command");
        if (tests.Length > 0 && evt == "PreToolUse" && !RunsTestsHere(tests))
        {
            // tests only with the project's command, for subagents too
            if (TestOffending(tool, toolInput) is { } run)
            {
                return Deny(TestReason(run, tests));
            }
        }

        if (Py.Truthy(HookIO.Get(data, "agent_id")))
        {
            return null; // a subagent searches itself: the ban is for the main session only
        }

        var mode = HookIO.StrOr(info, "mode", "deny");
        if (!(evt == "PreToolUse" && mode == "deny") && !(evt == "PostToolUse" && mode == "note"))
        {
            return null;
        }

        var dataCwd = HookIO.StrOr(data, "cwd");
        var found = Offending(tool, toolInput, dataCwd.Length > 0 ? dataCwd : null);
        if (found is null)
        {
            return null;
        }

        var explorer = HookIO.StrOr(info, "explorer", "aiflow");
        if (mode == "deny")
        {
            return Deny(Reason(found, explorer));
        }

        return new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject
            {
                ["hookEventName"] = "PostToolUse",
                ["additionalContext"] = Note(found, explorer, Count(Path.Combine(guard, $"{sid}.count"))),
            },
        };
    }

    /// <summary><c>count</c>: which such search of the session this is: the first reminder is full, the later ones short.</summary>
    public static long Count(string path)
    {
        long n;
        try
        {
            var text = HookIO.Strip(HookIO.Utf8Text(PyJson.ReadShared(path)));
            n = text.Length == 0 ? 1
                : long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v + 1 : 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            n = 1;
        }

        try
        {
            File.WriteAllText(path, n.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return n;
    }

    internal static bool IsSessionId(string id) => SessionId().IsMatch(id);

    // the tools that run a command line, in tool_input.command
    internal static bool IsShell(string tool) => tool is "Bash" or "PowerShell";

    // the lexer joins a run of punctuation into one token: `);` and `&&(` separate commands too
    internal static bool IsOperator(string token) => token.Length > 0 && token.All(c => ";&|()".Contains(c));

    internal static bool IsReadError(Exception e) =>
        e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or DecoderFallbackException
            or ArgumentException;

    private static JsonObject Deny(string reason) => new()
    {
        ["hookSpecificOutput"] = new JsonObject
        {
            ["hookEventName"] = "PreToolUse",
            ["permissionDecision"] = "deny",
            ["permissionDecisionReason"] = reason,
        },
    };

    private static string Subagent(string explorer) =>
        explorer == "project" ? "the subagent that the project CLAUDE.md names for code search" : "the aiflow:explorer subagent";

    /// <summary><c>" ".join(words)[:160]</c>: 160 characters, a surrogate pair counted as one as Python counts it.</summary>
    private static string Shown(List<string> words)
    {
        var text = string.Join(' ', words);
        var sb = new StringBuilder();
        var n = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (n++ == 160)
            {
                break;
            }

            sb.Append(rune.ToString());
        }

        return sb.ToString();
    }

    private static string Basename(string word) => word.Split('/', '\\')[^1];

    private static bool IsDigits(string s) => s.Length > 0 && s.All(char.IsDigit);

    private static bool IsUpperWord(string s) => s.Any(char.IsLetter) && !s.Any(char.IsLower);

    [GeneratedRegex(@"^\w+=")]
    private static partial Regex Assignment();

    // the extension of a file is short and lowercase: `src/Acme.Api` is a .NET project folder, not a file
    [GeneratedRegex(@"[^/\\]\.[a-z0-9]{1,5}$")]
    private static partial Regex FileName();

    // where a search is allowed: logs and temporary folders are not the project's code
    [GeneratedRegex(@"JOB_DIR|\$(?:env:|\{)?(?:TEMP|TMP|TMPDIR)\b|%(?:TEMP|TMP)%|(?:^|[/\\])(?:tmp|temp)(?:[/\\]|$)|\.log$|\.aiflow\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Scratch();

    // the declaration words before a name: `class Foo`, `export function bar`
    [GeneratedRegex(@"\A(?:class|interface|record|struct|enum|function|def|const|type|namespace|public|private|protected|internal|static|export|async|abstract|sealed|new)\z")]
    private static partial Regex Declaration();

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*\z")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"\\\||\|")]
    private static partial Regex AltSplit();

    [GeneratedRegex(@"\\[bBwWsSdD.()<>{}]|[\^$]|\\")]
    private static partial Regex RegexEscapes();

    [GeneratedRegex(@"[(<{:;,=].*$")]
    private static partial Regex AfterName();

    [GeneratedRegex(@"[a-z0-9][A-Z]")]
    private static partial Regex LowerThenUpper();

    [GeneratedRegex(@"\A[<>]+&?\z")]
    private static partial Regex RedirectOperator();

    [GeneratedRegex(@"\A-[A-Za-z]*[rR][A-Za-z]*\z")]
    private static partial Regex RecursiveFlag();

    [GeneratedRegex(@"\A[0-9A-Za-z-]{8,64}\z")]
    private static partial Regex SessionId();
}
