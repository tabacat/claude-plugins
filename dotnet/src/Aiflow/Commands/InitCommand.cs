using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service;
using Aiflow.Tools;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow init</c> (<c>cmd_init</c>, <c>setup_desktop_preview</c> of <c>aiflow.py</c>): sets up the repository for the
/// queue: the settings, <c>.gitignore</c>, the CI and architecture templates, the permissions of the background
/// sessions, the panel in Claude Desktop, the GitHub labels and the project in the service registry.
/// </summary>
public static class InitCommand
{
    public static int Run(CliContext c)
    {
        var root = c.Root;
        var templates = AiflowPaths.Templates();
        if (templates is null || !Directory.Exists(templates))
        {
            throw new AiflowError(L($"не найдена папка шаблонов плагина aiflow: {templates ?? "templates/"} (задайте AIFLOW_PLUGIN_ROOT)",
                $"the template folder of the aiflow plugin is not found: {templates ?? "templates/"} (set AIFLOW_PLUGIN_ROOT)"));
        }

        var store = c.Store(root);
        Directory.CreateDirectory(store.Runs);
        var created = new List<string>();
        var configPath = Path.Combine(store.Runs, "config.json");
        if (!File.Exists(configPath))
        {
            var cfg = Settings.DefaultConfig();
            var p = DoctorCommand.Call(c.Seams, ["git", "symbolic-ref", "--short", "refs/remotes/origin/HEAD"], root, 30);
            var head = p.Stdout.Trim();
            if (p.ExitCode == 0 && head.StartsWith("origin/", StringComparison.Ordinal))
            {
                cfg["base_branch"] = head["origin/".Length..];
            }

            PyJson.Write(configPath, cfg);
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
            File.WriteAllBytes(gi, PyJson.TextModeBytes(string.Join("\n", lines.Concat(add)) + "\n"));
            created.Add(".gitignore (+" + string.Join(", ", add) + ")");
        }

        foreach (var (src, dst) in (ReadOnlySpan<(string, string)>)[("ci.yml", ".github/workflows/ci.yml"), ("ARCHITECTURE.md", "docs/ARCHITECTURE.md")])
        {
            var d = Path.Combine(root, dst);
            if (!File.Exists(d) && !Directory.Exists(d))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(d)!);
                File.Copy(Path.Combine(templates, src), d);
                created.Add(dst);
            }
        }

        MergePermissions(Path.Combine(root, ".claude", "settings.json"), Path.Combine(templates, "settings.json"));
        created.Add(L(".claude/settings.json (права для фоновых сессий)", ".claude/settings.json (permissions for background sessions)"));
        created.Add(SetupDesktopPreview(root, c.Seams.Command()));
        if (c.Seams.Which("gh") is not null)
        {
            created.Add(CreateLabels(c, store, root));
        }

        if (c.Seams.Service.Register(root))
        {
            created.Add(L("проект добавлен в службу aiflow (~/.aiflow/projects.json)",
                "the project is added to the aiflow service (~/.aiflow/projects.json)"));
        }

        c.Print(L("Готово:", "Done:") + "\n  " + string.Join("\n  ", created));
        var b = Py.Str(store.Config()["base_branch"]);
        c.Print(L("\nДальше:\n"
            + "  1. Впишите модель ревьюера в .aiflow/config.json → reviewer_model (opencode models deepseek).\n"
            + $"  2. Заполните .github/workflows/ci.yml и сделайте job обязательной проверкой для {b}.\n"
            + "  3. Добавьте в .claude/settings.json allow-правила для сборки и тестов проекта.\n"
            + "  4. Закоммитьте .claude/settings.json, .github/, docs/.\n"
            + "  5. aiflow doctor",
            "\nNext:\n"
            + "  1. Write the reviewer model in .aiflow/config.json → reviewer_model (opencode models deepseek).\n"
            + $"  2. Fill in .github/workflows/ci.yml and make the job a required check for {b}.\n"
            + "  3. Add allow rules for the project build and tests to .claude/settings.json.\n"
            + "  4. Commit .claude/settings.json, .github/, docs/.\n"
            + "  5. aiflow doctor"));
        return 0;
    }

    /// <summary>
    /// <c>setup_desktop_preview</c>: adds the aiflow panel to <c>.claude/launch.json</c> (the Browser pane of the Code
    /// tab of Claude Desktop): one entry that connects to the running panel, one that starts the service with
    /// <paramref name="command"/> (left out when the command line of aiflow is not known). Other configurations stay.
    /// </summary>
    public static string SetupDesktopPreview(string root, IReadOnlyList<string>? command)
    {
        var port = Port(ServiceClient.GlobalConfig()["ui_port"]);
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
            if (PyJson.Read(lp) is not JsonObject existing)
            {
                return L(".claude/launch.json не тронут (в нём комментарии или нестандартный JSON) — "
                    + "добавьте конфигурации aiflow вручную, см. README",
                    ".claude/launch.json is not changed (it has comments or non-standard JSON): "
                    + "add the aiflow configurations by hand, see README");
            }

            data = existing;
        }
        else
        {
            data = new JsonObject { ["version"] = "0.0.1", ["configurations"] = new JsonArray() };
        }

        var kept = (data["configurations"] as JsonArray ?? [])
            .Where(x => !(x is JsonObject conf && Py.Str(Py.Or(conf["name"], string.Empty)).StartsWith("aiflow", StringComparison.Ordinal)))
            .Select(x => x?.DeepClone())
            .ToList();
        data["configurations"] = new JsonArray([.. kept, .. entries]);
        PyJson.Write(lp, data);
        return L(".claude/launch.json (панель aiflow в Browser pane Claude Desktop)",
            ".claude/launch.json (the aiflow panel in the Browser pane of Claude Desktop)");
    }

    // the allow and deny rules of the template that the settings do not have yet
    private static void MergePermissions(string path, string template)
    {
        var settings = PyJson.Read(path) as JsonObject ?? [];
        var tpl = (PyJson.Read(template) as JsonObject)?["permissions"] as JsonObject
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

        PyJson.Write(path, settings);
    }

    // not silent: without plan-approved the plan approval is not set (the queue creates the label itself later, when gh
    // then runs as an account with access, for example after gh_account in .aiflow/config.json)
    private static string CreateLabels(CliContext c, Store store, string root)
    {
        var names = DoctorCommand.LabelNames(store);
        var gh = (c.Seams.Gh ?? GH.Create)(root);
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
            return L("метки GitHub: ", "GitHub labels: ") + string.Join(", ", names);
        }

        return L("метки GitHub НЕ созданы (", "GitHub labels are NOT created (") + string.Join(", ", failed.Select(f => f.Name))
            + "): " + DoctorCommand.Cut(failed[0].Error, 200)
            + L(". Проверьте аккаунт gh (gh_account в .aiflow/config.json) и запустите aiflow init снова",
                ". Check the gh account (gh_account in .aiflow/config.json) and run aiflow init again");
    }

    // int(global_config().get("ui_port") or DEFAULT_PORT)
    private static int Port(JsonNode? value)
    {
        if (!Py.Truthy(value))
        {
            return ServiceClient.DefaultPort;
        }

        return int.TryParse(Py.Str(value).Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var port)
            ? port
            : throw new AiflowError(L($"ui_port в ~/.aiflow/config.json — не число: {Py.Str(value)}",
                $"ui_port in ~/.aiflow/config.json is not a number: {Py.Str(value)}"));
    }

    // str.splitlines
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
