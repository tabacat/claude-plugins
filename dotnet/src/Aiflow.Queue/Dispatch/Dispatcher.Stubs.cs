using System.Text.Json.Nodes;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The parts of the Dispatcher that later tasks port. Each stub does what keeps the pass neutral: a check finds
/// nothing, a cleanup has nothing to do. The comment names the task that replaces it.
/// </summary>
public partial class Dispatcher
{
    // -- dotnet-dispatch-serve: the dev servers of interactive sessions

    /// <summary><c>check_serves</c> (→ dotnet-dispatch-serve): restarts the dev servers of the task that died.</summary>
    internal void CheckServes(JsonObject t)
    {
    }

    // -- dotnet-dispatch-plan: plan check and amendments

    /// <summary><c>handle_amendments</c> (→ dotnet-dispatch-plan): the session was woken with an amendment; here never.</summary>
    internal bool HandleAmendments(JsonObject t) => false;

    /// <summary><c>start_plan_check</c> (→ dotnet-dispatch-plan): the plan goes to the AI check first; here never.</summary>
    internal bool StartPlanCheck(JsonObject t) => false;

    // -- dotnet-dispatch-flow: review, merge, worktree, base branch, after_merge

    /// <summary><c>run_after_merge</c> (→ dotnet-dispatch-flow).</summary>
    internal bool RunAfterMerge(JsonObject t) => false;

    /// <summary><c>drop_files</c> (→ dotnet-dispatch-flow).</summary>
    internal bool DropFiles(JsonObject t) => false;

    /// <summary><c>drop_worktree</c> (→ dotnet-dispatch-flow).</summary>
    internal bool DropWorktree(JsonObject t) => false;

    /// <summary><c>setup_worktree</c> (→ dotnet-dispatch-flow).</summary>
    internal void SetupWorktree(JsonObject t)
    {
    }

    /// <summary><c>finish_merged</c> (→ dotnet-dispatch-flow): the task closes as merged; here the task stays as it is.</summary>
    internal void FinishMerged(JsonObject t)
    {
    }

    /// <summary><c>record_pr_states</c> (→ dotnet-dispatch-flow).</summary>
    internal void RecordPrStates(List<JsonObject> tasks)
    {
    }

    /// <summary><c>backfill_lines</c> (→ dotnet-dispatch-flow).</summary>
    internal void BackfillLines(List<JsonObject> tasks)
    {
    }

    /// <summary><c>check_base</c> (→ dotnet-dispatch-flow).</summary>
    internal void CheckBase()
    {
    }

    /// <summary><c>check_base_ci</c> (→ dotnet-dispatch-flow).</summary>
    internal void CheckBaseCi()
    {
    }

    /// <summary><c>check_runners</c> (→ dotnet-dispatch-flow).</summary>
    internal void CheckRunners()
    {
    }

    /// <summary><c>check_github</c> (→ dotnet-dispatch-flow): GitHub works; here always.</summary>
    internal bool CheckGithub(bool force = false) => true;

    /// <summary><c>schedule_reviews</c> (→ dotnet-dispatch-flow).</summary>
    internal void ScheduleReviews(List<JsonObject> tasks, Dictionary<string, JsonObject> byId)
    {
    }

    // -- dotnet-dispatch-tasks: needs_human, retry, interactive sessions

    /// <summary><c>do_retry</c> (→ dotnet-dispatch-tasks).</summary>
    internal void DoRetry(JsonObject t)
    {
    }

    /// <summary><c>to_session</c> (→ dotnet-dispatch-tasks): the planner turns the task into an interactive session.</summary>
    internal void ToSession(JsonObject t, JsonObject rep)
    {
    }
}
