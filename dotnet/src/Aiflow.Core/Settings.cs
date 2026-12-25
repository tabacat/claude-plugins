using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>Project settings: the defaults of <c>.aiflow/config.json</c> and the notification level.</summary>
public static class Settings
{
    // Store.Config and Store.MigrateConfig give the keys in this order. The panel port and the queue pass interval are
    // settings of the service (GlobalSettings), not of a project: a project file that has them keeps them, unread.
    private const string DefaultConfigJson = """
        {
          "concurrency": 2,
          "remote": true,
          "base_branch": "master",
          "permission_mode": "auto",
          "session_idle_minutes": 30,
          "planner_tool": {"complex": "claude", "simple": "claude"},
          "planner_model": {"complex": "opus", "simple": "opus"},
          "planner_effort": {"complex": "medium", "simple": "medium"},
          "planner_context": 400000,
          "planner_cache_ttl": "",
          "designer_tool": "claude",
          "designer_model": "opus",
          "designer_effort": "medium",
          "designer_context": 220000,
          "discuss_tool": "claude",
          "discuss_model": "opus",
          "discuss_effort": "high",
          "ask_tool": "claude",
          "ask_model": "sonnet",
          "ask_effort": "medium",
          "coordinator_tool": "claude",
          "coordinator_model": "sonnet",
          "coordinator_effort": "",
          "answered_ttl_hours": 24,
          "goal_tool": "claude",
          "goal_model": "opus",
          "goal_effort": "high",
          "goal_max_rounds": 10,
          "goal_auto_approve": true,
          "dev_server": "",
          "ui_preview": {"command": "", "dir": "", "notes": ""},
          "test_command": "",
          "worktree_keep_hours": 1,
          "files_keep_days": 30,
          "session_keep_days": 14,
          "worker_tool": {"trivial": "claude", "simple": "claude", "complex": "claude"},
          "worker_model": {"trivial": "haiku", "simple": "sonnet", "complex": "opus"},
          "worker_effort": {"trivial": "high", "simple": "medium", "complex": "high"},
          "worker_context": 220000,
          "worker_opus_effort": "medium",
          "worker_cache_ttl": "",
          "explorer": "aiflow",
          "search_guard": "deny",
          "description": "",
          "wait_workflows": true,
          "reviewer_tool": "opencode",
          "reviewer_model": "",
          "reviewer_effort": "",
          "reviewer_cache_ttl": "",
          "review_identity": "self",
          "gh_account": "",
          "plan_check": "advisory",
          "plan_check_rounds": 1,
          "plan_check_wait_minutes": 20,
          "max_rounds": 5,
          "retry_rounds": 2,
          "nit_rounds": 1,
          "reviewer_session": "continue",
          "reviewer_idle_minutes": 5,
          "reviewer_timeout_minutes": 45,
          "background_idle_minutes": 30,
          "auto_review": true,
          "max_ci_fixes": 5,
          "review_during_ci": true,
          "review_concurrency": 2,
          "review_shared_files": "together",
          "merge_wait_minutes": 60,
          "require_ci": "auto",
          "ci_appear_minutes": 10,
          "notify": "answers",
          "desktop_notify": true,
          "auto_resume": 1,
          "max_diff_chars": 150000,
          "ci_timeout_minutes": 45,
          "rate_limit_pause_minutes": 30,
          "watch_integration": true,
          "base_fix": "ask",
          "base_fix_reruns": 1,
          "base_infra_rerun_minutes": 30,
          "worktree_setup": [],
          "after_merge": [],
          "labels": {"approved": "plan-approved", "needs_human": "needs-human", "retry": "retry"},
          "goal_keep_paths": [
            ".aiflow/**", ".claude/**", ".opencode/**", "**/*.env*", "**/payments/**", "infra/**"
          ],
          "protected_paths": [
            ".github/**", ".claude/**", ".opencode/**", ".aiflow/**",
            "design/**", "components/ui/**",
            "**/migrations/**", "package-lock.json", "pnpm-lock.yaml", "yarn.lock", "poetry.lock",
            "pyproject.toml", "package.json", "tsconfig*.json", ".eslintrc*", "eslint.config.*",
            "jest.config*", "vitest.config*", "pytest.ini", "setup.cfg",
            "**/payments/**", "infra/**", "**/*.env*"
          ]
        }
        """;

    /// <summary>
    /// The prompt cache lifetime that the option <paramref name="key"/> (<c>worker_cache_ttl</c>) sets: <c>5m</c> or
    /// <c>1h</c>; empty for no option, an empty one or an unknown value of a hand-edited file.
    /// </summary>
    public static string CacheTtl(JsonObject config, string? key) =>
        key is { Length: > 0 } && JsonRead.AsString(config[key]) is "5m" or "1h" ? JsonRead.Str(config[key]) : string.Empty;

    /// <summary>
    /// Events that wait for the user: desktop notifications, and monitor lines at <c>notify: important</c>.
    /// </summary>
    public static readonly IReadOnlySet<string> NotifyKinds = new HashSet<string>
    {
        "goal_done", "answered", "plan_ready", "plan_updated", "needs_input", "needs_human", "merged", "done",
        "amend_lost", "paused", "unpaused", "error", "batch_done", "cancelled", "plan_questions", "after_merge_failed",
        "base_red", "ci_no_runner", "foreign_comment",
    };

    /// <summary>Events that wake the orchestrator but show no desktop notification.</summary>
    public static readonly IReadOnlySet<string> NoToastKinds = new HashSet<string> { "cancelled" };

    /// <summary>Notifications with a sound: a decision or an answer is wanted.</summary>
    public static readonly IReadOnlySet<string> LoudKinds = new HashSet<string>
    {
        "plan_ready", "plan_updated", "plan_questions", "needs_input", "needs_human", "after_merge_failed", "base_red",
        "ci_no_runner",
    };

    /// <summary>Notifications that stay when the task is opened in the panel.</summary>
    public static readonly IReadOnlySet<string> UntaggedToastKinds = new HashSet<string> { "after_merge_failed" };

    /// <summary>The default settings: a new copy on each call, so the caller may change it.</summary>
    public static JsonObject DefaultConfig() => (JsonObject)AiflowJson.Parse(DefaultConfigJson)!;

    /// <summary>The notification level: answers, important, all or none; anything else is answers.</summary>
    public static string NotifyLevel(JsonObject cfg)
    {
        var v = JsonRead.Str(JsonRead.Or(cfg["notify"], JsonValue.Create("answers"))).ToLowerInvariant();
        return v is "answers" or "important" or "all" or "none" ? v : "answers";
    }

    /// <summary>The monitor writes a line about an event of this kind.</summary>
    public static bool ShouldNotify(JsonObject cfg, string kind)
    {
        var level = NotifyLevel(cfg);
        if (level == "answers")
        {
            return kind == "answered";
        }

        return level == "all" || (level == "important" && NotifyKinds.Contains(kind));
    }

    /// <summary>The monitor also writes lines about itself and the service.</summary>
    public static bool NotifyStatus(JsonObject cfg) => NotifyLevel(cfg) is "important" or "all";

    /// <summary>
    /// Values in <c>.aiflow/config.json</c> that were the defaults of earlier versions: advice key → text. aiflow does
    /// not change them (the user may have chosen them), it tells about them once.
    /// </summary>
    public static Dictionary<string, string> StaleSettings(JsonObject user)
    {
        var output = new Dictionary<string, string>();
        if (JsonRead.AsString(user["notify"]) == "important")
        {
            output["notify"] = Lang.L(
                "\"notify\": \"important\" — умолчание до версии 0.2.47: монитор будит оркестратора на каждое "
                + "событие, которое ждёт вас, а это токены. Теперь умолчание — \"answers\" (только ответы на "
                + "вопросы): об остальном говорят системные уведомления и панель",
                "\"notify\": \"important\" was the default before version 0.2.47: the monitor wakes the "
                + "orchestrator on every event that waits for you, and that costs tokens. The default is now "
                + "\"answers\" (only answers to questions): system notifications and the panel cover the rest");
        }

        if (JsonRead.AsString(user["worker_model"]) is { } model)
        {
            output["worker_model"] = Lang.L(
                $"\"worker_model\": \"{model}\" — одна модель исполнителя на все задачи "
                + "(умолчание до версии 0.2.57). Модель по сложности задачи: \"worker_model\": "
                + "{\"trivial\": \"haiku\", \"simple\": \"sonnet\", \"complex\": \"opus\"} и \"worker_effort\": "
                + "{\"trivial\": \"high\", \"simple\": \"medium\", \"complex\": \"high\"}",
                $"\"worker_model\": \"{model}\" is one worker model for all tasks (the "
                + "default before version 0.2.57). A model by task complexity: \"worker_model\": "
                + "{\"trivial\": \"haiku\", \"simple\": \"sonnet\", \"complex\": \"opus\"} and \"worker_effort\": "
                + "{\"trivial\": \"high\", \"simple\": \"medium\", \"complex\": \"high\"}");
        }

        if (JsonRead.Str(JsonRead.Or(user["base_fix"], JsonValue.Create(string.Empty))).ToLowerInvariant() == "auto")
        {
            output["base_fix"] = Lang.L(
                "\"base_fix\": \"auto\" — умолчание прежних версий: когда базовая ветка красная и после "
                + "перезапуска сборки, aiflow сам ставит задачу на починку. Теперь умолчание — \"ask\": aiflow "
                + "спрашивает вас уведомлением, поставить такую задачу или продолжить ревью и мерж",
                "\"base_fix\": \"auto\" was the default of earlier versions: when the base branch is red after "
                + "the build rerun too, aiflow adds a fix task itself. The default is now \"ask\": aiflow asks "
                + "you in a notification whether to add that task or to continue review and merge");
        }

        if (ContainsString(JsonRead.Or(user["protected_paths"], null), "**/auth/**"))
        {
            output["auth_path"] = Lang.L(
                "\"**/auth/**\" в protected_paths — умолчание до версии 0.2.107: под него попадает и папка "
                + "экрана входа во фронтенде. Если защищать нужно серверный код, замените на его путь",
                "\"**/auth/**\" in protected_paths was the default before version 0.2.107: it also covers the "
                + "frontend sign-in screen folder. If you need to protect server code, replace it with that path");
        }

        return output;
    }

    // the item is in the list, is a key of the object or a part of the string
    private static bool ContainsString(JsonNode? value, string item) => value switch
    {
        JsonArray a => a.Any(v => JsonRead.AsString(v) == item),
        JsonObject o => o.ContainsKey(item),
        JsonValue v when JsonRead.AsString(v) is { } s => s.Contains(item, StringComparison.Ordinal),
        _ => false,
    };
}
