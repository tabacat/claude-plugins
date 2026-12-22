using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Tools;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow start-pr</c>: the branch <c>ai/&lt;id&gt;</c> from the fresh base branch, its first commit, the push, the
/// draft PR and the report, in one call. A session made these steps one message each, and every message pays for its
/// whole context again. What is there already (the branch, its commits, an open PR) is used, so a call that failed in
/// the middle is simply run again.
/// </summary>
public static partial class StartPrCommand
{
    private const int GitTimeout = 120;

    // the hooks of the repository run in the commit and the push
    private const int HookTimeout = 600;

    public static int Run(CliContext c)
    {
        var a = c.Args;
        var id = a.Str("id")!;
        var role = a.Str("role")!;
        var plan = a.Flag("plan");
        var title = a.Str("title")!.Trim();
        var file = a.Str("body_file");
        if (plan && role != "planner")
        {
            throw new AiflowError(L("--plan — только для планировщика", "--plan is only for the planner"));
        }

        if (title.Length == 0)
        {
            throw new AiflowError(L("пустой заголовок PR", "the PR title is empty"));
        }

        if (file is not null && a.Str("body") is not null)
        {
            throw new AiflowError(L("нужно что-то одно: --body или --body-file", "give --body or --body-file, not both"));
        }

        // everything that can be refused is refused before the first change
        var body = file is null ? a.Str("body") ?? title : c.ReadText(file);
        var store = c.Store(c.Root);
        if (!JsonRead.Truthy(store.Task(id)))
        {
            throw new AiflowError(L($"задача {id} не найдена в {store.Runs}", $"task {id} not found in {store.Runs}"));
        }

        var cwd = c.Seams.CurrentDirectory();
        var dirs = Git(c, cwd, "rev-parse", "--path-format=absolute", "--git-dir", "--git-common-dir").Split('\n');
        if (dirs.Length < 2 || dirs[0].Trim() == dirs[1].Trim())
        {
            throw new AiflowError(L("это основная папка репозитория: запустите команду в рабочей копии задачи",
                "this is the main folder of the repository: run the command in the worktree of the task"));
        }

        var @base = JsonRead.Str(store.Config()["base_branch"]);
        var branch = $"ai/{id}";
        Git(c, cwd, "fetch", "origin");
        if (Exists(c, cwd, $"refs/heads/{branch}"))
        {
            Git(c, cwd, "switch", branch);
        }
        else if (Exists(c, cwd, $"refs/remotes/origin/{branch}"))
        {
            Git(c, cwd, "switch", "-c", branch, "--track", $"origin/{branch}");
        }
        else
        {
            Git(c, cwd, "switch", "-c", branch, "--no-track", $"origin/{@base}");
        }

        // GitHub opens no PR for a branch without commits of its own
        if (Git(c, cwd, "rev-list", "--count", $"origin/{@base}..HEAD") == "0")
        {
            Git(c, cwd, HookTimeout, "commit", "--allow-empty", "-m", $"{(plan ? "plan" : "start")}: {id}");
        }

        Git(c, cwd, HookTimeout, "push", "-u", "origin", branch);
        var (number, url) = OpenPr(c, cwd, branch) ?? CreatePr(c, cwd, @base, branch, title, body);
        c.Print(L($"Черновик PR #{number}: {url}, ветка {branch}", $"Draft PR #{number}: {url}, branch {branch}"));
        if (plan)
        {
            Git(c, cwd, "switch", "--detach"); // the worker takes the branch in its turn
            c.Print(L("Ветка освобождена. Отчёт plan_ready — отдельно, с заметками для исполнителя.",
                "The branch is released. Report plan_ready separately, with the notes for the worker."));
            return 0;
        }

        AgentCommands.Send(c, id, role, role == "planner" ? "self_execute" : "started", number, a.Str("summary") ?? title);
        return 0;
    }

    private static (long Number, string Url)? OpenPr(CliContext c, string cwd, string branch)
    {
        var p = Gh(c, cwd, "pr", "list", "--head", branch, "--state", "open", "--json", "number,url");
        return AiflowJson.TryParse(p, out var node) && node is JsonArray { Count: > 0 } list && list[0] is JsonObject pr
            && JsonRead.Int(pr["number"]) is { } number ? (number, JsonRead.Str(pr["url"])) : null;
    }

    private static (long Number, string Url) CreatePr(CliContext c, string cwd, string @base, string branch, string title, string body)
    {
        // a file: a plan is longer than some command lines may be
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, body);
            var output = Gh(c, cwd, "pr", "create", "--draft", "--base", @base, "--head", branch, "--title", title, "--body-file", file);
            return PrUrl().Matches(output).LastOrDefault() is { } m
                ? (long.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture), m.Value)
                : throw new AiflowError(L("gh не назвал номер PR: ", "gh did not name the PR: ") + Short(output));
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static bool Exists(CliContext c, string cwd, string name) =>
        c.Seams.RunProcess(["git", "rev-parse", "--verify", "--quiet", name], cwd, GitTimeout, null).ExitCode == 0;

    private static string Git(CliContext c, string cwd, params string[] args) => Git(c, cwd, GitTimeout, args);

    private static string Git(CliContext c, string cwd, int timeout, params string[] args) =>
        Output("git", args, c.Seams.RunProcess(["git", .. args], cwd, timeout, null));

    private static string Gh(CliContext c, string cwd, params string[] args)
    {
        var gh = c.Seams.Need("gh");
        return Output("gh", args, GhRetry.WithRetry(() => c.Seams.RunProcess([gh, .. args], cwd, GitTimeout, null), args, c.Seams.Sleep));
    }

    private static string Output(string program, string[] args, ProcessResult p) => p.ExitCode == 0
        ? p.Stdout.Trim()
        : throw new AiflowError($"{program} {string.Join(' ', args.Take(2))}: {Short(p.Stderr.Trim().Length > 0 ? p.Stderr : p.Stdout)}");

    private static string Short(string text) => text.Trim() is var t && t.Length > 600 ? t[^600..] : t;

    [GeneratedRegex(@"https?://\S+/pull/(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex PrUrl();
}
