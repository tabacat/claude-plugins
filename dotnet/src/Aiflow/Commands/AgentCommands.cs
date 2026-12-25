using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Prompts;
using Aiflow.Queue.Review;
using Aiflow.Service;
using Aiflow.Tools;
using Aiflow.View;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// The short commands of the sessions: <c>report</c>, <c>status</c>, <c>stats</c>, <c>after</c>, <c>approve</c>,
/// <c>reply</c>.
/// </summary>
public static class AgentCommands
{
    /// <summary>Writes the report; pokes the service when it runs the passes.</summary>
    public static int Report(CliContext c)
    {
        var a = c.Args;
        var details = a.Str("details_file") is { Length: > 0 } file ? c.ReadText(file) : string.Empty;
        DesignCommands.CheckReport(c, a.Str("id")!, a.Str("role")!, a.Str("status")!, details);
        if (a.Str("status") == "resolve")
        {
            CheckResolve(c, a.Str("id")!, a.Str("role")!, details);
        }

        return Send(c, a.Str("id")!, a.Str("role")!, a.Str("status")!, a.Int("pr"), a.Str("summary") ?? string.Empty,
            details, a.Str("complexity"), a.Str("model"), a.Str("effort"), a.Str("context"));
    }

    // the decisions of a goal session: a file that the queue could not read is refused while the session is there to correct it
    private static void CheckResolve(CliContext c, string id, string role, string details)
    {
        if (role != "planner" || JsonRead.AsString(c.Store(c.Root).Task(id)?["kind"]) != "goal")
        {
            throw new AiflowError(L("resolve отправляет только сессия цели (--role planner)", "only the session of a goal reports resolve (--role planner)"));
        }

        GoalActions.Parse(details);
    }

    /// <summary>Writes a report, says so and pokes the service.</summary>
    internal static int Send(CliContext c, string id, string role, string status, long? pr, string summary, string details = "",
        string? complexity = null, string? model = null, string? effort = null, string? context = null)
    {
        var rep = Reports.WriteReport(c.Root, id, role, status, pr, summary, details, complexity, model, effort, c.Clock, context);
        c.Print(L("Отчёт записан: ", "Report written: ") + $"{id} {JsonRead.Str(rep["role"])} {JsonRead.Str(rep["status"])}");
        // The planner removed a question from the plan and reported, but the service saw the report only in its turn
        // (up to 45 s): all that time the last notice said "the plan is ready, questions for you: 1".
        if (CliContext.MonitorRuns(c.Store(c.Root)))
        {
            c.Seams.Service.Poke(c.Root);
        }

        return 0;
    }

    /// <summary>The state of the queue as text or JSON; <c>--project</c>: another project of the service.</summary>
    public static int Status(CliContext c)
    {
        var root = c.Root;
        if (c.Args.Str("project") is { Length: > 0 } project)
        {
            root = Prompts.TaskRef(c.Store(root), $"{project}/-").Store.Root;
        }

        var store = c.Store(root);
        var sessions = new JsonObject();
        try
        {
            foreach (var (id, session) in c.Seams.ClisOf(root).Sessions())
            {
                sessions[id] = session.DeepClone();
            }
        }
        catch (AiflowError)
        {
        }

        // the numbers the service has computed already: without them every transcript of every task is parsed here
        SessionStore.SeedFrom(ServiceClient.Home());
        var state = ViewState.BuildState(store, sessions, RepoUrl(c, store.Root), c.Clock, c.Seams.Links);
        state["limit_holds"] = new JsonArray([.. LimitHolds.Read().Select(h => (JsonNode?)h.Key)]); // of the machine, not of the project
        var active = c.Args.Flag("active");
        if (active && state["tasks"] is JsonArray tasks)
        {
            tasks.RemoveAll(t => TaskStates.Terminal.Contains(JsonRead.Str(t?["state"])));
        }

        if (c.Args.Flag("json"))
        {
            c.Print(AiflowJson.Indented(state, 2));
        }
        else
        {
            c.Stdout.Write(View.Status.Text(state, c.Clock, active));
            string? line = null;
            try
            {
                line = Service.Node.NodeCli.StatusLine();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // the queue table is shown also when the node files cannot be read
            }

            if (line is not null)
            {
                c.Print(line);
            }
        }

        return 0;
    }

    // the kept address first: gh goes to the network, and `status` runs on every message to the coordinator
    private static string RepoUrl(CliContext c, string root)
    {
        if (RepoUrls.Known(root) is { } known)
        {
            return known;
        }

        try
        {
            var url = (c.Seams.Gh ?? GH.Create)(root).RepoUrl();
            if (url.Length > 0)
            {
                RepoUrls.Save(root, url);
            }

            return url;
        }
        catch (Exception e) when (e is AiflowError or IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    /// <summary>The statistics of the tasks created in the last <c>--days</c>.</summary>
    public static int Stats(CliContext c)
    {
        var store = c.Store(c.Root);
        if (!store.Initialized)
        {
            throw new AiflowError(L("репозиторий не инициализирован: aiflow init", "the repository is not set up: aiflow init"));
        }

        var stats = View.Stats.Build(store, (int)Math.Clamp(c.Args.Int("days") ?? 0, 0, int.MaxValue), clock: c.Clock);
        if (c.Args.Flag("json"))
        {
            c.Print(AiflowJson.Indented(stats, 2));
        }
        else
        {
            c.Stdout.Write(View.Stats.Text(CliContext.Name(store.Root), stats));
        }

        return 0;
    }

    /// <summary>A task waits for another (or no longer waits).</summary>
    public static int After(CliContext c)
    {
        var id = c.Args.Str("id")!;
        var dep = c.Args.Str("dep")!;
        var remove = c.Args.Flag("remove");
        var here = c.Store(c.Root);
        var (st, tid) = Prompts.TaskRef(here, id);
        Prompts.SetAfter(st, tid, Prompts.DepFrom(here, st, dep), remove, c.Clock);
        c.PokeOwner(st);
        c.Print(remove
            ? L($"{id}: больше не ждёт {dep}", $"{id}: no longer waits for {dep}")
            : L($"{id} начнётся после {dep}", $"{id} starts after {dep}")
              + (Deps.SplitDep(dep).Project is not null
                  ? L(" (планирование — когда она пойдёт на ревью, работа — после её мержа и публикации)",
                      " (planning when it goes to review, the work after it is merged and published)")
                  : L(" (планирование — когда она пойдёт на ревью, работа — после её мержа)",
                      " (planning when it goes to review, the work after it is merged)")));
        return 0;
    }

    /// <summary>Approves the plan of a task (label plan-approved).</summary>
    public static int Approve(CliContext c)
    {
        var id = c.Args.Str("id")!;
        var (st, tid) = Prompts.TaskRef(c.Store(c.Root), id);
        var pr = PlanApproval.ApprovePlan(st, tid, (c.Seams.Gh ?? GH.Create)(st.Root));
        c.PokeOwner(st);
        c.Print(L($"План {id} одобрен (PR #{pr}).", $"Plan {id} is approved (PR #{pr})."));
        return 0;
    }

    /// <summary>
    /// A reply in a review thread of a PR, from the current folder. The marker on its first line shows that the worker
    /// answered the thread.
    /// </summary>
    public static int Reply(CliContext c)
    {
        var body = c.ReadText(c.Args.Str("body_file")!);
        if (!body.TrimStart().StartsWith(ReviewTexts.ReplyMarker, StringComparison.Ordinal))
        {
            body = ReviewTexts.ReplyMarker + "\n" + body;
        }

        var commentId = c.Args.Str("comment_id")!;
        var cwd = c.Seams.CurrentDirectory();
        var s = c.Seams;
        var repo = GH.GhRepo(cwd, null, s.RunProcess, s.Need, s.Sleep);
        var p = s.RunProcess([s.Need("gh"), "api", "--method", "POST",
            $"repos/{repo}/pulls/{c.Args.Int("pr")}/comments/{commentId}/replies", "-f", $"body={body}"], cwd, 60, null);
        if (p.ExitCode != 0)
        {
            var text = (p.Stderr.Length > 0 ? p.Stderr : p.Stdout).Trim();
            throw new AiflowError(L("ответ в тред не отправлен: ", "the thread reply is not sent: ") + text[..Math.Min(300, text.Length)]);
        }

        c.Print(L($"Ответ отправлен в тред {commentId}.", $"Reply sent to the thread {commentId}."));
        return 0;
    }
}
