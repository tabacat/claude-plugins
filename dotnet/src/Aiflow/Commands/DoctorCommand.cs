using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow doctor</c> (<c>check</c>, <c>doctor_checks</c>, <c>cmd_doctor</c> of <c>aiflow.py</c>): the checks of the
/// environment, one line each. <c>--quick</c> skips the calls of gh, claude and git; <c>--hook</c> (the SessionStart
/// hook) prints only the failed quick checks, as one JSON line with <c>systemMessage</c>. Runs outside a repository too.
/// </summary>
public static class DoctorCommand
{
    /// <summary>The Python programs the first check looks for, in order.</summary>
    public static readonly IReadOnlyList<string> Pythons = ["python3", "python", "py"];

    public static int Run(CliContext c)
    {
        var root = c.RepositoryRoot;
        if (c.Args.Flag("hook"))
        {
            if (root is null || !c.Store(root).Initialized)
            {
                return 0;
            }

            var bad = Checks(c, root, quick: true).Where(r => !r.Ok).Select(r => r.Line).ToList();
            if (bad.Count > 0)
            {
                var message = L("aiflow: среда не готова", "aiflow: the environment is not ready") + "\n" + string.Join("\n", bad);
                c.Print(PyJson.Line(new JsonObject { ["systemMessage"] = message }));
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

    /// <summary><c>check</c>: <c>✓ label</c>, or <c>✗ label — hint</c>.</summary>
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
    /// The Python check: .NET aiflow needs no Python, but the plugin hooks and the fallback do. The first of
    /// <see cref="Pythons"/> on PATH, its <c>--version</c>; 3.10 or newer is OK.
    /// </summary>
    public static (bool Ok, string Line) PythonCheck(CliSeams seams)
    {
        var exe = Pythons.Select(seams.Which).FirstOrDefault(p => p is not null);
        if (exe is null)
        {
            return Check("python", false, L("не найден в PATH", "not found in PATH"));
        }

        var p = Call(seams, [exe, "--version"], null, 30);
        var text = (p.Stdout.Trim().Length > 0 ? p.Stdout : p.Stderr).Trim();
        var version = p.ExitCode == 0 && text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } words
            ? words[^1]
            : "?";
        return Check($"python {version}", AtLeast(version, 3, 10), L("нужен 3.10+", "3.10+ is needed"));
    }

    /// <summary><c>doctor_checks</c>: the checks in order; <paramref name="root"/> null is outside a repository.</summary>
    public static List<(bool Ok, string Line)> Checks(CliContext c, string? root, bool quick, bool withEngine = false)
    {
        var seams = c.Seams;
        var res = new List<(bool Ok, string Line)> { PythonCheck(seams) };
        if (withEngine)
        {
            res.Add(EngineCheck(seams));
        }

        foreach (var tool in (string[])["git", "gh", "claude"])
        {
            res.Add(Check(tool, seams.Which(tool) is not null, L("не найден в PATH", "not found in PATH")));
        }

        var oc = Opencode.Exe(seams.Which);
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
        var identity = Py.Str(Py.Or(store.Config()["review_identity"], "self"));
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
            var login = Py.Str(Py.Or(cfg["gh_account"], string.Empty)).Trim();
            if (login.Length > 0)
            {
                var ok = GhAccount.LoginRegex().IsMatch(login)
                    && (quick || GhAccount.Token(login, seams.RunProcess, seams.Time).Length > 0);
                res.Add(Check($"gh_account: {login}", ok,
                    L($"gh auth login под {login}, затем gh auth switch обратно на прежний аккаунт",
                        $"gh auth login as {login}, then gh auth switch back to the previous account")));
            }

            res.Add(Check(L("reviewer_model в .aiflow/config.json", "reviewer_model in .aiflow/config.json"),
                Py.Truthy(cfg["reviewer_model"]),
                L("впишите id модели из opencode models", "write a model id from opencode models")));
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
            var p = Call(seams, ["claude", "agents", "--json", "--cwd", root], root, 60);
            var ok = p.ExitCode == 0 && p.Stdout.Trim().StartsWith('[');
            res.Add(Check("agent view (claude agents --json)", ok,
                L("claude update; agent view ещё не раскатан?", "claude update; is agent view not rolled out yet?")));
        }

        if (store.Initialized)
        {
            var b = Py.Str(store.Config()["base_branch"]);
            var p = Call(seams, ["git", "ls-remote", "--heads", "origin", b], root, 30);
            res.Add(Check(L($"ветка {b} на origin", $"branch {b} on origin"), p.ExitCode == 0 && p.Stdout.Trim().Length > 0,
                L($"git push origin {b} или поправьте base_branch в .aiflow/config.json",
                    $"git push origin {b} or correct base_branch in .aiflow/config.json")));
            // not errors of the environment: settings of earlier versions worth a look
            res.AddRange(store.Advice().Values.Select(text => (true, "• .aiflow/config.json: " + text)));
        }

        return res;
    }

    /// <summary>The names of the queue labels in the project's settings (<c>LABEL_SPECS</c> order).</summary>
    public static List<string> LabelNames(Store store)
    {
        var labels = store.Config()["labels"] as JsonObject;
        return [.. Labels.Specs.Select(s => Py.Str(labels?[s.Key]))];
    }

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
                have = PyJson.Parse(p.Stdout.Trim().Length > 0 ? p.Stdout : "[]") is JsonArray items
                    ? [.. items.OfType<JsonObject>().Select(x => Py.Str(x["name"]))]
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

    /// <summary><c>Path.home()</c>: <c>USERPROFILE</c> on Windows, <c>HOME</c> elsewhere (through the seam), else the profile folder.</summary>
    private static string UserHome(CliSeams seams) =>
        seams.Environment(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME") is { Length: > 0 } home
            ? home
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary><c>run</c> of a check: a program that cannot start or does not end in time is a failed check, not an error.</summary>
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

    // sys.version_info >= (major, minor)
    private static bool AtLeast(string version, int major, int minor)
    {
        var parts = version.Split('.');
        if (parts.Length < 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var a)
            || !int.TryParse(new string([.. parts[1].TakeWhile(char.IsAsciiDigit)]), NumberStyles.None, CultureInfo.InvariantCulture, out var b))
        {
            return false;
        }

        return a > major || (a == major && b >= minor);
    }
}
