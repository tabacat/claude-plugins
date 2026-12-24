using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools.Sessions;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow doctor</c>: the checks of the environment, one line each. <c>--quick</c> skips the calls of gh, claude and
/// git; <c>--hook</c> (the SessionStart hook) prints only the failed quick checks, as one JSON line with
/// <c>systemMessage</c>. Runs outside a repository too.
/// </summary>
public static class DoctorCommand
{
    public static int Run(CliContext c)
    {
        var root = c.RepositoryRoot;
        if (c.Args.Flag("hook"))
        {
            var bad = new List<string>();
            if (OlderThan(c.Args.Str("min_version"), BuildInfo.Current) is { } needed)
            {
                // in any folder: the plugin needs this app version, whatever the project is
                bad.Add(L($"✗ приложение aiflow {BuildInfo.Current} старше нужной плагину версии {needed} — обновите: aiflow update",
                    $"✗ the aiflow app {BuildInfo.Current} is older than the version {needed} the plugin needs: run aiflow update"));
            }

            if (root is not null && c.Store(root).Initialized)
            {
                bad.AddRange(Checks(c, root, quick: true).Where(r => !r.Ok).Select(r => r.Line));
            }

            if (bad.Count > 0)
            {
                var message = L("aiflow: среда не готова", "aiflow: the environment is not ready") + "\n" + string.Join("\n", bad);
                c.Print(AiflowJson.Line(new JsonObject { ["systemMessage"] = message }));
            }

            return 0;
        }

        var results = Checks(c, root, c.Args.Flag("quick"), withEngine: true);
        foreach (var (_, line) in results)
        {
            c.Print(line);
        }

        return results.All(r => r.Ok) ? 0 : 1;
    }

    /// <summary>
    /// <paramref name="needed"/> when the app version <paramref name="own"/> is older than it, else null. A development
    /// build never is (it runs from the source), and an empty or non-numeric <paramref name="needed"/> asks nothing. The
    /// full versions compare: a pre-release <c>2.3.0-12.g…</c> is older than <c>2.3.0</c>.
    /// </summary>
    public static string? OlderThan(string? needed, string own)
    {
        if (string.IsNullOrWhiteSpace(needed) || BuildInfo.IsDevVersion(own) || BuildInfo.IsDevVersion(needed.Trim()))
        {
            return null;
        }

        needed = needed.Trim();
        return Service.ServiceClient.CompareVersions(own, needed) < 0 ? needed : null;
    }

    /// <summary>The line of a check: <c>✓ label</c>, or <c>✗ label — hint</c>.</summary>
    public static (bool Ok, string Line) Check(string label, bool ok, string hint = "") =>
        (ok, (ok ? "✓ " : "✗ ") + label + (ok || hint.Length == 0 ? string.Empty : $" — {hint}"));

    /// <summary>
    /// The line about the engine: this is the .NET aiflow, its path (the last part of its command line) and its build.
    /// </summary>
    public static (bool Ok, string Line) EngineCheck(CliSeams seams)
    {
        var path = seams.Command() is { Count: > 0 } cmd ? cmd[^1] : "?";
        return Check(L($"движок: dotnet — {path} (aiflow {BuildInfo.Current})", $"engine: dotnet — {path} (aiflow {BuildInfo.Current})"), true);
    }

    /// <summary>
    /// The CLI of the reviewer (<c>reviewer_tool</c>): a known CLI or one the user added, found on this machine. A lookup
    /// only, no process: the login is checked by the review itself.
    /// </summary>
    public static (bool Ok, string Line) ReviewerToolCheck(JsonObject cfg, Func<string, string?> which)
    {
        var id = Queue.Review.ReviewerTools.Id(cfg);
        var label = $"reviewer_tool: {id}";
        var spec = Core.CliTools.CliCatalog.Find(id);
        if (spec is not null)
        {
            return Check(label, Core.CliTools.CliCatalog.Locate(spec, which) is not null,
                L($"{spec.Name} не найден: поставьте его или выберите другой инструмент ревьюера в настройках проекта",
                    $"{spec.Name} is not found: install it or choose another reviewer tool in the project settings"));
        }

        var custom = Core.CliTools.CliToolConfig.Customs(GlobalSettings.ReadTools()).FirstOrDefault(x => x.Id == id);
        if (custom is null)
        {
            return Check(label, false, L("нет такого CLI: выберите инструмент ревьюера в настройках проекта",
                "there is no such CLI: choose the reviewer tool in the project settings"));
        }

        var first = Core.CliTools.CliToolConfig.Words(custom.Run).FirstOrDefault() ?? string.Empty;
        return Check(label, first.Length > 0 && (which(first) is not null || File.Exists(first)),
            L($"{custom.Name}: программа «{first}» не найдена", $"{custom.Name}: the program “{first}” is not found"));
    }

    /// <summary>The checks in order; <paramref name="root"/> null is outside a repository.</summary>
    public static List<(bool Ok, string Line)> Checks(CliContext c, string? root, bool quick, bool withEngine = false)
    {
        var seams = c.Seams;
        var res = new List<(bool Ok, string Line)>();
        if (withEngine)
        {
            res.Add(EngineCheck(seams));
        }

        foreach (var tool in (string[])["git", "gh"])
        {
            res.Add(Check(tool, seams.Which(tool) is not null, L("не найден в PATH", "not found in PATH")));
        }

        // the agent CLIs from the catalogue of the «Tools» card: a lookup only, no process (the hook runs at every session start)
        var claude = Core.CliTools.CliCatalog.Find(Core.CliTools.CliCatalog.Claude)!;
        res.Add(Check(claude.Id, Core.CliTools.CliCatalog.Locate(claude, seams.Which) is not null, L("не найден в PATH", "not found in PATH")));
        var oc = Core.CliTools.CliCatalog.Locate(Core.CliTools.CliCatalog.Find(Core.CliTools.CliCatalog.Opencode)!, seams.Which);
        res.Add(Check(oc is not null ? $"opencode {oc}" : "opencode", oc is not null,
            L("не найден: поставьте OpenCode или впишите путь в ~/.aiflow/config.json → opencode",
                "not found: install OpenCode or write its path in ~/.aiflow/config.json → opencode")));
        if (root is null)
        {
            res.Add(Check(L("git-репозиторий", "git repository"), false, L("запустите в репозитории", "run it in a repository")));
            return res;
        }

        var store = c.Store(root);
        res.Add(Check(".aiflow/config.json", store.Initialized, L("выполните aiflow init", "run aiflow init")));
        var identity = JsonRead.Str(JsonRead.Or(store.Config()["review_identity"], "self"));
        if (identity == "bot")
        {
            var token = seams.Environment("REVIEW_BOT_TOKEN") is { Length: > 0 }
                || File.Exists(Path.Combine(UserHome(seams), ".config", "ai-review", "token"));
            res.Add(Check(L("токен бота", "bot token"), token,
                L("REVIEW_BOT_TOKEN или ~/.config/ai-review/token", "REVIEW_BOT_TOKEN or ~/.config/ai-review/token")));
        }
        else
        {
            res.Add(Check($"review_identity: {identity}", identity == "self", L("ожидается self или bot", "self or bot is expected")));
        }

        if (store.Initialized)
        {
            var cfg = store.Config();
            var login = JsonRead.Str(JsonRead.Or(cfg["gh_account"], string.Empty)).Trim();
            if (login.Length > 0)
            {
                var ok = GhAccount.LoginRegex().IsMatch(login)
                    && (quick || GhAccount.Token(login, seams.RunProcess, seams.Time).Length > 0);
                res.Add(Check($"gh_account: {login}", ok,
                    L($"gh auth login под {login}, затем gh auth switch обратно на прежний аккаунт",
                        $"gh auth login as {login}, then gh auth switch back to the previous account")));
            }

            res.Add(ReviewerToolCheck(cfg, seams.Which));
            if (Queue.Review.ReviewerTools.Id(cfg) == Core.CliTools.CliCatalog.Opencode)
            {
                // not an error without a model: OpenCode then runs its own default, as every other CLI does. The line says
                // so, because that default can be the model the user ran last
                res.Add(Check(JsonRead.Truthy(cfg["reviewer_model"])
                    ? L("reviewer_model в .aiflow/config.json", "reviewer_model in .aiflow/config.json")
                    : L("reviewer_model не задан: ревьюер возьмёт модель OpenCode по умолчанию",
                        "reviewer_model is not set: the reviewer runs the default model of OpenCode"), true));
            }
        }

        if (quick)
        {
            return res;
        }

        if (seams.Which("gh") is not null)
        {
            var p = Call(seams, ["gh", "auth", "status"], root, 30);
            res.Add(Check(L("gh авторизован", "gh is signed in"), p.ExitCode == 0, "gh auth login"));
            if (store.Initialized)
            {
                res.Add(LabelsCheck(seams, store, root));
            }
        }

        if (seams.Which("claude") is not null)
        {
            const string min = ClaudeHolderCli.MinVersion;
            var p = Call(seams, ["claude", "--version"], root, 60);
            var version = p.ExitCode == 0 ? ClaudeHolderCli.VersionOf(p.Stdout) : null;
            res.Add(Check(L($"Claude Code {min} или новее", $"Claude Code {min} or newer"), version >= Version.Parse(min),
                (version is null ? L("claude --version не ответил", "claude --version did not answer") : L($"найден {version}", $"found {version}"))
                + "; claude update"));
        }

        if (store.Initialized)
        {
            var b = JsonRead.Str(store.Config()["base_branch"]);
            var p = Call(seams, ["git", "ls-remote", "--heads", "origin", BranchName.FullRef(b)], root, 30);
            res.Add(Check(L($"ветка {b} на origin", $"branch {b} on origin"), p.ExitCode == 0 && p.Stdout.Trim().Length > 0,
                L($"git push origin {b} или поправьте base_branch в .aiflow/config.json",
                    $"git push origin {b} or correct base_branch in .aiflow/config.json")));
            // not errors of the environment: settings of earlier versions worth a look
            res.AddRange(store.Advice().Values.Select(text => (true, "• .aiflow/config.json: " + text)));
        }

        return res;
    }

    /// <summary>The names of the queue labels in the project's settings (<see cref="Labels.Specs"/> order).</summary>
    public static List<string> LabelNames(Store store) => Aiflow.Service.ProjectSetup.LabelNames(store);

    // without plan-approved the plan approval is not set; init may not have created them (gh ran as another account)
    private static (bool Ok, string Line) LabelsCheck(CliSeams seams, Store store, string root)
    {
        var names = LabelNames(store);
        var p = Call(seams, ["gh", "label", "list", "--json", "name", "--limit", "500"], root, 30);
        HashSet<string>? have = null;
        if (p.ExitCode == 0)
        {
            try
            {
                have = AiflowJson.Parse(p.Stdout.Trim().Length > 0 ? p.Stdout : "[]") is JsonArray items
                    ? [.. items.OfType<JsonObject>().Select(x => JsonRead.Str(x["name"]))]
                    : null;
            }
            catch (System.Text.Json.JsonException)
            {
                have = null;
            }
        }

        var missing = have is null ? [] : names.Where(n => !have.Contains(n)).ToList();
        var hint = have is not null
            ? L("нет в репозитории: ", "missing in the repository: ") + string.Join(", ", missing)
              + L(" — aiflow init создаст их", " — aiflow init creates them")
            : L("список меток не прочитан: ", "could not read the labels: ") + Cut((p.Stderr.Length > 0 ? p.Stderr : p.Stdout).Trim(), 200);
        return Check(L("метки GitHub: ", "GitHub labels: ") + string.Join(", ", names), have is not null && missing.Count == 0, hint);
    }

    /// <summary>
    /// The home folder of the user: <c>USERPROFILE</c> on Windows, <c>HOME</c> elsewhere (through the seam), else the
    /// profile folder.
    /// </summary>
    private static string UserHome(CliSeams seams) =>
        seams.Environment(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME") is { Length: > 0 } home
            ? home
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// Runs a program for a check: one that cannot start or does not end in time is a failed check, not an error.
    /// </summary>
    internal static ProcessResult Call(CliSeams seams, IReadOnlyList<string> cmd, string? cwd, int timeoutSeconds)
    {
        try
        {
            return seams.RunProcess(cmd, cwd, timeoutSeconds, null);
        }
        catch (Exception e) when (e is FileNotFoundException or RunTimeoutException or AiflowError or IOException
            or System.ComponentModel.Win32Exception)
        {
            return new ProcessResult(cmd, 1, string.Empty, e.Message);
        }
    }

    internal static string Cut(string s, int length) => s.Length <= length ? s : s[..length];
}
