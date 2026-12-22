using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core.Tests;

/// <summary><c>StateDir</c> of <c>test_dispatcher.py</c>: the old <c>runs/</c> folder works and moves to <c>.aiflow/</c>.</summary>
public sealed class StateDirTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "aiflow-statedir-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    [Fact]
    public void OldFolderWorksUntilTheProjectMoves()
    {
        var root = Legacy();
        Assert.Equal("runs", Path.GetFileName(new Store(root).Runs));
        var fresh = Path.Combine(_tmp, "new");
        Directory.CreateDirectory(fresh);
        Assert.Equal(".aiflow", Path.GetFileName(new Store(fresh).Runs));
    }

    [Fact]
    public void MoveWaitsForRunningTasks()
    {
        var root = Legacy();
        var store = new Store(root);
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = "a", ["text"] = "x" });
        store.SaveTask(t);
        Assert.Null(Store.MigrateStateDir(root));
        Assert.True(Directory.Exists(Path.Combine(root, "runs")));

        t["state"] = "merged";
        store.SaveTask(t);
        Assert.False(string.IsNullOrEmpty(Store.MigrateStateDir(root)));
        Assert.False(Directory.Exists(Path.Combine(root, "runs")));
        var moved = new Store(root);
        Assert.Equal(".aiflow", Path.GetFileName(moved.Runs));
        Assert.Equal("merged", (string)moved.Task("a")!["state"]!);
        Assert.Equal("bin/\n.aiflow/\n", File.ReadAllText(Path.Combine(root, ".gitignore")));
        var paths = moved.Config()["protected_paths"]!.AsArray().Select(p => (string)p!).ToList();
        Assert.Contains(".aiflow/**", paths);
        Assert.DoesNotContain("runs/**", paths);
        Assert.Null(Store.MigrateStateDir(root));
    }

    private string Legacy()
    {
        var root = Path.Combine(_tmp, "old");
        Directory.CreateDirectory(Path.Combine(root, "runs"));
        AiflowJson.Write(Path.Combine(root, "runs", "config.json"),
            new JsonObject { ["protected_paths"] = new JsonArray(".github/**", "runs/**") });
        File.WriteAllText(Path.Combine(root, ".gitignore"), "bin/\nruns/\n");
        return root;
    }
}

/// <summary><c>OldSettings</c> of <c>test_dispatcher.py</c>, the first two tests: advice about defaults of earlier versions.</summary>
public sealed class OldSettingsTests : IDisposable
{
    private readonly TempProject _p = new();

    public void Dispose() => _p.Dispose();

    [Fact]
    public void OldDefaultsAreNamed()
    {
        Assert.Empty(Settings.StaleSettings(Settings.DefaultConfig()));
        var advice = Settings.StaleSettings(new JsonObject
        {
            ["notify"] = "important",
            ["worker_model"] = "sonnet",
            ["protected_paths"] = new JsonArray(".github/**", "**/auth/**"),
        });
        Assert.Equal(new[] { "auth_path", "notify", "worker_model" }, advice.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("0.2.47", advice["notify"], StringComparison.Ordinal);
        Assert.Contains("\"worker_model\": \"sonnet\"", advice["worker_model"], StringComparison.Ordinal);
    }

    [Fact]
    public void EachAdviceIsGivenOnceAndTheSettingsStay()
    {
        var config = Path.Combine(_p.Store.Runs, "config.json");
        AiflowJson.Write(config, new JsonObject { ["notify"] = "important" });
        Assert.Equal(new[] { "notify" }, _p.Store.NewAdvice().Keys);
        Assert.Empty(_p.Store.NewAdvice());

        AiflowJson.Write(config, new JsonObject { ["notify"] = "important", ["worker_model"] = "opus" });
        Assert.Equal(new[] { "worker_model" }, _p.Store.NewAdvice().Keys);
        Assert.Equal(new[] { "notify", "worker_model" }, _p.Store.Advice().Keys.Order(StringComparer.Ordinal));
        Assert.Equal("important", (string)_p.Store.Config()["notify"]!);
    }
}

/// <summary>
/// <c>TaskSchema</c>: a new task has only described keys, and <see cref="TaskKeys.All"/> is every key of
/// <c>task.json</c>, each once, in the order of the description.
/// </summary>
public sealed class TaskSchemaTests
{
    /// <summary>The keys of <c>task.json</c>: a key added to or dropped from <see cref="TaskKeys"/> changes this list too.</summary>
    private static readonly string[] Keys =
    [
        "id", "title", "text", "user_message", "kind", "interactive", "items", "depends_on", "ui", "planner_model",
        "planner_effort", "planner_context", "worker_model", "worker_effort", "worker_context",
        "allowed_protected_paths", "created_at", "split_of",
        "split_into", "goal", "goal_round", "goal_max_rounds", "goal_extra_rounds", "goal_log", "goal_question_wakes",
        "goal_questions_left",
        "state", "state_at", "history", "stations", "pr", "complexity", "plan_approved", "route", "route_note",
        "self_executed", "direct", "brief", "base_fix", "answer",
        "sessions", "launching", "usage", "waits", "setup", "files_dropped", "after_merge",
        "report_seen", "report_prev", "bounced", "nudged", "auto_resumed", "hung_jobs", "limit_hits", "limit_stopped",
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
