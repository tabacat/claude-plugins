using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using static Aiflow.Core.Lang;

namespace Aiflow.Service;

/// <summary>What the setup of a project takes from outside: the programs, the command line of aiflow and GitHub.</summary>
/// <param name="Run">Runs git (the base branch from <c>origin/HEAD</c>).</param>
/// <param name="Command">The command line of aiflow for <c>.claude/launch.json</c>; null: not known.</param>
/// <param name="Which">Finds a program on <c>PATH</c> (<c>gh</c>: the labels are created only when it is there).</param>
/// <param name="Gh">The GitHub client of a root.</param>
public sealed record SetupTools(RunProcess Run, IReadOnlyList<string>? Command, Func<string, string?> Which, Func<string, IGh> Gh);

/// <summary>
/// The steps of <c>aiflow init</c> for the CLI and the panel: the settings, <c>.gitignore</c>, the CI and architecture
/// templates, the permissions of the background sessions, the panel in Claude Desktop and the GitHub labels; and the
/// probe of a folder for the "Add project" dialog.
/// </summary>
public static class ProjectSetup
{
    /// <summary>
    /// Sets up <paramref name="root"/> for the queue; → the lines of what was done. A new config takes
    /// <paramref name="baseBranch"/> (else the branch of <c>origin/HEAD</c>), <paramref name="concurrency"/> and
    /// <paramref name="reviewConcurrency"/> when given.
    /// The project is not registered here. A step that did not go through and does not throw (the GitHub labels) also
    /// goes to <paramref name="failures"/>; a step left as it was on purpose (<c>.claude/launch.json</c> with comments) also
    /// goes to <paramref name="warnings"/>. The CLI prints every line either way; the panel refuses on a failure.
    /// </summary>
    public static List<string> Init(string root, Store store, SetupTools tools, string? baseBranch = null, int? concurrency = null,
        int? reviewConcurrency = null, ICollection<string>? failures = null, ICollection<string>? warnings = null)
    {
        if (!string.IsNullOrEmpty(baseBranch) && !BranchName.IsValid(baseBranch))
        {
            throw new AiflowError(Lang.L($"недопустимое имя базовой ветки: {baseBranch}", $"not a valid base branch name: {baseBranch}"));
        }

        Directory.CreateDirectory(store.Runs);
        var created = new List<string>();
        var configPath = Path.Combine(store.Runs, "config.json");
        if (!File.Exists(configPath))
        {
            // the defaults for all projects of the service file over the built-in ones; the project's own keys (base
            // branch, description, commands) only from the built-in values and the command line
            var cfg = store.DefaultsConfig();
            if (!string.IsNullOrEmpty(baseBranch))
            {
                cfg["base_branch"] = baseBranch;
            }
            else if (OriginHead(root, tools.Run) is { } head && BranchName.IsValid(head))
            {
                cfg["base_branch"] = head;
            }

            if (concurrency is { } n)
            {
                cfg["concurrency"] = n;
            }

            if (reviewConcurrency is { } reviews)
            {
                cfg["review_concurrency"] = reviews;
            }

            AiflowJson.Write(configPath, cfg);
            created.Add(".aiflow/config.json");
        }
        else if (store.MigrateConfig() is { Count: > 0 } added)
        {
            created.Add(".aiflow/config.json (+" + string.Join(", ", added) + ")");
        }

        var gi = Path.Combine(root, ".gitignore");
        var lines = File.Exists(gi) ? SplitLines(File.ReadAllText(gi, new UTF8Encoding(false))) : [];
        var add = new[] { Path.GetFileName(store.Runs) + "/", ".claude/worktrees/" }.Where(x => !lines.Contains(x)).ToList();
        if (add.Count > 0)
        {
            File.WriteAllBytes(gi, AiflowJson.TextModeBytes(string.Join("\n", lines.Concat(add)) + "\n"));
            created.Add(".gitignore (+" + string.Join(", ", add) + ")");
        }

        foreach (var (src, dst) in (ReadOnlySpan<(string, string)>)[("ci.yml", ".github/workflows/ci.yml"), ("ARCHITECTURE.md", "docs/ARCHITECTURE.md")])
        {
            var d = Path.Combine(root, dst);
            if (!File.Exists(d) && !Directory.Exists(d))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(d)!);
                File.WriteAllText(d, AppFiles.Text("templates/" + src), new UTF8Encoding(false));
                created.Add(dst);
            }
        }

        MergePermissions(Path.Combine(root, ".claude", "settings.json"), "templates/settings.json");
        created.Add(L(".claude/settings.json (права для фоновых сессий)", ".claude/settings.json (permissions for background sessions)"));
        var (preview, changed) = DesktopPreview(root, tools.Command);
        created.Add(preview);
        if (!changed)
        {
            warnings?.Add(preview);
        }

        if (tools.Which("gh") is not null)
        {
            var (labels, made) = CreateLabels(tools.Gh(root), store);
            created.Add(labels);
            if (!made)
            {
                failures?.Add(labels);
            }
        }

        return created;
    }

    /// <summary>
    /// Adds the aiflow panel to <c>.claude/launch.json</c> (the Browser pane of the Code tab of Claude Desktop): one
    /// entry that connects to the running panel, one that starts the service with <paramref name="command"/> (left out
    /// when the command line of aiflow is not known). Other configurations stay.
    /// </summary>
    public static string SetupDesktopPreview(string root, IReadOnlyList<string>? command) => DesktopPreview(root, command).Line;

    // the line of SetupDesktopPreview and whether launch.json was written (false: left as it was, the line says why)
    private static (string Line, bool Changed) DesktopPreview(string root, IReadOnlyList<string>? command)
    {
        var port = GlobalSettings.Read().UiPort is var p and not 0 ? p : GlobalSettings.DefaultUiPort;
        var entries = new List<JsonNode>
        {
            // connect to the panel that the service already runs
            new JsonObject { ["name"] = "aiflow", ["url"] = $"http://127.0.0.1:{port}", ["port"] = port },
        };
        if (command is { Count: > 0 })
        {
            // or start the service (the monitor of all projects and the panel) when it does not run
            entries.Add(new JsonObject
            {
                ["name"] = L("aiflow (запустить службу)", "aiflow (start the service)"),
                ["runtimeExecutable"] = command[0],
                ["runtimeArgs"] = new JsonArray([.. command.Skip(1).Concat(["up", "--foreground"]).Select(a => (JsonNode)a)]),
                ["port"] = port,
                ["autoPort"] = false,
            });
        }

        var lp = Path.Combine(root, ".claude", "launch.json");
        JsonObject data;
        if (File.Exists(lp))
        {
            if (AiflowJson.Read(lp) is not JsonObject existing)
            {
                return (L(".claude/launch.json не тронут (в нём комментарии или нестандартный JSON) — "
                    + "добавьте конфигурации aiflow вручную, см. README",
                    ".claude/launch.json is not changed (it has comments or non-standard JSON): "
                    + "add the aiflow configurations by hand, see README"), false);
            }

            data = existing;
        }
        else
        {
            data = new JsonObject { ["version"] = "0.0.1", ["configurations"] = new JsonArray() };
        }

        var kept = (data["configurations"] as JsonArray ?? [])
            .Where(x => !(x is JsonObject conf && JsonRead.Str(JsonRead.Or(conf["name"], string.Empty)).StartsWith("aiflow", StringComparison.Ordinal)))
            .Select(x => x?.DeepClone())
            .ToList();
        data["configurations"] = new JsonArray([.. kept, .. entries]);
        AiflowJson.Write(lp, data);
        return (L(".claude/launch.json (панель aiflow в Browser pane Claude Desktop)",
            ".claude/launch.json (the aiflow panel in the Browser pane of Claude Desktop)"), true);
    }

    /// <summary>The queue label names of the project's settings, in the order of <see cref="Labels.Specs"/>.</summary>
    public static List<string> LabelNames(Store store)
    {
        var labels = store.Config()["labels"] as JsonObject;
        return [.. Labels.Specs.Select(s => JsonRead.Str(labels?[s.Key]))];
    }

    /// <summary>
    /// The probe of the "Add project" dialog: whether <paramref name="path"/> is a folder, the git repository around it
    /// (its main root, branch, branches, origin), whether it is set up for aiflow and registered, and the defaults of the
    /// form (name, base branch, sessions and reviewers at once). <paramref name="registered"/> tells whether a root is in the registry.
    /// </summary>
    public static JsonObject Probe(string path, RunProcess run, Func<string, bool> registered)
    {
        var folder = path.Trim();
        var output = new JsonObject
        {
            ["ok"] = true,
            ["path"] = folder,
            ["exists"] = false,
            ["git"] = false,
            ["branch"] = string.Empty,
            ["branches"] = new JsonArray(),
            ["origin"] = false,
            ["origin_url"] = string.Empty,
            ["initialized"] = false,
            ["registered"] = false,
            ["name"] = string.Empty,
            ["base"] = string.Empty,
            ["concurrency"] = 1,
            ["review_concurrency"] = 1,
        };
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
        {
            return output;
        }

        output["exists"] = true;
        string root;
        try
        {
            root = ProcessRunner.RepoRoot(folder);
        }
        catch (AiflowError)
        {
            return output;
        }

        var branch = Git(run, root, "symbolic-ref", "--short", "HEAD") ?? string.Empty;
        var branches = (Git(run, root, "for-each-ref", "--format=%(refname:short)", "refs/heads") ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (branch.Length > 0 && !branches.Contains(branch))
        {
            branches.Insert(0, branch);
        }

        var originUrl = Git(run, root, "remote", "get-url", "origin") ?? string.Empty;
        var store = new Store(root);
        var cfg = store.Initialized ? store.Config() : null;
        var baseBranch = cfg is not null && JsonRead.Truthy(cfg["base_branch"]) ? JsonRead.Str(cfg["base_branch"])
            : OriginHead(root, run) ?? branch;
        if (baseBranch.Length > 0 && !branches.Contains(baseBranch))
        {
            branches.Add(baseBranch);
        }

        output["path"] = root;
        output["git"] = true;
        output["branch"] = branch;
        output["branches"] = new JsonArray([.. branches.Select(b => (JsonNode?)b)]);
        output["origin"] = originUrl.Length > 0;
        output["origin_url"] = originUrl;
        output["initialized"] = cfg is not null;
        output["registered"] = registered(root);
        output["name"] = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        output["base"] = baseBranch;
        output["concurrency"] = cfg is not null && int.TryParse(JsonRead.Str(cfg["concurrency"]), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var n) ? n : 1;
        // a new project starts with the machine's default for all projects
        output["review_concurrency"] = int.TryParse(JsonRead.Str((cfg ?? store.DefaultsConfig())["review_concurrency"]),
            NumberStyles.Integer, CultureInfo.InvariantCulture, out var reviews) ? reviews : 1;
        return output;
    }

    // the branch of origin/HEAD, or null
    private static string? OriginHead(string root, RunProcess run)
    {
        var head = Git(run, root, "symbolic-ref", "--short", "refs/remotes/origin/HEAD");
        return head is not null && head.StartsWith("origin/", StringComparison.Ordinal) ? head["origin/".Length..] : null;
    }

    // the trimmed output of a git command, or null when it failed or could not start
    private static string? Git(RunProcess run, string root, params string[] args)
    {
        try
        {
            var p = run(["git", .. args], root, 30, null);
            return p.ExitCode == 0 ? p.Stdout.Trim() : null;
        }
        catch (Exception e) when (e is FileNotFoundException or RunTimeoutException or AiflowError or IOException
            or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    // the allow and deny rules of the built-in template that the settings do not have yet
    private static void MergePermissions(string path, string template)
    {
        var settings = AiflowJson.Read(path) as JsonObject ?? [];
        var tpl = (AiflowJson.Parse(AppFiles.Text(template)) as JsonObject)?["permissions"] as JsonObject
            ?? throw new AiflowError(L($"шаблон {template} повреждён", $"the template {template} is damaged"));
        if (settings["permissions"] is not JsonObject perms)
        {
            perms = [];
            settings["permissions"] = perms;
        }

        foreach (var key in (string[])["allow", "deny"])
        {
            if (perms[key] is not JsonArray cur)
            {
                cur = [];
                perms[key] = cur;
            }

            foreach (var rule in tpl[key] as JsonArray ?? [])
            {
                if (!cur.Any(x => JsonNode.DeepEquals(x, rule)))
                {
                    cur.Add(rule?.DeepClone());
                }
            }
        }

        AiflowJson.Write(path, settings);
    }

    // not silent: without plan-approved the plan approval is not set (the queue creates the label itself later, when gh
    // then runs as an account with access, for example after gh_account in .aiflow/config.json)
    private static (string Line, bool Made) CreateLabels(IGh gh, Store store)
    {
        var names = LabelNames(store);
        var failed = new List<(string Name, string Error)>();
        foreach (var name in names)
        {
            var p = gh.CreateLabel(name);
            if (p.ExitCode != 0)
            {
                var text = (p.Stderr.Length > 0 ? p.Stderr : p.Stdout).Trim();
                var last = SplitLines(text) is { Count: > 0 } all ? all[^1] : $"gh exit {p.ExitCode}";
                failed.Add((name, last));
            }
        }

        if (failed.Count == 0)
        {
            return (L("метки GitHub: ", "GitHub labels: ") + string.Join(", ", names), true);
        }

        var error = failed[0].Error;
        return (L("метки GitHub НЕ созданы (", "GitHub labels are NOT created (") + string.Join(", ", failed.Select(f => f.Name))
            + "): " + (error.Length <= 200 ? error : error[..200])
            + L(". Проверьте аккаунт gh (gh_account в .aiflow/config.json) и запустите aiflow init снова",
                ". Check the gh account (gh_account in .aiflow/config.json) and run aiflow init again"), false);
    }

    // the lines of a text (CRLF, LF or CR), without the empty one after the last line end
    private static List<string> SplitLines(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n').ToList();
        if (lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }
}
