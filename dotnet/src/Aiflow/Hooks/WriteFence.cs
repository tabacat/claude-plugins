using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Hooks;

/// <summary>
/// <c>write_fence.py</c>: the write fence of the <c>aiflow-guard</c> hook (PreToolUse). A task session and its
/// subagents write only inside their worktree and the temporary folders. Checked: the file of Write, Edit, MultiEdit,
/// NotebookEdit; the paths a Bash line writes to (redirections, the arguments of rm, mv, cp, mkdir, touch, tee, …,
/// <c>dd of=</c>, <c>sed -i</c>; a <c>cd</c> moves the base of relative paths) and those a PowerShell line writes to
/// (redirections, the same commands and the cmdlets that write files). Allowed: the worktree, <c>TEMP</c>,
/// <c>TMP</c>, <c>TMPDIR</c>, <c>CLAUDE_JOB_DIR</c>, the system temp folder, <c>jobs</c>, <c>plans</c>, <c>projects</c>
/// of the Claude folder, <c>/dev/null</c>. A path of a variable or a pattern, and what cannot be parsed, passes.
/// </summary>
public static partial class WriteFence
{
    /// <summary><c>WRITE_TOOLS</c>: the write tools and the key of their path.</summary>
    public static readonly IReadOnlyDictionary<string, string> WriteTools = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Write"] = "file_path",
        ["Edit"] = "file_path",
        ["MultiEdit"] = "file_path",
        ["NotebookEdit"] = "notebook_path",
    };

    /// <summary><c>TEMP_VARS</c>.</summary>
    public static readonly string[] TempVars = ["CLAUDE_JOB_DIR", "TMPDIR", "TEMP", "TMP"];

    // commands whose every path argument is a place of writing
    private static readonly HashSet<string> Writers = new(StringComparer.Ordinal)
    {
        "rm", "mv", "cp", "mkdir", "touch", "tee", "rmdir", "ln", "install", "truncate", "chmod", "unlink", "rsync", "shred",
    };

    private static readonly string[] Prefixes = ["sudo", "command", "env", "time", "nohup", "timeout"];

    // the cmdlets of PowerShell that write or move the base, by their names and aliases
    private static readonly Dictionary<string, string> Cmdlets = new[]
    {
        "set-content sc", "add-content ac", "clear-content clc", "out-file", "tee-object tee", "new-item ni md mkdir",
        "remove-item ri rm rmdir rd del erase", "move-item mi mv move", "copy-item ci cpi cp copy", "rename-item rni ren",
        "set-location cd sl chdir", "push-location pushd", "pop-location popd",
    }.Select(x => x.Split(' ')).SelectMany(names => names.Select(n => (Name: n, Cmdlet: names[0])))
        .ToDictionary(x => x.Name, x => x.Cmdlet, StringComparer.OrdinalIgnoreCase);

    // the parameters of those cmdlets that take no value
    private static readonly HashSet<string> Switches = new(StringComparer.OrdinalIgnoreCase)
    {
        "-force", "-recurse", "-passthru", "-nonewline", "-append", "-noclobber", "-confirm", "-whatif", "-verbose", "-debug",
        "-asbytestream", "-nooverwrite", "-container",
    };

    /// <summary>
    /// <c>tempfile.gettempdir()</c>: the system temp folder, without the final separator. Tests replace it, as the
    /// Python tests patch <c>tempfile.gettempdir</c>.
    /// </summary>
    public static Func<string> TempDir { get; set; } = () => Path.TrimEndingDirectorySeparator(Path.GetTempPath());

    /// <summary>
    /// <c>allowed_roots</c>: the normalized folders a session may write in. <paramref name="extra"/>: the attached
    /// folders of the project with write access (<c>write_roots</c> of the guard file).
    /// </summary>
    public static List<string> AllowedRoots(string root, IEnumerable<string>? extra = null)
    {
        var tempDir = TempDir();
        var output = new List<string> { root };
        output.AddRange(extra ?? []);
        foreach (var name in TempVars)
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
            {
                output.Add(value);
            }
        }

        output.Add(tempDir);
        var configured = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        var claude = string.IsNullOrEmpty(configured) ? Path.Combine(Home(), ".claude") : configured;
        claude = Path.TrimEndingDirectorySeparator(claude) is { Length: > 0 } trimmed ? trimmed : claude;
        output.AddRange([Path.Combine(claude, "jobs"), Path.Combine(claude, "plans"), Path.Combine(claude, "projects")]);
        return [.. output.Where(x => x.Length > 0).Select(Norm)];
    }

    /// <summary>
    /// <c>resolve</c>: the path of an argument made absolute; null when it cannot be known (a variable, a substitution,
    /// a pattern), or is <c>-</c> or a device.
    /// </summary>
    public static string? Resolve(string raw, string baseDir)
    {
        if (raw.Length == 0 || raw == "-" || raw.StartsWith("/dev/", StringComparison.Ordinal))
        {
            return null;
        }

        foreach (var name in TempVars)
        {
            // $CLAUDE_JOB_DIR/…, ${TEMP}/…: a temporary folder
            if (Regex.IsMatch(raw, $@"^\$\{{?{name}\}}?(?:[/\\]|$)"))
            {
                return null;
            }
        }

        if (raw.IndexOfAny(['$', '`', '*', '?']) >= 0)
        {
            return null;
        }

        if (raw == "~" || raw.StartsWith("~/", StringComparison.Ordinal))
        {
            raw = Home() + raw[1..];
        }

        raw = Msys(raw);
        return Path.IsPathRooted(raw) ? raw : HookIO.Join(baseDir, raw);
    }

    /// <summary><c>bash_targets</c>: the absolute paths a shell line writes to.</summary>
    public static List<string> BashTargets(string command, string cwd, bool powershell = false)
    {
        if (powershell)
        {
            command = command.Replace('\\', '/'); // a separator of paths there, an escape for the lexer
        }

        var baseDir = cwd;
        var output = new List<string>();

        void Add(string raw)
        {
            if (Resolve(raw, baseDir) is { } p)
            {
                output.Add(p);
            }
        }

        var outer = new Stack<string>(); // the bases outside the open parentheses
        var locations = new Stack<string>(); // Push-Location
        foreach (var words in SplitCommands(command))
        {
            if (words is ["("])
            {
                outer.Push(baseDir);
                continue;
            }

            if (words is [")"])
            {
                // a subshell ends and its cd with it; in PowerShell parentheses keep the location
                baseDir = outer.Count > 0 && !powershell ? outer.Pop() : baseDir;
                continue;
            }

            // redirections, of any command
            var rest = new List<string>();
            for (var i = 0; i < words.Count;)
            {
                var w = words[i];
                if (Redirect().IsMatch(w) && i + 1 < words.Count)
                {
                    if (!words[i + 1].StartsWith('&'))
                    {
                        Add(words[i + 1]);
                    }

                    i += 2;
                    continue;
                }

                var m = RedirectGlued().Match(w);
                if (m.Success && !m.Groups[1].Value.StartsWith('&'))
                {
                    Add(m.Groups[1].Value);
                    i++;
                    continue;
                }

                rest.Add(w);
                i++;
            }

            while (rest.Count > 0 && Assignment().IsMatch(rest[0]))
            {
                rest.RemoveAt(0); // VAR=x command
            }

            while (rest.Count > 0 && Prefixes.Contains(rest[0]))
            {
                rest.RemoveAt(0);
                while (rest.Count > 0 && (rest[0].StartsWith('-') || Duration().IsMatch(rest[0])))
                {
                    rest.RemoveAt(0);
                }
            }

            if (rest.Count == 0)
            {
                continue;
            }

            if (powershell)
            {
                rest = PowerShellWords(rest);
                if (rest.Count == 0)
                {
                    continue;
                }
            }

            var name = Path.GetFileName(rest[0]);
            var args = rest.Skip(1).ToList();
            if (powershell && Cmdlets.TryGetValue(name, out var cmdlet))
            {
                if (cmdlet == "pop-location")
                {
                    baseDir = locations.Count > 0 ? locations.Pop() : baseDir;
                    continue;
                }

                var paths = CmdletPaths(cmdlet, args);
                if (cmdlet is not ("set-location" or "push-location"))
                {
                    paths.ForEach(Add);
                    continue;
                }

                if (cmdlet == "push-location")
                {
                    locations.Push(baseDir);
                }

                if (paths.Count > 0 && Resolve(paths[0], baseDir) is { } location)
                {
                    baseDir = location;
                }

                continue;
            }

            switch (name)
            {
                case "cd":
                    var target = args.FirstOrDefault(a => !a.StartsWith('-')) ?? "~";
                    if (Resolve(target, baseDir) is { } p)
                    {
                        baseDir = p;
                    }

                    continue;
                case "dd":
                    foreach (var a in args.Where(a => a.StartsWith("of=", StringComparison.Ordinal)))
                    {
                        Add(a[3..]);
                    }

                    continue;
                case "sed":
                    if (args.Any(a => a.StartsWith("-i", StringComparison.Ordinal) || a == "--in-place"))
                    {
                        foreach (var a in args.Where(a => !a.StartsWith('-')).Skip(1)) // the first is the script
                        {
                            Add(a);
                        }
                    }

                    continue;
            }

            if (Writers.Contains(name))
            {
                foreach (var a in args)
                {
                    if (a.StartsWith('-') || (name == "chmod" && ChmodMode().IsMatch(a)))
                    {
                        continue;
                    }

                    Add(a);
                }
            }
        }

        return output;
    }

    /// <summary><c>offending</c>: a path outside the allowed places that the call writes to; null when all is well.</summary>
    public static string? Offending(string tool, JsonObject toolInput, string root, string cwd, IEnumerable<string>? extra = null)
    {
        var roots = AllowedRoots(root, extra);
        if (WriteTools.TryGetValue(tool, out var key))
        {
            var p = Resolve(HookIO.StrOr(toolInput, key), cwd);
            return p is not null && !Inside(p, roots) ? p : null;
        }

        if (SearchGuard.IsShell(tool))
        {
            foreach (var p in BashTargets(HookIO.StrOr(toolInput, "command"), cwd, tool == "PowerShell"))
            {
                if (!Inside(p, roots))
                {
                    return p;
                }
            }
        }

        return null;
    }

    /// <summary><c>reason</c>: the text of the refusal.</summary>
    public static string Reason(string path, string root) =>
        $"aiflow: a task session writes only inside its working copy, and `{HookIO.NormPath(path)}` is outside it. Write inside "
        + $"{root}. A temporary file (a PR body, a log, a scratch script) goes to $CLAUDE_JOB_DIR/tmp or the "
        + "system temp folder; with Write or Edit give its full Windows path (`cygpath -w \"$CLAUDE_JOB_DIR/tmp\"`), "
        + "not /tmp or a path climbing out with `..`.";

    /// <summary>
    /// <c>_split</c>: the commands of a line (heredoc bodies dropped, newlines as <c>;</c>), each parenthesis as a
    /// command of its own; empty when it cannot be parsed.
    /// </summary>
    internal static List<List<string>> SplitCommands(string line)
    {
        var text = SearchGuard.StripHeredocs(line).Replace("\n", " ; ", StringComparison.Ordinal);
        List<string> tokens;
        try
        {
            tokens = ShellLexer.Split(text, ShellLexer.FencePunctuation);
        }
        catch (ShellSyntaxError)
        {
            return [];
        }

        var cmds = new List<List<string>>();
        var cur = new List<string>();
        foreach (var tok in tokens)
        {
            if (SearchGuard.IsOperator(tok))
            {
                if (cur.Count > 0)
                {
                    cmds.Add(cur);
                }

                cur = [];
                cmds.AddRange(tok.Where(c => c is '(' or ')').Select(c => new List<string> { c.ToString() }));
            }
            else
            {
                cur.Add(tok);
            }
        }

        if (cur.Count > 0)
        {
            cmds.Add(cur);
        }

        return cmds;
    }

    // the braces of script blocks dropped, a list `a, b` joined to one word
    private static List<string> PowerShellWords(List<string> words)
    {
        var output = new List<string>();
        foreach (var word in words.Select(w => w.Trim('{', '}')).Where(w => w.Length > 0))
        {
            if (output.Count > 0 && (output[^1].EndsWith(',') || word.StartsWith(',')))
            {
                output[^1] += word;
            }
            else
            {
                output.Add(word);
            }
        }

        return output;
    }

    // the paths a cmdlet writes to (for set-location: goes to), by name or by position. The values of its other
    // parameters are not paths of writing, and the source of a copy is only read
    private static List<string> CmdletPaths(string cmdlet, List<string> args)
    {
        string? item = null;
        string? destination = null;
        var positional = new Queue<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a.Length < 2 || a[0] != '-')
            {
                positional.Enqueue(a);
                continue;
            }

            var colon = a.IndexOf(':');
            var name = (colon < 0 ? a : a[..colon]).ToLowerInvariant();
            if (Switches.Contains(name))
            {
                continue;
            }

            var value = colon >= 0 ? a[(colon + 1)..] : i + 1 < args.Count ? args[++i] : string.Empty;
            if (name is "-path" or "-literalpath" or "-lp" or "-pspath" or "-filepath")
            {
                item = value;
            }
            else if (name == "-destination")
            {
                destination = value;
            }
        }

        if (item is null)
        {
            positional.TryDequeue(out item);
        }

        if (destination is null && cmdlet is "copy-item" or "move-item")
        {
            positional.TryDequeue(out destination);
        }

        var written = cmdlet == "copy-item" ? [destination] : new[] { item, destination };
        return [.. written.OfType<string>().SelectMany(p => p.Split(',', StringSplitOptions.RemoveEmptyEntries))];
    }

    /// <summary><c>Path.home()</c>.</summary>
    internal static string Home() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary><c>os.path.normcase(os.path.normpath(os.path.abspath(p)))</c>.</summary>
    private static string Norm(string p)
    {
        var full = HookIO.NormPath(Path.GetFullPath(p));
        return OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
    }

    private static bool Inside(string path, List<string> roots)
    {
        var p = Norm(path);
        var sep = Path.DirectorySeparatorChar;
        return roots.Any(r => p == r || p.StartsWith(r.TrimEnd('\\', '/') + sep, StringComparison.Ordinal));
    }

    /// <summary>
    /// <c>_msys</c>: <c>/c/Users/…</c> of Git Bash is <c>C:/Users/…</c>, <c>/tmp</c> is the temp folder. Windows only: in
    /// Linux and macOS <c>/tmp</c> is a real path.
    /// </summary>
    private static string Msys(string p)
    {
        if (!OperatingSystem.IsWindows())
        {
            return p;
        }

        var m = MsysDrive().Match(p);
        if (m.Success)
        {
            return $"{m.Groups[1].Value.ToUpperInvariant()}:{(m.Groups[2].Success ? m.Groups[2].Value : "/")}";
        }

        if (p == "/tmp" || p.StartsWith("/tmp/", StringComparison.Ordinal))
        {
            return TempDir() + p[4..];
        }

        return p;
    }

    // `*>` is the redirection of all streams in PowerShell
    [GeneratedRegex(@"^(?:\d*|&|\*)>>?\|?$")]
    private static partial Regex Redirect();

    [GeneratedRegex(@"^(?:\d*|&|\*)>>?\|?(.+)$")]
    private static partial Regex RedirectGlued();

    [GeneratedRegex(@"^\w+=")]
    private static partial Regex Assignment();

    [GeneratedRegex(@"^\d+[smh]?\z")]
    private static partial Regex Duration();

    [GeneratedRegex(@"^(?:[0-7]{3,4}|[ugoa]*[+\-=][rwxXst]*)\z")]
    private static partial Regex ChmodMode();

    [GeneratedRegex(@"^/([a-zA-Z])(/.*)?$")]
    private static partial Regex MsysDrive();
}
