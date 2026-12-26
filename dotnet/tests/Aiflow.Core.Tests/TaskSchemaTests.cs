using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>
/// A new task has only described keys, and <see cref="TaskKeys.All"/> is every key of <c>task.json</c>, each once, in
/// the order of the description.
/// </summary>
public sealed class TaskSchemaTests
{
    /// <summary>The keys of <c>task.json</c>: a key added to or dropped from <see cref="TaskKeys"/> changes this list too.</summary>
    private static readonly string[] Keys =
    [
        "id", "title", "text", "user_message", "kind", "interactive", "items", "depends_on", "ui",
        "design", "design_brief", "design_notes", "design_done_at", "planner_model", "planner_effort", "planner_context",
        "designer_model", "designer_effort", "designer_context", "worker_model", "worker_effort", "worker_context",
        "allowed_protected_paths", "created_at", "split_of",
        "split_into", "goal", "goal_round", "goal_max_rounds", "goal_extra_rounds", "goal_log", "goal_question_wakes",
        "goal_questions_left", "goal_allowed_paths", "goal_base_fixes", "goal_retries", "goal_stop", "goal_refused",
        "state", "state_at", "history", "stations", "pr", "complexity", "plan_approved", "route", "route_note",
        "self_executed", "direct", "brief", "base_fix", "answer",
        "sessions", "launching", "usage", "waits", "setup", "files_dropped", "after_merge",
        "report_seen", "report_prev", "bounced", "nudged", "auto_resumed", "hung_jobs", "limit_hits", "limit_stopped", "limit_hold",
        "api_retries",
        "plan_check", "plan_seen_at", "plan_questions", "hold", "plan_at", "plan_owed", "revising", "approve_hold",
        "folder_times",
        "amendments", "amend_lost_told", "comments_seen_at", "comments_floor", "foreign_told", "last_command",
        "deps_checked", "deps_published", "deps_wait_merge",
        "ready_at", "review_wait", "auto_review", "review_retried", "extra_rounds", "files_cache", "ci", "ci_checks",
        "pr_lines", "pr_state", "ci_wake", "approved_sha", "approved_at", "awaiting_merge",
        "human_reason", "human_action", "human_watch", "retry_requested", "retry_pending", "retry_note", "path_request",
        "path_asked", "paths_to_tell",
        "notified", "batch_announced", "cleaned", "worktree_drop", "worktree_dropped",
        "worktree_back",
    ];

    [Fact]
    public void ANewTaskHasOnlyDescribedKeys()
    {
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = "a", ["text"] = "x" });
        Assert.Empty(t.Select(p => p.Key).Except(TaskKeys.All));
    }

    [Fact]
    public void KeysAreTheDescribedOnesEachOnce()
    {
        Assert.Equal(Keys, TaskKeys.All);
        Assert.Equal(TaskKeys.All.Count, TaskKeys.All.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void EveryKeyConstantIsInTheList()
    {
        var constants = typeof(TaskKeys).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);
        Assert.Equal(constants.Order(StringComparer.Ordinal), TaskKeys.All.Order(StringComparer.Ordinal));
    }
}
