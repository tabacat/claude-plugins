using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.View;

namespace Aiflow.Server.Panel.Demo;

/// <summary>
/// The fixture data of the demo panel (<see cref="DemoPanel"/>): the answers of <c>/api/state</c> and the other routes
/// the page reads, by scenario. The projects and tasks are those of the panel design v2.2.0, written with the real keys
/// of a task row and of a project (<c>ViewState</c>) and the real task states (<see cref="TaskStates"/>), so the page
/// draws them as it draws a live queue. Every time is relative to the time of the request. A new scenario is one entry
/// of <see cref="Scenarios"/>.
/// </summary>
public static class DemoFixture
{
    /// <summary>The scenario of <c>takt ui --demo</c> without <c>--scenario</c>.</summary>
    public const string DefaultScenario = "board";

    /// <summary>The scenario whose <c>/api/state</c> hangs: the board and the project list show the placeholder "Loading projects…".</summary>
    public const string Loading = "loading";

    /// <summary>The scenario whose <c>/api/state</c> breaks the connection: the page says the service does not answer.</summary>
    public const string Offline = "offline";

    /// <summary>
    /// The scenario whose first state is the board and every later one breaks the connection: the page
    /// shows the banner over the last data.
    /// </summary>
    public const string OfflineStale = "offlinestale";

    private const string GoalId = "funnel-dashboard";

    // name → the projects of /api/state; loading and offline answer the other routes with the board
    private static readonly (string Name, Func<DateTimeOffset, JsonArray> Projects)[] Scenarios =
    [
        (DefaultScenario, now => Board(now, GoalView.Board)),
        ("goal", now => Board(now, GoalView.Rounds)),
        ("goalhuman", now => Board(now, GoalView.Human)),
        ("goalout", now => Board(now, GoalView.Out)),
        ("goaldeciding", now => Board(now, GoalView.Deciding)),
        ("goalreached", now => Board(now, GoalView.Reached)),
        ("empty", Empty),
        ("noprojects", _ => []),
        (Loading, now => Board(now, GoalView.Board)),
        (Offline, now => Board(now, GoalView.Board)),
        (OfflineStale, now => Board(now, GoalView.Board)),
        // the board with the limits in their edge states: Claude without data, opencode with an error
        (LimitsEdge, now => HeldAtTheLimit(Board(now, GoalView.Board), now)),
        // a task in every console mode; the open actions and the terminal WebSocket answer only here (DemoPanel)
        (ConsoleName, ConsoleBoard),
        // one board with a task row in every state of the design's «Строка задачи — все состояния» (RowsBoard)
        (RowsName, now => [RowsBoard(now)]),
        // the first open of the panel: the wizard of the agent CLIs (get_tools answers setup_done false)
        (ToolSetupName, now => Board(now, GoalView.Board)),
        // the «Tools» card with a disabled CLI and one the user added
        (ToolStatesName, now => Board(now, GoalView.Board)),
    ];

    /// <summary>The scenario of the first-run wizard of the agent CLIs.</summary>
    public const string ToolSetupName = "toolsetup";

    /// <summary>The scenario of the «Tools» card with the states the board does not show (disabled, added).</summary>
    public const string ToolStatesName = "toolstates";

    /// <summary>The scenario with a task row in every state of the design (the measured board of the rows).</summary>
    public const string RowsName = "rows";

    /// <summary>The scenario whose sessions open in the console: the open actions answer a terminal, the WebSocket a canned screen.</summary>
    public const string ConsoleName = "console";

    private const string LimitsEdge = "limitsedge";

    private enum GoalView
    {
        Board,
        Rounds,
        Human,
        Out,
        Deciding,
        Reached,
    }

    /// <summary>The names of the scenarios, in the order of the help.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Scenarios.Select(s => s.Name)];

    /// <summary>Whether <paramref name="name"/> is a scenario.</summary>
    public static bool Has(string? name) => name is not null && Names.Contains(name, StringComparer.Ordinal);

    /// <summary>
    /// The groups the demo starts with, as the design's initial state: «Магазин» expanded and «Внутреннее» collapsed.
    /// A scenario that lacks a group's projects does not show it (a group needs two visible keys).
    /// </summary>
    public static IReadOnlyList<ProjectGroup> DemoGroups() =>
    [
        new ProjectGroup("g0de00001", Lang.L("Магазин", "Shop"), ["shop-api", "billing-worker"], Collapsed: false),
        new ProjectGroup("g0de00002", Lang.L("Внутреннее", "Internal"), ["design-tokens", "docs-site", "infra"], Collapsed: true),
    ];

    /// <summary>The keys of the projects of <paramref name="scenario"/>.</summary>
    public static HashSet<string> ProjectKeys(string scenario, DateTimeOffset now) =>
        Projects(scenario, now).OfType<JsonObject>().Select(p => JsonRead.Str(p["key"])).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The answer of <c>/api/state</c> of <paramref name="scenario"/> at <paramref name="now"/>; <paramref name="groups"/>
    /// are the groups of the demo (the group of <see cref="DemoGroups"/> without them), cut to the projects of the scenario.
    /// </summary>
    public static JsonObject State(string scenario, DateTimeOffset now, IReadOnlyList<ProjectGroup>? groups = null)
    {
        var projects = Projects(scenario, now);
        var keys = projects.OfType<JsonObject>().Select(p => JsonRead.Str(p["key"])).ToHashSet(StringComparer.Ordinal);
        return new JsonObject
        {
            ["version"] = BuildInfo.Version,
            ["lang"] = Lang.Current,
            // the page of the service (several projects, as in the design); no service runs, every action is the demo's
            ["service"] = true,
            ["now"] = Time.Iso(now),
            ["node"] = null,
            ["limits"] = Limits(scenario, now),
            ["app_plugins"] = new JsonArray([.. AppPlugins()["plugins"]!.AsArray().OfType<JsonObject>().Select(p => (JsonNode)new JsonObject
            {
                ["id"] = p["id"]!.DeepClone(),
                ["name"] = p["name"]!.DeepClone(),
                ["version"] = p["version"]!.DeepClone(),
                ["state"] = p["state"]!.DeepClone(),
            })]),
            ["project_groups"] = ProjectGroups.ToJson(ProjectGroups.Visible(groups ?? DemoGroups(), keys.Contains)),
            ["projects"] = projects,
        };
    }

    /// <summary>
    /// The answer of <c>get_machine_settings</c>: the settings of the whole machine, the opencode key set (the key itself
    /// is never answered).
    /// </summary>
    public static JsonObject MachineSettings() => new()
    {
        ["ui_port"] = 8765,
        ["tick_seconds"] = 45,
        ["session_open"] = "panel",
        ["console_keep_tabs"] = true,
        ["console_close_finished"] = false,
        ["remote_chats"] = true,
        ["limits_warn_percent"] = 90,
        ["limits_pace_notify"] = true,
        ["limits_on_exhausted"] = "pause",
        ["limits_approval"] = new JsonObject { ["claude"] = new JsonObject { ["week"] = 80 }, ["opencode"] = new JsonObject { ["week"] = 40 } },
        ["claude_usage_poll"] = true,
        ["update_channel"] = "stable",
        ["opencode_key_set"] = true,
        ["limits_providers"] = new JsonArray(
            LimitsProvider("claude", "Claude", ["five_hour", "week"], new JsonObject
            {
                ["key"] = "claude_usage_poll",
                ["label"] = Lang.L("Точные данные Claude", "Exact Claude data"),
                ["text"] = Lang.L(
                    "раз в 5 минут спрашивать расход у Claude по входу Claude Code на этом компьютере",
                    "every 5 minutes ask Claude for the usage with the Claude Code login of this computer"),
            }),
            LimitsProvider("opencode", "opencode", ["five_hour", "week", "month"]),
            LimitsProvider("codex", "Codex", ["five_hour", "week"]),
            LimitsProvider("antigravity", "Antigravity (Gemini)", ["five_hour", "week"]),
            LimitsProvider("antigravity_3p", "Antigravity (Claude/GPT)", ["five_hour", "week"])),
    };

    private static JsonObject LimitsProvider(string id, string name, string[] windows, JsonObject? pollSetting = null)
    {
        var item = new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["windows"] = new JsonArray([.. windows.Select(w => (JsonNode?)new JsonObject
            {
                ["id"] = w,
                ["label"] = w switch
                {
                    "five_hour" => Lang.L("5 часов", "5 hours"),
                    "week" => Lang.L("неделя", "week"),
                    "month" => Lang.L("месяц", "month"),
                    _ => w,
                },
            })]),
        };
        if (pollSetting is not null)
        {
            item["poll_setting"] = pollSetting;
        }

        return item;
    }

    /// <summary>
    /// The answer of <c>get_tools</c> and of the other tool actions. The board: the rows of the design (three connected,
    /// a login needed, not installed, an error); <see cref="ToolStatesName"/>: Codex disabled and an added CLI;
    /// <see cref="ToolSetupName"/>: the wizard is not answered yet. Paths are neutral.
    /// </summary>
    public static JsonObject Tools(string scenario)
    {
        static JsonObject Row(string id, string name, string abbr, string state, string? version, string? path, string? login,
            string install, string? error, string[] models, string[] usedBy, string[]? efforts = null, bool session = true,
            bool reviews = true, string? modelFormat = null, bool modelsFixed = false, JsonObject? plugin = null,
            JsonArray? harnesses = null, string? sessionHint = null) => new()
            {
                ["id"] = id,
                ["name"] = name,
                ["abbr"] = abbr,
                ["custom"] = false,
                ["enabled"] = state != "off" && state != "missing" || usedBy.Length > 0,
                ["state"] = state,
                ["why"] = state switch
                {
                    "login" => Lang.L("нужен вход", "sign-in needed"),
                    "missing" => Lang.L("не установлен", "not installed"),
                    "error" => Lang.L("ошибка запуска", "start error"),
                    "off" => Lang.L("отключён", "disabled"),
                    _ => string.Empty,
                },
                ["efforts"] = efforts is not null ? new JsonArray([.. efforts.Select(e => (JsonNode?)e)]) : null,
                ["session"] = session,
                ["reviews"] = reviews,
                ["plugin_id"] = null,
                ["plugin_installed"] = true,
                ["model_format"] = modelFormat,
                ["models_fixed"] = modelsFixed,
                ["model_labels"] = id == "claude"
                    ? new JsonObject { ["opus"] = "Opus", ["sonnet"] = "Sonnet", ["haiku"] = "Haiku", ["fable"] = "Fable" }
                    : null,
                ["session_hint"] = sessionHint,
                ["login_raw"] = id == "opencode",
                ["install_hint"] = install,
                ["harnesses"] = harnesses ?? new JsonArray(),
                ["version"] = version,
                ["path"] = path,
                ["login"] = login,
                ["install"] = install,
                ["error"] = error,
                ["models"] = new JsonArray([.. models.Select(m => (JsonNode?)m)]),
                ["models_at"] = models.Length > 0 && !modelsFixed ? "2026-12-20T09:40:00+00:00" : null,
                ["models_error"] = null,
                ["plugin"] = plugin,
                // the roles of the defaults (project null) that chose this CLI
                ["used_by"] = new JsonArray([.. usedBy.Select(r => (JsonNode?)new JsonObject { ["project"] = null, ["role"] = r })]),
            };

        static JsonArray Harness(string id, string name, bool pluginInstall, bool pluginUpdate, bool mcpInstall, string? installCommand = null)
        {
            var obj = new JsonObject
            {
                ["id"] = id,
                ["name"] = name,
                ["plugin_install"] = pluginInstall,
                ["plugin_update"] = pluginUpdate,
                ["mcp_install"] = mcpInstall,
            };
            if (installCommand is not null)
            {
                obj["install_command"] = installCommand;
            }

            return new JsonArray(obj);
        }

        var setup = scenario == ToolSetupName;
        var states = scenario == ToolStatesName;
        var tools = new JsonArray
        {
            Row("claude", "Claude Code", "CC", "ok", "2.1.4", @"C:\Users\…\.local\bin\claude.exe", Lang.L("выполнен", "signed in"),
                "npm install -g @anthropic-ai/claude-code", null, ["opus", "sonnet", "haiku", "fable"],
                ["planner", "designer", "worker", "discuss", "ask", "coordinator", "goal"],
                efforts: ["low", "medium", "high", "xhigh", "max"], modelFormat: "alias", modelsFixed: true,
                plugin: new JsonObject { ["installed"] = true, ["version"] = "3f9c2e1" },
                harnesses: Harness("claude-code", "Claude Code", false, true, false, "claude plugin install takt@takt-local")),
            Row("opencode", "opencode", "oc", "ok", "1.4.2", @"C:\Users\…\AppData\Roaming\npm\opencode.cmd",
                Lang.L("ключ opencode Go", "opencode Go key"), "npm i -g opencode-ai@latest", null,
                ["opencode-go/deepseek-v4.1-flash", "opencode-go/kimi-k2.5", "opencode-go/glm-5", "openrouter/qwen3-coder"], ["reviewer"],
                efforts: ["low", "medium", "high"], modelFormat: "provider/model",
                harnesses: Harness("opencode", "opencode", true, true, false)),
            Row("codex", "Codex", "Cx", setup || states ? "off" : "ok", "0.64.0", @"C:\Users\…\AppData\Roaming\npm\codex.cmd",
                Lang.L("выполнен", "signed in"), "npm install -g @openai/codex", null, ["gpt-5.2-codex", "gpt-5.2", "gpt-5.2-mini"], [],
                efforts: ["minimal", "low", "medium", "high", "xhigh"],
                harnesses: Harness("codex", "Codex", true, true, false)),
            Row("qwen", "Qwen Code", "Qw", "missing", null, null, null, "npm install -g @qwen-code/qwen-code@latest", null, [], [],
                harnesses: Harness("qwen", "Qwen Code", true, true, false)),
            Row("antigravity", "Antigravity CLI", "Ag", setup ? "off" : "login", "1.2.0", @"C:\Users\…\AppData\Local\Programs\agy\agy.exe",
                Lang.L("нужен вход", "sign-in needed"), "irm https://antigravity.google/cli/install.ps1 | iex", null, ["gemini-3-pro", "gemini-3-flash"], [],
                efforts: ["low", "medium", "high", "xhigh", "max"],
                harnesses: Harness("antigravity", "Antigravity CLI", true, true, false)),
            Row("cursor", "Cursor CLI", "Cu", setup ? "missing" : "error", null, setup ? null : @"C:\Users\…\AppData\Local\cursor-agent\cursor-agent.exe",
                setup ? null : Lang.L("выполнен", "signed in"), "irm 'https://cursor.com/install?win32=true' | iex",
                setup ? null : Lang.L("cursor-agent --version не ответил за 10 с. Проверьте, что он запускается из терминала, и нажмите «Повторить».",
                    "cursor-agent --version did not answer in 10 s. Check that it starts from a terminal and press “Retry”."), [], [],
                reviews: false),
        };
        if (states)
        {
            var aider = Row("custom-aider", "Aider", "AI", "ok", null, @"C:\Users\…\AppData\Roaming\Python\Scripts\aider.exe", null, string.Empty, null,
                [], [], session: false);
            aider["custom"] = true;
            aider["install"] = null;
            aider["install_hint"] = null;
            aider["run"] = "aider --model {model} --message-file {prompt}";
            aider["models_command"] = null;
            tools.Add(aider);
        }

        return new JsonObject { ["tools"] = tools, ["setup_done"] = !setup, ["installable_plugins"] = new JsonArray() };
    }

    private const string PluginSource = "github:acme/takt-plugins";

    /// <summary>
    /// The answer of <c>get_app_plugins</c> and of the actions that change the list (the demo keeps it): one plugin that runs,
    /// one that failed, one to install.
    /// </summary>
    public static JsonObject AppPlugins()
    {
        static JsonObject Installed(string id, string name, string description, string state, params string[] rights) => new()
        {
            ["id"] = id,
            ["name"] = name,
            ["description"] = description,
            ["version"] = "1.2.0",
            ["source"] = PluginSource,
            ["enabled"] = true,
            ["state"] = state,
            ["rights"] = new JsonArray([.. rights.Select(r => (JsonNode)r)]),
        };

        var board = Installed("acme-board", "Acme Board", Lang.L("Доска идей с приоритетами", "A board of ideas with priorities"), "running",
            "projects", "tasks.read", "tasks.create");
        board["task_limit"] = 10;
        var failed = Installed("acme-mail", "Acme Mail", Lang.L("Письма о задачах команде", "Mails about tasks to the team"), "failed", "secrets", "events");
        failed["error"] = Lang.L("процесс плагина завершился", "the process of the plugin ended");
        return new JsonObject
        {
            ["plugins"] = new JsonArray(board, failed),
            ["offered"] = new JsonArray(new JsonObject
            {
                ["id"] = "time-report",
                ["name"] = "Time Report",
                ["description"] = Lang.L("Отчёт по времени задач за неделю", "A weekly report on the time of tasks"),
                ["version"] = "2.0.1",
                ["source"] = PluginSource,
            }),
            ["sources"] = new JsonArray(new JsonObject { ["address"] = PluginSource, ["kind"] = "github", ["count"] = 3 }),
        };
    }

    /// <summary>The answer of <c>prepare_app_plugin</c>: the package of the plugin to install.</summary>
    public static JsonObject AppPluginPackage() => new()
    {
        ["package"] = new JsonObject
        {
            ["token"] = "demo",
            ["id"] = "time-report",
            ["name"] = "Time Report",
            ["version"] = "2.0.1",
            ["source"] = PluginSource,
            ["rights"] = new JsonArray("secrets"),
            ["critical"] = new JsonArray(),
            ["touches"] = new JsonArray("network", "files"),
        },
    };

    /// <summary>The answer of <c>check_update</c>: a newer release is out.</summary>
    public static JsonObject CheckUpdate() => new()
    {
        ["update"] = true,
        ["latest"] = NextVersion(),
        ["latest_url"] = "https://github.com/example/takt/releases/latest",
        ["channel"] = "stable",
    };

    /// <summary>
    /// The <c>limits</c> of <c>/api/state</c> in the shape of the service (<c>LimitModels.cs</c>). The board has every
    /// window state with data: Claude 5 h ok and week above the pace, opencode 5 h almost used up, week used up, month
    /// not started; Codex has only a week; Antigravity has both Gemini and Claude/GPT quota groups. <c>limitsedge</c>
    /// has Claude without a snapshot, opencode with a network error that keeps its last windows, the month without data,
    /// Codex with an API key, and Antigravity without subscription quotas; the week of opencode reached the threshold
    /// and waits for the permission of the user.
    /// </summary>
    public static JsonObject Limits(string scenario, DateTimeOffset now)
    {
        const int hour = 3600;
        const int week = 7 * 24 * hour;
        const int month = 30 * 24 * hour;
        if (scenario == LimitsEdge)
        {
            var fetched = Ago(now, 125);
            return new JsonObject
            {
                ["warn_percent"] = 90,
                ["providers"] = new JsonArray(
                    Provider("claude", "Claude", null, "claude_code", "no_data", "no_snapshot",
                        Lang.L("Нет снимка лимитов: он появится после первого ответа сессии Claude Code, запущенной Takt.",
                            "No limits snapshot yet: it appears after the first answer of a Claude Code session started by Takt."),
                        null, null, [NoWindow("five_hour", 5 * hour), NoWindow("week", week)]),
                    Provider("opencode", "opencode", "Go", "opencode_api", "error", "network",
                        Lang.L("Не удалось связаться с opencode: показаны данные двухчасовой давности.",
                            "Could not reach opencode: the data is two hours old."),
                        fetched, "ok",
                        [
                            Window(now, "five_hour", "ok", 22, 0.5, 5 * hour),
                            Window(now, "week", "ok", 41, 0.6, week),
                            NoWindow("month", month),
                        ]),
                    Provider("codex", "Codex", null, "codex_app_server", "no_data", "no_limits",
                        Lang.L("вход по ключу API: лимитов подписки нет", "login with an API key: there are no subscription limits"),
                        Ago(now, 2), null, [NoWindow("five_hour", 5 * hour), NoWindow("week", week)]),
                    Provider("antigravity", "Antigravity (Gemini)", null, "antigravity_cli", "no_data", "no_limits",
                        Lang.L("у этого аккаунта Antigravity нет квот подписки", "this Antigravity account has no subscription quotas"),
                        Ago(now, 2), null, [NoWindow("five_hour", 5 * hour), NoWindow("week", week)])),
                ["holds"] = new JsonArray(new JsonObject
                {
                    ["provider"] = "opencode",
                    ["name"] = "opencode",
                    ["at"] = Ago(now, 130),
                    ["windows"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "week",
                        ["used_percent"] = 41,
                        ["threshold_percent"] = 40,
                        ["resets_at"] = Ago(now, -week * 2 / 5 / 60),
                    }),
                    ["waiting"] = 1,
                }),
            };
        }

        return new JsonObject
        {
            ["warn_percent"] = 90,
            ["providers"] = new JsonArray(
                Provider("claude", "Claude", "Max", "claude_code", "ok", null, null, Ago(now, 1), "pace",
                [
                    Window(now, "five_hour", "ok", 34, 0.6, 5 * hour),
                    Window(now, "week", "pace", 62, 0.45, week, runsOutMinutes: 2 * 24 * 60 + 9 * 60),
                ]),
                Provider("opencode", "opencode", "Go", "opencode_api", "ok", null, null, Ago(now, 3), "out",
                [
                    Window(now, "five_hour", "high", 93, 0.7, 5 * hour),
                    Window(now, "week", "out", 100, 0.8, week),
                    IdleWindow("month", month),
                ]),
                Provider("codex", "Codex", "Plus", "codex_app_server", "ok", null, null, Ago(now, 2), "ok",
                    [Window(now, "week", "ok", 28, 0.5, week)]),
                Provider("antigravity", "Antigravity (Gemini)", null, "antigravity_cli", "ok", null, null, Ago(now, 2), "ok",
                [
                    Window(now, "five_hour", "ok", 18, 0.35, 5 * hour),
                    Window(now, "week", "ok", 42, 0.55, week),
                ]),
                Provider("antigravity_3p", "Antigravity (Claude/GPT)", null, "antigravity_cli", "ok", null, null, Ago(now, 2), "ok",
                [
                    IdleWindow("five_hour", 5 * hour),
                    Window(now, "week", "ok", 15, 0.4, week),
                ])),
            ["holds"] = new JsonArray(),
        };
    }

    /// <summary>
    /// The answer of <c>/api/usage</c> (<see cref="UsageReport.Report"/>): rows made up from the tasks of the scenario,
    /// more for a longer period; a project filter as the service has it.
    /// </summary>
    public static JsonObject Usage(string scenario, string period, string project, DateTimeOffset now)
    {
        var p = UsageReport.Period(period);
        var scale = p switch { "month" => 3.4, "all" => 7.2, _ => 1.0 };
        var projects = Projects(scenario, now).OfType<JsonObject>().ToList();
        var built = new List<(string Key, string Name, JsonObject Built)>();
        foreach (var proj in projects)
        {
            var key = JsonRead.Str(proj["key"]);
            if (project.Length > 0 && key != project)
            {
                continue;
            }

            var rows = new JsonArray();
            var i = 0;
            foreach (var t in (proj["tasks"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var id = JsonRead.Str(t["id"]);
                var state = JsonRead.Str(t["state"]);
                if (state is "new" || JsonRead.Str(t["kind"]) == "goal")
                {
                    continue;
                }

                var seed = id.Sum(c => c) % 37;
                var opus = i++ % 3 == 0;
                rows.Add(UsageRow(id, id, "task", opus ? "claude-opus-5-5" : "claude-sonnet-5-5", seed, scale, opus ? 5 : 1));
                if (JsonRead.Float(t["rounds"]) > 0 || state is "in_review" or "merged" or "ready" or "needs_human")
                {
                    rows.Add(UsageRow(id, Lang.L($"{id} · ревью", $"{id} · review"), "reviewer", "deepseek-v4 · opencode", seed / 2, scale * 0.6, 0.1));
                }
            }

            if (rows.Count > 0 && key is "shop-api" or "analytics")
            {
                rows.Add(UsageRow(null, Lang.L("координатор", "coordinator"), "coordinator", "claude-sonnet-5-5", 5, scale * 0.4, 1));
            }

            built.Add((key, JsonRead.Str(proj["name"]), new JsonObject { ["tasks"] = rows, ["unpriced"] = new JsonArray() }));
        }

        return UsageReport.Report(p, UsageReport.Since(p, now, TimeZoneInfo.Local),
            projects.Select(x => (JsonRead.Str(x["key"]), JsonRead.Str(x["name"]))), built);
    }

    /// <summary>The answer of <c>/api/limit_efficiency</c>: machine-wide demo subscription efficiency metrics.</summary>
    public static JsonObject LimitEfficiency(string scenario, int days, DateTimeOffset now)
    {
        _ = Math.Clamp(days, 1, Aiflow.View.LimitEfficiency.MaxDays);
        if (scenario is "empty" or "noprojects" or LimitsEdge)
        {
            return Aiflow.View.LimitEfficiency.Empty();
        }

        static JsonArray Models(params (string Model, double Share)[] items) =>
            new([.. items.Select(i => (JsonNode?)new JsonObject { ["model"] = i.Model, ["share"] = i.Share })]);

        return new JsonObject
        {
            ["min_percent"] = Aiflow.View.LimitEfficiency.MinPercent,
            ["summary"] = new JsonArray(
                new JsonObject
                {
                    ["provider"] = "claude",
                    ["provider_name"] = "Claude",
                    ["plan"] = "Max",
                    ["window"] = "five_hour",
                    ["windows_count"] = 6,
                    ["median_cost_per_percent"] = 1.84,
                    ["median_tokens_no_cache_per_percent"] = 112_000,
                    ["median_tokens_all_per_percent"] = 1_950_000,
                    ["current_used_percent"] = 34,
                    ["current_cost_per_percent"] = 1.91,
                    ["current_tokens_no_cache_per_percent"] = 118_000,
                    ["models"] = Models(("claude-opus-5-5", 0.72), ("claude-sonnet-5-5", 0.28)),
                },
                new JsonObject
                {
                    ["provider"] = "claude",
                    ["provider_name"] = "Claude",
                    ["plan"] = "Max",
                    ["window"] = "week",
                    ["windows_count"] = 3,
                    ["median_cost_per_percent"] = 14.2,
                    ["median_tokens_no_cache_per_percent"] = 890_000,
                    ["median_tokens_all_per_percent"] = 16_400_000,
                    ["current_used_percent"] = 62,
                    ["current_cost_per_percent"] = 13.8,
                    ["current_tokens_no_cache_per_percent"] = 860_000,
                    ["models"] = Models(("claude-opus-5-5", 0.65), ("claude-sonnet-5-5", 0.35)),
                },
                new JsonObject
                {
                    ["provider"] = "codex",
                    ["provider_name"] = "Codex",
                    ["plan"] = "Plus",
                    ["window"] = "week",
                    ["windows_count"] = 2,
                    ["median_cost_per_percent"] = null,
                    ["median_tokens_no_cache_per_percent"] = 145_000,
                    ["median_tokens_all_per_percent"] = 1_120_000,
                    ["current_used_percent"] = 28,
                    ["current_cost_per_percent"] = null,
                    ["current_tokens_no_cache_per_percent"] = 150_000,
                    ["models"] = Models(("gpt-5.2-codex", 1.0)),
                }),
            ["windows"] = new JsonArray(
                new JsonObject
                {
                    ["provider"] = "claude",
                    ["provider_name"] = "Claude",
                    ["plan"] = "Max",
                    ["window"] = "five_hour",
                    ["started_at"] = Time.Iso(now.AddHours(-3)),
                    ["resets_at"] = Time.Iso(now.AddHours(2)),
                    ["current"] = true,
                    ["used_percent"] = 34,
                    ["tokens_no_cache"] = 4_012_000,
                    ["tokens_all"] = 68_000_000,
                    ["cost"] = 64.94,
                    ["cost_per_percent"] = 1.91,
                    ["tokens_no_cache_per_percent"] = 118_000,
                    ["tokens_all_per_percent"] = 2_000_000,
                    ["unexplained_percent"] = 0,
                    ["models"] = Models(("claude-opus-5-5", 0.78), ("claude-sonnet-5-5", 0.22)),
                },
                new JsonObject
                {
                    ["provider"] = "claude",
                    ["provider_name"] = "Claude",
                    ["plan"] = "Max",
                    ["window"] = "five_hour",
                    ["started_at"] = Time.Iso(now.AddHours(-10)),
                    ["resets_at"] = Time.Iso(now.AddHours(-5)),
                    ["current"] = false,
                    ["used_percent"] = 64,
                    ["tokens_no_cache"] = 6_912_000,
                    ["tokens_all"] = 121_600_000,
                    ["cost"] = 113.92,
                    ["cost_per_percent"] = 1.78,
                    ["tokens_no_cache_per_percent"] = 108_000,
                    ["tokens_all_per_percent"] = 1_900_000,
                    ["unexplained_percent"] = 6.5,
                    ["models"] = Models(("claude-opus-5-5", 0.68), ("claude-sonnet-5-5", 0.32)),
                }),
        };
    }

    /// <summary>The answer of <c>/api/settings</c>: the settings form of any project.</summary>
    public static JsonObject Settings() => new()
    {
        ["reviewer_model"] = string.Empty,
        ["explorer"] = "takt",
        ["coordinator_model"] = "sonnet",
        ["coordinator_effort"] = string.Empty,
        ["description"] = string.Empty,
        ["test_command"] = string.Empty,
        ["node"] = null,
        ["models"] = new JsonArray("opus", "sonnet", "haiku"),
        ["models_error"] = null,
        ["version"] = VersionInfo(),
    };

    /// <summary>
    /// The answer of <c>get_project_config</c>: a project with a few values of its own (an old scalar planner model). For
    /// <c>set_project_config</c> (<paramref name="request"/>) the answer has its values applied; nothing is kept. In
    /// <see cref="ToolStatesName"/> the reviewer is the added CLI: no model list, no effort.
    /// </summary>
    public static JsonObject ProjectConfig(JsonObject? request, string scenario = DefaultScenario)
    {
        request = request?["value"] as JsonObject ?? request;
        var user = new JsonObject
        {
            ["description"] = "Интернет-магазин — каталог, корзина, оплата",
            ["planner_model"] = "sonnet",
            ["reviewer_model"] = "opencode-go/deepseek-v4.1-flash",
            ["test_command"] = "docker run --rm -v \"$(pwd)\":/src:ro webshop-tests {args}",
            ["folders"] = new JsonArray(
                Folder(@"C:\Users\me\.takt\design\shop-panel", "UI", "Макет панели: сверяться при задачах по интерфейсу. Что менять — в HANDOFF.md", "planner", "worker", "reviewer"),
                Folder(@"D:\datasets\order-samples", "Примеры заказов", "Обезличенные заказы по типам (оплачен, возврат, отмена) — для тестов выгрузки и отчётов. Большие файлы, не копировать в репозиторий.", "worker"),
                Folder(@"D:\specs\shop-api", "Спека API", "OpenAPI и договорённости с клиентами по формату ответов.", "planner", "reviewer")),
        };
        if (scenario == ToolStatesName)
        {
            user["reviewer_tool"] = "custom-aider";
            user["reviewer_model"] = string.Empty;
        }

        foreach (var (key, value) in request?["set"] as JsonObject ?? [])
        {
            user[key] = value?.DeepClone();
        }

        foreach (var key in (request?["reset"] as JsonArray ?? []).Select(JsonRead.AsString).OfType<string>())
        {
            user.Remove(key);
        }

        var defaults = Layer(Aiflow.Core.Settings.DefaultConfig(), ServiceDefaults());
        var output = ProjectOptions.Snapshot(Layer(defaults.DeepClone().AsObject(), user), user, local: true, defaults);
        output["models"] = DemoModels(scenario);
        return output;
    }

    // an attached folder of the demo project file: read access, the roles in the order of the service
    private static JsonObject Folder(string path, string label, string description, params string[] roles) => new()
    {
        ["path"] = path,
        ["label"] = label,
        ["description"] = description,
        ["access"] = "read",
        ["roles"] = new JsonArray(roles.Select(r => (JsonNode?)r).ToArray()),
    };

    /// <summary>
    /// The answer of <c>get_default_config</c>: the service file sets the reviewer model for every project. For
    /// <c>set_default_config</c> (<paramref name="request"/>) the answer has its values applied; nothing is kept.
    /// </summary>
    public static JsonObject DefaultConfig(JsonObject? request, string scenario = DefaultScenario)
    {
        request = request?["value"] as JsonObject ?? request;
        var service = ServiceDefaults();
        foreach (var (key, value) in request?["set"] as JsonObject ?? [])
        {
            if (!ProjectOptions.IsProjectOnly(key))
            {
                service[key] = value?.DeepClone();
            }
        }

        foreach (var key in (request?["reset"] as JsonArray ?? []).Select(JsonRead.AsString).OfType<string>())
        {
            service.Remove(key);
        }

        var builtIn = Aiflow.Core.Settings.DefaultConfig();
        var output = ProjectOptions.Snapshot(Layer(builtIn.DeepClone().AsObject(), service), service, local: true, builtIn, defaultsMode: true);
        output["models"] = DemoModels(scenario);
        return output;
    }

    // the option keys of the demo's ~/.takt/config.json (dotted keys of nested options)
    private static JsonObject ServiceDefaults() => new() { ["reviewer_model"] = "opencode-go/deepseek-v4.1-flash" };

    // the values over cfg, a dotted key into its nested option
    private static JsonObject Layer(JsonObject cfg, JsonObject values)
    {
        foreach (var (key, value) in values)
        {
            var dot = key.IndexOf('.', StringComparison.Ordinal);
            if (dot > 0 && cfg[key[..dot]] is JsonObject sub)
            {
                sub[key[(dot + 1)..]] = value?.DeepClone();
            }
            else
            {
                cfg[key] = value?.DeepClone();
            }
        }

        return cfg;
    }

    // the model lists of the settings window and the tools of the role rows, cut as the detector cache gives them
    private static JsonObject DemoModels(string scenario)
    {
        string[] keep = ["id", "name", "state", "why", "models", "models_at", "models_error", "efforts", "session", "reviews", "model_format", "models_fixed", "model_labels"];
        var tools = (Tools(scenario)["tools"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(t => (JsonNode?)new JsonObject(keep.Select(k => KeyValuePair.Create(k, t[k]?.DeepClone()))));
        return new()
        {
            ["opencode"] = new JsonArray("deepseek/deepseek-chat", "opencode-go/deepseek-v4.1-flash", "opencode-go/glm-5",
                "opencode-go/kimi-k2.5", "openrouter/deepseek-v4.1", "openrouter/qwen3-coder"),
            ["opencode_error"] = string.Empty,
            ["tools"] = new JsonArray([.. tools]),
        };
    }

    /// <summary>The answer of <c>/api/version</c>.</summary>
    public static JsonObject Version() => new() { ["version"] = VersionInfo() };

    /// <summary>The answer of <c>/api/tray</c>: who waits for the user, the projects, how many tasks run.</summary>
    public static JsonObject Tray(string scenario, DateTimeOffset now)
    {
        var waiting = new JsonArray();
        var names = new JsonArray();
        var active = 0;
        var paused = false;
        foreach (var p in Projects(scenario, now).OfType<JsonObject>())
        {
            var key = JsonRead.Str(p["key"]);
            names.Add(new JsonObject { ["key"] = key, ["name"] = p["name"]?.DeepClone() });
            paused = paused || p["paused"] is JsonObject;
            foreach (var t in (p["tasks"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (JsonRead.Truthy(t["needs"]))
                {
                    waiting.Add(new JsonObject
                    {
                        ["key"] = key,
                        ["project"] = p["name"]?.DeepClone(),
                        ["id"] = t["id"]?.DeepClone(),
                        ["title"] = t["title"]?.DeepClone(),
                        ["needs"] = t["needs"]?.DeepClone(),
                    });
                }
                else if (!TaskStates.Terminal.Contains(JsonRead.Str(t["state"])))
                {
                    active++;
                }
            }
        }

        return new JsonObject { ["waiting"] = waiting, ["projects"] = names, ["active"] = active, ["paused"] = paused };
    }

    /// <summary>The period of <c>/api/daily</c> when the query has none.</summary>
    public const int DailyDays = 30;

    /// <summary>
    /// The answer of <c>/api/daily</c>: <paramref name="days"/> days (1–365, as the real route), the last day today. A known
    /// <paramref name="project"/> gets its share of the numbers; an empty or unknown one, every project.
    /// </summary>
    public static JsonObject Daily(string scenario, int days, string project, DateTimeOffset now)
    {
        days = Math.Clamp(days, 1, 365);
        var projects = Projects(scenario, now);
        var keys = projects.OfType<JsonObject>().Select(p => JsonRead.Str(p["key"])).ToList();
        var share = !string.IsNullOrEmpty(project) && keys.Contains(project)
            ? DemoShare(project) / keys.Sum(DemoShare)
            : 1.0;
        var rows = new JsonArray();
        var finished = new JsonArray();
        if (projects.Count > 0)
        {
            for (var i = days - 1; i >= 0; i--)
            {
                var date = now.UtcDateTime.Date.AddDays(-i);
                var fresh = i < days / 2;  // the later half of the period works on the newer model
                var row = DailyRow(date, i, share, fresh);
                for (var n = 0; n < (int)row["finished"]!; n++)
                {
                    finished.Add(DemoFinishedTask(date, n, fresh));
                }

                rows.Add(row);
            }
        }

        return new JsonObject
        {
            ["days"] = days,
            ["rows"] = rows,
            ["unpriced"] = new JsonArray(),
            ["projects"] = new JsonArray([.. projects.OfType<JsonObject>().Select(p => (JsonNode?)new JsonObject
            {
                ["key"] = p["key"]?.DeepClone(),
                ["name"] = p["name"]?.DeepClone(),
            })]),
            ["finished_tasks"] = finished,
        };
    }

    /// <summary>
    /// The answer of an open action (<c>open_session</c>, <c>open_reviewer</c>, <c>open_orchestrator</c>) in the scenario
    /// <see cref="ConsoleName"/>, in the shape of the service: <c>{ok, terminal, kind, sid}</c>. A task without a session
    /// answers <c>terminal</c> null and <c>kind</c> none; an unknown task null (the generic answer).
    /// </summary>
    public static JsonObject? ConsoleOpen(string action, string? task, string? sid, DateTimeOffset now)
    {
        if (action == "open_orchestrator")
        {
            return Opened(HomeTerminal, "coordinator", "c-home");
        }

        var t = ConsoleTasks(now).FirstOrDefault(x => JsonRead.Str(x["id"]) == task);
        if (t is null)
        {
            return null;
        }

        var items = (t["session_steps"]?["items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var current = t["session"]?["id"] is { } id ? JsonRead.Str(id) : null;
        if (items.Count == 0 && current is null)
        {
            return Opened(null, "none", null);
        }

        var review = action == "open_reviewer";
        var picked = sid is { Length: > 0 } ? sid : current ?? JsonRead.Str(items[^1]["sid"]);
        if (review && picked == ReviewerChatSid)
        {
            return new JsonObject { ["ok"] = true, ["kind"] = "chat", ["sid"] = ReviewerChatSid, ["task"] = task, ["role"] = "reviewer" };
        }

        if (!review && picked == ChatSid)
        {
            // the session in the holder: the chat, no terminal
            return new JsonObject { ["ok"] = true, ["kind"] = "chat", ["sid"] = ChatSid, ["task"] = task, ["role"] = "worker" };
        }

        return Opened(ConsoleTerminal(task!, review), review ? "reviewer" : "attach", picked);
    }

    /// <summary>The session in the holder of the console scenario: the worker of <see cref="ChatTask"/>, shown as a chat.</summary>
    public const string ChatSid = "opencode-5e1a2b3c";

    /// <summary>The finished reviewer in the holder of the console scenario (task <c>orders-index</c>), shown as a read-only chat.</summary>
    public const string ReviewerChatSid = "opencode-7b2c9d10";

    /// <summary>The status of <see cref="ReviewerChatSid"/>: its round is over.</summary>
    public static JsonObject ReviewerChatStatus(DateTimeOffset now) => new()
    {
        ["status"] = "stopped",
        ["model"] = "deepseek-v4",
        ["thread_id"] = "ses_demo_review",
        ["ended_at"] = Ago(now, 690),
        ["error"] = null,
        ["live"] = false,
    };

    /// <summary>The events of <see cref="ReviewerChatSid"/>: the request of the queue and the verdict.</summary>
    public static JsonArray ReviewerChatEvents(DateTimeOffset now)
    {
        var seq = 0;
        JsonObject E(string kind, string? id, string? text) => new()
        {
            ["v"] = 1,
            ["seq"] = ++seq,
            ["at"] = Ago(now, 700),
            ["turn"] = 1,
            ["kind"] = kind,
            ["id"] = id,
            ["text"] = text,
        };
        return
        [
            E("user", "msg_r1", Lang.L("Проверь PR #55: раунд 1.", "Review PR #55: round 1.")),
            E("text", "prt_r1", Lang.L("Замечаний нет: индекс совпадает с запросом, тесты есть. Одобряю.",
                "No findings: the index matches the query and there are tests. Approved.")),
        ];
    }

    /// <summary>Demo response for <c>get_task_review</c>: a code review round with inline GitHub-style threads.</summary>
    public static JsonObject TaskReview(string? tid, DateTimeOffset now)
    {
        if (tid is not null && tid != ChatTask)
        {
            return new JsonObject
            {
                ["pr"] = null,
                ["pr_url"] = null,
                ["pr_state"] = null,
                ["fetched_at"] = null,
                ["active_round"] = null,
                ["rounds"] = new JsonArray(),
                ["plan_review"] = null,
            };
        }

        const long pr = 61;
        const string prUrl = "https://github.com/acme/webshop/pull/61";
        return new JsonObject
        {
            ["pr"] = pr,
            ["pr_url"] = prUrl,
            ["pr_state"] = "open",
            ["fetched_at"] = Ago(now, 4),
            ["active_round"] = null,
            ["rounds"] = new JsonArray(
                new JsonObject
                {
                    ["round"] = 1,
                    ["max_rounds"] = 3,
                    ["status"] = "changes_requested",
                    ["at"] = Ago(now, 8),
                    ["summary"] = Lang.L("Найдена 1 проблема с пустым префиксом и 1 мелкое замечание.",
                        "Found 1 blocking issue with empty prefixes and 1 nit."),
                    ["message"] = null,
                    ["pr"] = pr,
                    ["pr_url"] = prUrl,
                    ["reviewer_sid"] = ReviewerChatSid,
                    ["threads"] = new JsonArray(
                        new JsonObject
                        {
                            ["id"] = "PRRT_demo_1",
                            ["comment_id"] = 9001,
                            ["path"] = "search/suggest.py",
                            ["line"] = 15,
                            ["start_line"] = 13,
                            ["side"] = "RIGHT",
                            ["diff_hunk"] = "@@ -12,4 +12,8 @@ def suggest(prefix, limit=8):\n-    rows = index.scan(prefix)\n+    prefix = prefix.strip().lower()\n+    if len(prefix) < 2:\n+        return []",
                            ["is_resolved"] = false,
                            ["is_outdated"] = false,
                            ["severity"] = "blocking",
                            ["round"] = 1,
                            ["html_url"] = $"{prUrl}#discussion_r9001",
                            ["comments"] = new JsonArray(
                                new JsonObject
                                {
                                    ["id"] = 9001,
                                    ["author"] = "takt-reviewer",
                                    ["avatar_url"] = null,
                                    ["role"] = "reviewer",
                                    ["body"] = Lang.L("**blocking**: Для CJK-запросов длина в 1 символ валидна — не отбрасывайте их жёстко по `len < 2`.",
                                        "**blocking**: 1-character CJK queries are valid — do not drop them unconditionally with `len < 2`."),
                                    ["created_at"] = Ago(now, 8),
                                    ["html_url"] = $"{prUrl}#discussion_r9001",
                                },
                                new JsonObject
                                {
                                    ["id"] = 9002,
                                    ["author"] = "worker",
                                    ["avatar_url"] = null,
                                    ["role"] = "worker",
                                    ["body"] = Lang.L("Исправлю проверку минимальной длины и добавлю тест.", "Will adjust the min-length check and add a test."),
                                    ["created_at"] = Ago(now, 6),
                                    ["html_url"] = $"{prUrl}#discussion_r9002",
                                }),
                        }),
                    ["general_comments"] = new JsonArray(),
                }),
            ["plan_review"] = new JsonObject
            {
                ["status"] = "ok",
                ["at"] = Ago(now, 14),
                ["pr"] = pr,
                ["pr_url"] = prUrl,
                ["summary"] = Lang.L("План проверен, замечаний нет.", "Plan checked, no findings."),
                ["message"] = null,
                ["findings"] = new JsonArray(),
                ["reviewer_sid"] = null,
            },
        };
    }

    /// <summary>The compaction threshold of <see cref="ChatSid"/> until another one is chosen.</summary>
    public const long ChatWindow = 200_000;

    /// <summary>The model of <see cref="ChatSid"/> until another one is chosen.</summary>
    private const string ChatModel = "deepseek/deepseek-v4";

    /// <summary>A model and an effort chosen in the page; empty: the default of the CLI.</summary>
    public sealed record ChatChoice(string Model, string Effort);

    /// <summary>What the action <c>session_tools</c> answers for <see cref="ChatSid"/>.</summary>
    public static JsonObject ChatTools() => new()
    {
        ["ok"] = true,
        ["tool"] = "opencode",
        ["tools"] = new JsonArray(
            new JsonObject { ["id"] = "opencode", ["name"] = "opencode" },
            new JsonObject { ["id"] = "claude", ["name"] = "Claude Code" }),
    };

    /// <summary>What the action <c>session_models</c> answers for <see cref="ChatSid"/> and <paramref name="tool"/>.</summary>
    public static JsonObject ChatModels(string? tool = null)
    {
        var claude = tool == "claude";
        IEnumerable<(string Id, string Label)> models = claude
            ? [("opus", "Opus"), ("sonnet", "Sonnet"), ("haiku", "Haiku"), ("fable", "Fable")]
            : ((string[])[ChatModel, "deepseek/deepseek-v4-lite", "openai/gpt-5"]).Select(m => (Id: m, Label: m));
        return new JsonObject
        {
            ["ok"] = true,
            ["tool"] = claude ? "claude" : "opencode",
            ["name"] = claude ? "Claude Code" : "opencode",
            ["model_format"] = claude ? "alias" : "provider/model",
            ["models"] = new JsonArray([.. models.Select(m => (JsonNode?)new JsonObject { ["value"] = m.Id, ["label"] = m.Label })]),
            ["efforts"] = new JsonArray([.. (claude ? Models.Efforts : ["low", "medium", "high"]).Select(e => (JsonNode?)e)]),
        };
    }

    /// <summary>The task whose worker runs in the holder.</summary>
    public const string ChatTask = "search-suggest";

    /// <summary>
    /// The status of <see cref="ChatSid"/> as <c>/api/session/{sid}/history</c> and the <c>session</c> event give it: the
    /// session waits for the answer to its question. <paramref name="window"/>: its compaction threshold,
    /// <paramref name="model"/>: its model and effort, both as chosen in the page.
    /// </summary>
    public static JsonObject ChatStatus(DateTimeOffset now, long window = ChatWindow, ChatChoice? model = null) => new()
    {
        ["status"] = "waiting",
        ["waiting_for"] = new JsonObject { ["id"] = "que_1", ["text"] = Lang.L("Как сортировать подсказки?", "How to sort the suggestions?") },
        ["model"] = model?.Model ?? ChatModel,
        ["effort"] = model?.Effort ?? "high",
        ["model_source"] = model is null ? "project" : "session",
        ["mode"] = null,
        ["thread_id"] = "ses_demo",
        ["turn_at"] = Ago(now, 3),
        ["ended_at"] = null,
        ["error"] = null,
        ["window"] = window,
        ["window_default"] = ChatWindow,
        ["window_setting"] = string.Empty,
        ["compact"] = true,
        ["compacting"] = false,
        ["queued"] = new JsonArray(),
        ["live"] = true,
    };

    /// <summary>
    /// The events of <see cref="ChatSid"/> in the unified format (<c>takt-events/1</c>): the task, reading, tests, an
    /// edit with its diff, a system note, a question of two parts that waits for the answer and what fills the context.
    /// </summary>
    public static JsonArray ChatEvents(DateTimeOffset now)
    {
        var seq = 0;
        JsonObject E(string kind, string? id, int ago, JsonObject fields)
        {
            var e = new JsonObject { ["v"] = 1, ["seq"] = ++seq, ["at"] = Ago(now, ago), ["turn"] = 1, ["kind"] = kind };
            if (id is not null)
            {
                e["id"] = id;
            }

            foreach (var (k, v) in fields)
            {
                e[k] = v?.DeepClone();
            }

            return e;
        }

        JsonObject Usage(string id, int ago, int input, int output, double cost) => E("usage", id, ago, new JsonObject
        {
            ["input"] = input,
            ["output"] = output,
            ["reasoning"] = 0,
            ["cache_read"] = input / 2,
            ["cache_write"] = 0,
            ["cost"] = cost,
            ["context"] = input,
            ["window"] = 1_000_000,
        });
        static JsonObject Part(string key, long tokens) => new() { ["key"] = key, ["tokens"] = tokens };

        const string patch = "@@ -12,8 +12,22 @@ def suggest(prefix, limit=8):\n-    rows = index.scan(prefix)\n-    return rows[:limit]\n"
            + "+    prefix = prefix.strip().lower()\n+    if len(prefix) < 2:\n+        return []\n+    rows = index.prefix(prefix, limit * 4)\n"
            + "+    return rank(rows)[:limit]\n";
        return
        [
            E("turn_start", null, 12, new JsonObject { ["model"] = ChatModel, ["effort"] = "high", ["agent"] = "build" }),
            E("user", "msg_u1", 12, new JsonObject
            {
                ["text"] = Lang.L("Задача search-suggest: подсказки в поиске товаров. План — в PR #61.", "Task search-suggest: suggestions in the product search. The plan is in PR #61."),
                ["source"] = "queue",
            }),
            E("text", "prt_x1", 11, new JsonObject
            {
                ["text"] = Lang.L("Читаю план и код поиска: подсказки строятся в `search/suggest.py`, индекс — в `search/index.py`.",
                    "Reading the plan and the search code: suggestions come from `search/suggest.py`, the index from `search/index.py`."),
            }),
            E("tool", "prt_t1", 11, new JsonObject
            {
                ["name"] = "read", ["title"] = "search/suggest.py", ["input"] = new JsonObject { ["filePath"] = "search/suggest.py" },
                ["status"] = "done", ["output"] = "def suggest(prefix, limit=8):\n    rows = index.scan(prefix)\n    return rows[:limit]",
            }),
            E("tool", "prt_t2", 9, new JsonObject
            {
                ["name"] = "edit", ["title"] = "search/suggest.py", ["input"] = new JsonObject { ["filePath"] = "search/suggest.py" },
                ["status"] = "done", ["output"] = string.Empty,
                ["diff"] = new JsonArray(new JsonObject { ["path"] = "search/suggest.py", ["added"] = 5, ["removed"] = 2, ["patch"] = patch }),
            }),
            E("tool", "prt_t3", 7, new JsonObject
            {
                ["name"] = "bash", ["title"] = Lang.L("Тесты поиска", "Search tests"), ["input"] = new JsonObject { ["command"] = "pytest tests/search -q" },
                ["status"] = "done", ["output"] = "............\n12 passed in 1.84s",
            }),
            Usage("step_1", 7, 74_300, 920, 0.012),
            E("system", null, 6, new JsonObject
            {
                ["code"] = "restarted", ["text"] = Lang.L("Держатель перезапущен — сессия продолжается", "The holder restarted — the session goes on"),
            }),
            E("text", "prt_x2", 4, new JsonObject
            {
                ["text"] = Lang.L("Подсказки работают по префиксу от двух букв, тесты проходят. Осталось решить, как их **сортировать** и что в них показывать.",
                    "Suggestions work from a two-letter prefix and the tests pass. What is left: how to **sort** them and what to show."),
            }),
            E("ask", "que_1", 3, new JsonObject
            {
                ["ask_kind"] = "question",
                ["text"] = Lang.L("Как сортировать подсказки?", "How to sort the suggestions?"),
                ["options"] = new JsonArray(),
                ["questions"] = new JsonArray(
                    new JsonObject
                    {
                        ["key"] = "sort", ["header"] = Lang.L("Сортировка", "Sorting"), ["text"] = Lang.L("Как сортировать подсказки?", "How to sort the suggestions?"),
                        ["options"] = new JsonArray(Lang.L("По популярности", "By popularity"), Lang.L("По алфавиту", "Alphabetically"), Lang.L("Сначала новые товары", "New products first")),
                        ["multiple"] = false, ["custom"] = true,
                    },
                    new JsonObject
                    {
                        ["key"] = "kinds", ["header"] = Lang.L("Что показывать", "What to show"), ["text"] = Lang.L("Что показывать в подсказках?", "What to show in the suggestions?"),
                        ["options"] = new JsonArray(Lang.L("Товары", "Products"), Lang.L("Категории", "Categories"), Lang.L("Бренды", "Brands")),
                        ["multiple"] = true, ["custom"] = false,
                    }),
            }),
            Usage("step_2", 3, 82_400, 310, 0.006),
            E("context", "context", 3, new JsonObject
            {
                ["used"] = 82_400,
                ["window"] = 1_000_000,
                ["categories"] = new JsonArray(
                    Part("messages", 41_800), Part("mcp_tools", 14_600), Part("system_tools", 13_200), Part("system_prompt", 6_400),
                    Part("skills", 3_400), Part("memory_files", 2_500), Part("custom_agents", 500), Part("autocompact_buffer", 13_000)),
                ["groups"] = new JsonObject
                {
                    ["mcp_tools"] = new JsonArray(
                        new JsonObject { ["server"] = "takt", ["tools"] = 12, ["tokens"] = 6_100 },
                        new JsonObject { ["server"] = "playwright", ["tools"] = 21, ["tokens"] = 8_500 }),
                    ["memory_files"] = new JsonArray(
                        new JsonObject { ["path"] = "AGENTS.md", ["tokens"] = 1_700 },
                        new JsonObject { ["path"] = "search/AGENTS.md", ["tokens"] = 800 }),
                    ["agents"] = new JsonArray(
                        new JsonObject { ["name"] = "takt:explorer", ["tokens"] = 300 },
                        new JsonObject { ["name"] = "takt:researcher", ["tokens"] = 200 }),
                    ["skills"] = new JsonArray(
                        new JsonObject { ["name"] = "code-review", ["tokens"] = 1_900 },
                        new JsonObject { ["name"] = "simplify", ["tokens"] = 1_500 }),
                    ["mcp_deferred"] = new JsonArray(new JsonObject { ["server"] = "browser", ["tools"] = 34 }),
                },
            }),
        ];
    }

    /// <summary>The terminal of a console of <paramref name="task"/>; the reviewer's own.</summary>
    public static string ConsoleTerminal(string task, bool review) => $"demo-term-{task}{(review ? "-review" : string.Empty)}";

    /// <summary>The terminal of the Takt coordinator.</summary>
    public const string HomeTerminal = "demo-term-home";

    /// <summary>
    /// What the terminal <paramref name="terminal"/> shows: a short screen of the program with ANSI colours, lines ended
    /// with CR LF as a pseudo terminal prints them.
    /// </summary>
    public static string ConsoleOutput(string terminal)
    {
        const string dim = "\u001b[2m", bold = "\u001b[1m", blue = "\u001b[38;5;75m", amber = "\u001b[38;5;179m", reset = "\u001b[0m";
        var lines = terminal switch
        {
            HomeTerminal => new[]
            {
                $"{bold}takt{reset} {dim}· координатор · все проекты{reset}",
                string.Empty,
                $"{blue}●{reset} В очереди 8 задач: 3 идут, 1 ждёт вашего ответа.",
                $"{dim}> {reset}",
            },
            _ when terminal.EndsWith("-review", StringComparison.Ordinal) => new[]
            {
                $"{bold}opencode{reset} {dim}· ревью, раунд 2{reset}",
                string.Empty,
                $"{blue}●{reset} Читаю дифф PR: 4 файла, +120 −18.",
                $"{dim}  └ src/orders/pagination.py{reset}",
                $"{blue}●{reset} Проверяю курсор страницы на пустом списке…",
            },
            _ when terminal.Contains("push-settings", StringComparison.Ordinal) => new[]
            {
                $"{bold}claude{reset} {dim}· планировщик{reset}",
                string.Empty,
                $"{amber}?{reset} Какие события слать по умолчанию?",
                $"  {blue}❯ 1. Только заказы и оплаты{reset}",
                "    2. Все события",
                "    3. Ничего — пользователь выберет сам",
            },
            _ => new[]
            {
                $"{bold}claude{reset} {dim}· исполнитель{reset}",
                string.Empty,
                $"{blue}●{reset} Читаю план и код корзины: итоги считаются в cart/totals.py.",
                $"{dim}  └ Read cart/totals.py (212 строк){reset}",
                $"{blue}●{reset} Добавляю totals_cache.py с кешем на ключ корзины.",
                $"{dim}  └ Edit cart/totals_cache.py{reset}",
                $"{blue}●{reset} Пишу тесты: попадание в кеш, сброс, пустая корзина.",
            },
        };
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>The answer of <c>/api/script_log</c>: the output of one finished command.</summary>
    public static JsonObject ScriptLog()
    {
        const string text = "$ npm run docs:deploy\n> build 214 pages\n> upload 214 files\ndone in 41 s\n";
        return new JsonObject { ["text"] = text, ["truncated"] = false, ["size"] = text.Length, ["status"] = "ok" };
    }

    private static JsonArray Projects(string scenario, DateTimeOffset now) =>
        Scenarios.FirstOrDefault(s => s.Name == scenario).Projects?.Invoke(now) ?? Board(now, GoalView.Board);

    // the local panel of a machine with Claude Code and its plugin: the update can be checked (the demo answers a newer
    // release) and the buttons are shown; an action runs nothing
    private static JsonObject VersionInfo() => new()
    {
        ["build"] = BuildInfo.Version,
        ["release_url"] = null,
        ["channel"] = "stable",
        ["can_update"] = true,
        ["reason"] = string.Empty,
        ["harnesses"] = new JsonArray(new JsonObject
        {
            ["name"] = "claude",
            ["title"] = "Claude Code",
            ["installed"] = true,
            ["plugin"] = true,
        }),
    };

    // the version after this one: its last number plus one
    private static string NextVersion()
    {
        var parts = BuildInfo.Version.Split('-', '+')[0].Split('.');
        return int.TryParse(parts[^1], out var last) ? string.Join('.', parts[..^1].Append((last + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))) : BuildInfo.Version;
    }

    // ---------- the limits and the usage ----------

    private static JsonObject Provider(string id, string name, string? plan, string source, string status, string? reason, string? note,
        string? fetchedAt, string? state, JsonObject[] windows) => new()
        {
            ["id"] = id,
            ["name"] = name,
            ["plan"] = plan,
            ["source"] = source,
            ["source_label"] = source switch
            {
                "claude_code" => "Claude Code",
                "opencode_api" => "opencode Go",
                "codex_app_server" => "Codex",
                "antigravity_cli" => "Antigravity CLI",
                _ => source,
            },
            ["status"] = status,
            ["reason"] = reason,
            ["note"] = note,
            ["fetched_at"] = fetchedAt,
            ["state"] = state,
            ["windows"] = new JsonArray([.. windows.Select(w => (JsonNode?)w)]),
        };

    // a window with data: used percent, the share of the window passed; target and times follow from them
    private static JsonObject Window(DateTimeOffset now, string id, string state, int used, double elapsed, int seconds, int? runsOutMinutes = null)
    {
        var resets = now.AddSeconds(Math.Round((1 - elapsed) * seconds));
        return new JsonObject
        {
            ["id"] = id,
            ["state"] = state,
            ["used_percent"] = used,
            ["resets_at"] = Time.Iso(resets),
            ["window_seconds"] = seconds,
            ["started_at"] = Time.Iso(resets.AddSeconds(-seconds)),
            ["elapsed"] = elapsed,
            ["target_percent"] = (int)Math.Round(elapsed * 100),
            ["runs_out_at"] = runsOutMinutes is { } m ? Time.Iso(now.AddMinutes(m)) : null,
        };
    }

    private static JsonObject IdleWindow(string id, int seconds) => new()
    {
        ["id"] = id,
        ["state"] = "idle",
        ["used_percent"] = 0,
        ["resets_at"] = null,
        ["window_seconds"] = seconds,
        ["started_at"] = null,
        ["elapsed"] = null,
        ["target_percent"] = null,
        ["runs_out_at"] = null,
    };

    private static JsonObject NoWindow(string id, int seconds)
    {
        var w = IdleWindow(id, seconds);
        w["state"] = "no_data";
        w["used_percent"] = null;
        return w;
    }

    // a usage row with made-up numbers: the same for the same seed; price per million tokens times a model factor
    private static JsonObject UsageRow(string? id, string label, string kind, string model, int seed, double scale, double factor)
    {
        long N(double v) => (long)Math.Round(v * scale);
        var input = N((seed + 4) * 900);
        var output = N((seed + 6) * 2_100);
        var read = N((seed + 10) * 61_000);
        var write = N((seed + 3) * 5_200);
        var cost = ((input * 3.0) + (output * 15.0) + (read * 0.3) + (write * 3.75)) / 1_000_000 * factor;
        return new JsonObject
        {
            ["id"] = id,
            ["label"] = label,
            ["kind"] = kind,
            ["model"] = model,
            ["cycles"] = N(seed + 12),
            ["input"] = input,
            ["output"] = output,
            ["cache_read"] = read,
            ["cache_write"] = write,
            ["cost"] = Math.Round(cost, 4),
        };
    }

    // ---------- the board ----------

    private static JsonArray Board(DateTimeOffset now, GoalView goal) => WithStats(
    [
        Analytics(now, goal),
        BillingWorker(now),
        Project("design-tokens", "main", 2, now, [], cd: "ok"),
        DocsSite(now),
        Project("infra", "main", 2, now, [], baseCi: BaseCi(now, "main", "ok", ("deploy", "ok"), ("lint", "ok")), cd: "fail"),
        MobileApp(now),
        ShopApi(now),
    ]);

    private static JsonArray Empty(DateTimeOffset now) =>
    [
        Project("analytics", "main", 2, now, []),
        Project("billing-worker", "develop", 2, now, []),
        Project("design-tokens", "main", 2, now, []),
        Project("shop-api", "main", 2, now, []),
    ];

    private static JsonObject Analytics(DateTimeOffset now, GoalView view)
    {
        var tasks = new JsonArray();
        var log = new JsonArray(GoalLog(1, "Собрать события воронки в витрину: события, витрина, тесты.", "funnel-events", "funnel-mart", "funnel-tests"));
        foreach (var (id, title, minutes) in new[]
                 {
                     ("funnel-events", "События воронки в хранилище", 1500),
                     ("funnel-mart", "Витрина воронки продаж", 1400),
                     ("funnel-tests", "Тесты витрины воронки", 1380),
                 })
        {
            tasks.Add(RoundTask(Merged(Task(id, title, "merged", now, minutes, pr: 300 + tasks.Count), now, minutes - 120), 1));
        }

        JsonObject goal;
        switch (view)
        {
            case GoalView.Human:
                log.Add(GoalLog(2, "все смержены", "weekly-report", "funnel-sql"));
                log.Add(GoalLog(3, "Решить, откуда брать визиты для дашборда."));
                tasks.Add(RoundTask(Merged(Task("weekly-report", "Еженедельный отчёт по воронке", "merged", now, 400, pr: 303), now, 90), 2));
                tasks.Add(RoundTask(Merged(Task("funnel-sql", "SQL витрины для дашборда воронки", "merged", now, 380, pr: 304), now, 70), 2));
                goal = Goal(now, "goal_working", 3, 5, 5, log);
                goal["needs"] = Lang.L(
                    "Источник визитов отдаёт данные с задержкой в сутки. Строить дашборд на вчерашних данных или ждать потоковый источник?",
                    "The visits source delivers data a day late. Build the dashboard on yesterday's data or wait for a streaming source?");
                goal["questions"] = new JsonArray("Источник визитов отдаёт данные с задержкой в сутки. Строить дашборд на вчерашних данных или ждать потоковый источник?");
                goal["session"] = Session("goal", "waiting", waiting: true);
                break;
            case GoalView.Rounds:
                log.Add(GoalLog(2, "Недельный отчёт и SQL для дашборда.", "weekly-report", "funnel-sql"));
                log.Add(GoalLog(3, "Страница дашборда и алерты по падению конверсии.", "funnel-page", "funnel-alerts"));
                tasks.Add(RoundTask(Merged(Task("weekly-report", "Еженедельный отчёт по воронке", "merged", now, 400, pr: 303), now, 150), 2));
                tasks.Add(RoundTask(Merged(Task("funnel-sql", "SQL витрины для дашборда воронки", "merged", now, 380, pr: 304), now, 130), 2));
                tasks.Add(RoundTask(Running(Task("funnel-page", "Страница дашборда воронки", "in_progress", now, 60), now,
                    "Вёрстка графика воронки по шагам; тесты страницы пишутся."), 3));
                tasks.Add(RoundTask(Planning(Task("funnel-alerts", "Алерты при падении конверсии", "planning", now, 20), now), 3));
                goal = Goal(now, "goal_waiting", 3, 7, 5, log);
                goal["activity"] = Lang.L("круг 3 из 10: идут funnel-page, funnel-alerts", "round 3 of 10: funnel-page, funnel-alerts run");
                break;
            case GoalView.Out:
                // the rounds ran out: three rounds of three, the goal is not reached
                log.Add(GoalLog(2, "Недельный отчёт и SQL для дашборда.", "weekly-report", "funnel-sql"));
                log.Add(GoalLog(3, "Страница дашборда и алерты по падению конверсии.", "funnel-page", "funnel-alerts"));
                tasks.Add(RoundTask(Merged(Task("weekly-report", "Еженедельный отчёт по воронке", "merged", now, 400, pr: 303), now, 250), 2));
                tasks.Add(RoundTask(Merged(Task("funnel-sql", "SQL витрины для дашборда воронки", "merged", now, 380, pr: 304), now, 230), 2));
                tasks.Add(RoundTask(Merged(Task("funnel-page", "Страница дашборда воронки", "merged", now, 200, pr: 305), now, 40), 3));
                var alerts = Task("funnel-alerts", "Алерты при падении конверсии", "cancelled", now, 180);
                alerts["stage"] = 3;
                tasks.Add(RoundTask(alerts, 3));
                goal = Goal(now, "needs_human", 3, 7, 6, log, max: 3);
                goal["needs"] = Lang.L("круги цели кончились", "the goal's rounds ran out");
                goal["action"] = Lang.L("«Повторить» даст ещё кругов; или снимите цель", "\"Retry\" gives more rounds; or cancel the goal");
                break;
            case GoalView.Deciding:
            case GoalView.Reached:
                // every task of round 3 is merged: the goal session decides what is next, or it reported the goal reached
                var reached = view == GoalView.Reached;
                var ago = reached ? 120 : 0;
                log.Add(GoalLog(2, "Недельный отчёт и SQL для дашборда.", "weekly-report", "funnel-sql"));
                log.Add(GoalLog(3, "Страница дашборда и алерты по падению конверсии.", "funnel-page", "funnel-alerts"));
                tasks.Add(RoundTask(Merged(Task("weekly-report", "Еженедельный отчёт по воронке", "merged", now, 400 + ago, pr: 303), now, 250 + ago), 2));
                tasks.Add(RoundTask(Merged(Task("funnel-sql", "SQL витрины для дашборда воронки", "merged", now, 380 + ago, pr: 304), now, 230 + ago), 2));
                tasks.Add(RoundTask(Merged(Task("funnel-page", "Страница дашборда воронки", "merged", now, 200 + ago, pr: 305), now, 40 + ago), 3));
                tasks.Add(RoundTask(Merged(Task("funnel-alerts", "Алерты при падении конверсии", "merged", now, 180 + ago, pr: 306), now, 12 + ago), 3));
                goal = Goal(now, reached ? "done" : "goal_working", 3, 7, 7, log);
                break;
            default:
                log.Add(GoalLog(2, "Недельный отчёт и SQL для дашборда.", "weekly-report", "funnel-sql"));
                tasks.Add(RoundTask(Spent(Running(Task("weekly-report", "Еженедельный отчёт по воронке", "in_progress", now, 40), now,
                    "Собирает запрос к витрине заказов; тесты отчёта пишутся."), 54_000, 0.18), 2));
                tasks.Add(RoundTask(Spent(Running(Task("funnel-sql", "SQL витрины для дашборда воронки", "in_progress", now, 25), now,
                    "Пишет запросы витрины и тесты на них."), 31_000, 0.11), 2));
                goal = Goal(now, "goal_waiting", 2, 5, 3, log);
                goal["activity"] = Lang.L("круг 2 из 10: идут weekly-report, funnel-sql", "round 2 of 10: weekly-report, funnel-sql run");
                break;
        }

        // the merged tasks of the past rounds keep their sessions: the All steps window opens them in the console
        foreach (var merged in tasks.OfType<JsonObject>().Where(x => JsonRead.Str(x["state"]) == "merged"))
        {
            PastSessions(merged, now, (int)(now - DateTimeOffset.Parse(JsonRead.Str(merged["state_at"]), System.Globalization.CultureInfo.InvariantCulture)).TotalMinutes);
        }

        GoalRounds(now, goal, tasks, view switch
        {
            GoalView.Human => "human",
            GoalView.Out => "out",
            GoalView.Deciding => "deciding",
            GoalView.Reached => "reached",
            _ => "waiting",
        });
        tasks.Insert(0, goal);
        return Project("analytics", "main", 2, now, tasks,
            baseCi: BaseCi(now, "main", "ok", ("CI", "ok"), ("CD", "ok")),
            folders:
            [
                AttachedFolder(now, @"D:\data\crm-exports", "Выгрузки CRM", "Сырые выгрузки CRM за 2026 — образцы для тестов витрины", "read", files: 240, minutesAgo: 3000),
                AttachedFolder(now, @"D:\specs\funnel-metrics", "Спека метрик", "Определения метрик воронки", "read", missing: true),
            ],
            manual:
            [
                Manual(1, "CD", null,
                    Input("target", "choice", "Where to deploy", required: true, value: "staging", "staging", "production"),
                    Input("version", "string", "Version to deploy", required: true),
                    Input("dry_run", "boolean", "Only show what would change", value: "true")),
                Manual(2, "refresh-mart", new JsonObject { ["state"] = "ok", ["url"] = null, ["at"] = Ago(now, 190) }),
            ]);
    }

    // a workflow with a manual start; joined with the ones of BaseCi by name
    private static JsonObject Manual(int id, string name, JsonObject? last, params JsonNode[] inputs) => new()
    {
        ["id"] = id,
        ["path"] = $".github/workflows/{name.ToLowerInvariant()}.yml",
        ["name"] = name,
        ["inputs"] = new JsonArray(inputs),
        ["last"] = last,
    };

    private static JsonObject Input(string name, string type, string description, bool required = false, string value = "", params string[] options) => new()
    {
        ["name"] = name,
        ["type"] = type,
        ["description"] = description,
        ["required"] = required,
        ["default"] = value,
        ["options"] = new JsonArray([.. options.Select(x => (JsonNode)x)]),
    };

    // the task that waits for the permission of Limits(LimitsEdge)
    private static JsonArray HeldAtTheLimit(JsonArray projects, DateTimeOffset now)
    {
        var task = projects.SelectMany(p => p!["tasks"] as JsonArray ?? []).First(t => JsonRead.AsString(t!["id"]) == "tax-rates")!;
        task["limit_hold"] = new JsonObject { ["provider"] = "opencode", ["role"] = "planner", ["at"] = Ago(now, 12) };
        task["activity"] = Lang.L("ждёт разрешения: лимит opencode", "waits for your permission: the limit of opencode");
        return projects;
    }

    private static JsonObject BillingWorker(DateTimeOffset now)
    {
        var invoice = Spent(Task("invoice-pdf", "PDF-счета с QR-кодом оплаты", "in_review", now, 300, pr: 88), 133_000, 0.47);
        invoice["rounds"] = 2;
        invoice["activity"] = "Ревью прошло; мерж ждёт зелёной сборки develop.";
        invoice["ci_checks"] = Checks(now, 88, ("build", "success"), ("test", "success"), ("lint", "success"));
        invoice["session_steps"] = ReviewSteps(now, 2, approved: true);
        var tax = Task("tax-rates", "Ставки НДС из справочника", "new", now, 15);
        tax["activity"] = "Ждёт свободного места: до 2 сессий параллельно.";
        var p = Project("billing-worker", "develop", 2, now, [invoice, tax],
            baseCi: BaseCi(now, "develop", "fail", ("build", "ok"), ("unit", "ok"), ("integration", "fail"), ("lint", "ok"), ("e2e", "ok")));
        p["review_hold"] = new JsonObject
        {
            ["reasons"] = new JsonArray("integration_red"),
            ["at"] = Ago(now, 50),
            ["rerun"] = false,
            ["ask"] = false,
            ["can_fix"] = true,
            ["lifts"] = TaskStates.PauseLifts["integration_red"],
            ["url"] = "https://github.com/example/billing-worker/actions/runs/1001",
        };
        return p;
    }

    private static JsonObject DocsSite(DateTimeOffset now)
    {
        var search = Spent(Task("search-index-rebuild", "Пересборка поискового индекса", "in_progress", now, 120, pr: 21), 64_000, 0.20);
        search["hold"] = new JsonObject { ["at"] = Ago(now, 35), ["reason"] = "manual" };
        search["activity"] = Lang.L("на паузе: очередь проекта остановлена", "paused: the project queue is stopped");
        var p = Project("docs-site", "main", 1, now, [search], baseCi: BaseCi(now, "main", "run", ("build", "ok"), ("deploy", "run")),
            cd: "running");
        p["paused"] = new JsonObject
        {
            ["reason"] = "manual",
            ["reasons"] = new JsonArray("manual"),
            ["at"] = Ago(now, 35),
            ["kept"] = new JsonArray(),
        };
        return p;
    }

    private static JsonObject MobileApp(DateTimeOffset now)
    {
        var push = Spent(Task("push-settings", "Настройки push-уведомлений", "planning", now, 30), 21_000, 0.06);
        push["needs"] = "вопрос планировщика: какие события слать по умолчанию?";
        push["questions"] = new JsonArray("Какие события слать по умолчанию?");
        push["session"] = Session("planner", "waiting", waiting: true);
        var offline = Spent(Task("offline-cache", "Кеш ленты без сети", "ready", now, 200, pr: 214), 176_000, 0.61);
        offline["ci_checks"] = Checks(now, 214, ("build", "success"), ("unit", "success"), ("lint", "success"), ("ios", "in_progress"), ("android", "in_progress"));
        var dark = Spent(Running(Task("dark-mode", "Тёмная тема настроек", "in_progress", now, 55), now, null), 98_000, 0.33);
        return Project("mobile-app", "main", 3, now, [push, offline, dark]);
    }

    private static JsonObject ShopApi(DateTimeOffset now)
    {
        var login = Spent(Task("login-rate-limit", "Лимит попыток входа", "needs_human", now, 260, pr: 57), 96_000, 0.31);
        // the design: stuck on «Ждёт ревью» with a red CI and the protected path it asks for
        login["stage"] = 4;
        login["asks_paths"] = true;
        login["wants_paths"] = new JsonArray(".github/workflows/*");
        login["needs"] = "CI падает на test_cart_totals — тест не из этой задачи.";
        login["action"] = Lang.L("посмотрите упавший тест и решите: чинить здесь или отдельной задачей", "look at the failed test and decide: fix it here or in a separate task");
        login["rounds"] = 3;
        login["ci_checks"] = Checks(now, 57, ("build", "success"), ("test_cart_totals", "failure"), ("lint", "success"));
        var csv = Spent(Task("csv-export", "CSV-выгрузка заказов", "plan_review", now, 90, pr: 56), 48_000, 0.09);
        csv["pr_state"] = "draft";
        csv["needs"] = "Обсудить и одобрить план: три варианта формата дат.";
        var pagination = Spent(Task("api-pagination-fix", "Пагинация в API заказов", "in_review", now, 180, pr: 58), 211_000, 0.89);
        pagination["rounds"] = 2;
        pagination["reviewer_session"] = "demo-reviewer";
        pagination["session_now"] = new JsonObject { ["role"] = "reviewer", ["label"] = "р2 · ревью" };
        pagination["ci_checks"] = Checks(now, 58, ("build", "success"), ("unit", "success"), ("integration", "success"), ("lint", "success"));
        pagination["session_steps"] = ReviewSteps(now, 2, approved: false);
        var cache = Spent(Running(Task("cache-cart-totals", "Кешировать итоги корзины", "in_progress", now, 45), now, "Пишет тесты для totals_cache.py"), 37_000, 0.12);
        var refund = Task("refund-webhook", "Вебхук возвратов", "new", now, 10);
        refund["depends_on"] = new JsonArray("login-rate-limit");
        refund["waits_for"] = new JsonArray("login-rate-limit");
        var cancelled = Task("cart-legacy-api", "Старый API корзины", "cancelled", now, 2000);
        cancelled["state_at"] = Ago(now, 1500);
        cancelled["stage"] = 3;
        var done = Task("orders-index", "Индекс заказов по дате", "merged", now, 900, pr: 55);
        Merged(done, now, 600);
        done["step_scripts"] = new JsonArray(new JsonObject
        {
            ["hook"] = "after_merge",
            ["step"] = 6,
            ["status"] = "ok",
            ["busy"] = false,
            ["scripts"] = new JsonArray(new JsonObject
            {
                ["cmd"] = "npm run docs:deploy",
                ["status"] = "ok",
                ["code"] = 0,
                ["started"] = Ago(now, 599),
                ["at"] = Ago(now, 598),
                ["log"] = true,
            }),
        });
        return Project("shop-api", "main", 2, now, [login, csv, pagination, cache, refund, cancelled, done],
            baseCi: BaseCi(now, "main", "run", ("CI", "ok"), ("CD", "run")),
            folders:
            [
                AttachedFolder(now, @"C:\Users\me\.takt\design\shop-panel", "UI", "Макет панели: сверяться при задачах по интерфейсу. Что менять — в HANDOFF.md", "read", files: 56, minutesAgo: 600),
                AttachedFolder(now, @"D:\data\shop-fixtures", "Фикстуры заказов", "Реальные обезличенные заказы для интеграционных тестов", "write", files: 1320, minutesAgo: 90),
            ]);
    }

    // ---------- the rows scenario ----------

    // the stage of a task row and the steps it skips, so the chain has as many steps as the design's row
    private static JsonObject At(JsonObject t, int stage, params int[] skipped)
    {
        t["stage"] = stage;

        // the design's rows count the time of the current step only
        var minutes = t["steps"] is JsonArray { Count: > 0 } all && all[^1] is JsonObject last ? last["minutes"]?.GetValue<double>() ?? 0 : 0;
        t["steps"] = new JsonArray(new JsonObject { ["step"] = stage, ["minutes"] = minutes, ["human_minutes"] = 0.0, ["cycles"] = new JsonObject() });
        t["skipped"] = new JsonArray([.. skipped.Select(i => (JsonNode?)i)]);
        return t;
    }

    private static JsonObject After(JsonObject t, params string[] ids)
    {
        t["depends_on"] = new JsonArray([.. ids.Select(i => (JsonNode?)i)]);
        t["waits_for"] = new JsonArray([.. ids.Select(i => (JsonNode?)i)]);
        return t;
    }

    // shop-api with the task of every state of the design's «Строка задачи — все состояния»: running, waiting for the
    // user, stuck, waiting for tasks, in review (rounds), queued, paused, a discussion, merged and cancelled; the tasks that
    // wait for them make their «держит N» marks
    private static JsonObject RowsBoard(DateTimeOffset now)
    {
        var cache = At(Spent(Running(Task("cache-cart-totals", "Кешировать итоги корзины", "in_progress", now, 45, pr: 60), now,
            "Пишет тесты для totals_cache.py; хук unit ещё идёт."), 37_000, 0.12), 3, 2);
        cache["pr_state"] = "draft";
        // the row of a goal's task carries the «цель … · раунд N» chip; the goal itself stands in the same project
        RoundTask(cache, 2);
        var goal = Goal(now, "goal_waiting", 2, 2, 1, new JsonArray(GoalLog(1, Lang.L("Первый круг: каркас готов.", "Round 1: the skeleton is ready."))));
        var csv = At(Spent(Task("csv-export", "CSV-выгрузка заказов", "plan_review", now, 90, pr: 56), 48_000, 0.09), 2, 4);
        csv["pr_state"] = "draft";
        csv["needs"] = "Обсудить и одобрить план: три варианта формата дат, нужен выбор.";
        var login = At(Spent(Task("login-rate-limit", "Лимит попыток входа", "needs_human", now, 260, pr: 57), 96_000, 0.31), 3, 2, 4);
        login["asks_paths"] = true;
        login["wants_paths"] = new JsonArray(".github/workflows/*");
        login["needs"] = "CI падает на test_cart_totals — тест не из этой задачи: поправьте тест или разрешите исполнителю его трогать.";
        login["ci_checks"] = Checks(now, 57, ("build", "success"), ("test_cart_totals", "failure"), ("lint", "success"));
        var xlsx = After(At(Task("cart-export-xlsx", "Выгрузка заказов в XLSX", "new", now, 25), 0, 2, 4), "csv-export", "api-pagination-fix", "money-format");
        var pagination = At(Spent(Task("api-pagination-fix", "Пагинация в API заказов", "in_review", now, 180, pr: 58), 211_000, 0.89), 5);
        pagination["rounds"] = 2;
        pagination["asks_paths"] = true;
        var sessions = ReviewSteps(now, 2, approved: false);
        var items = (JsonArray)sessions["items"]!;
        foreach (var (key, role, step) in new[] { ("plan", "planner", 1), ("discuss", "planner", 2), ("work", "worker", 3) })
        {
            var item = StepItem(key, "claude", 0, "", key, "ended", now);
            item["role"] = role;
            item["step"] = step;
            item["half"] = null;
            item["round"] = null;
            items.Insert(step - 1, item);
        }

        pagination["session_steps"] = sessions;
        pagination["ci_checks"] = Checks(now, 58, ("build", "success"), ("unit", "success"), ("integration", "success"), ("lint", "success"));
        var badge = At(Task("cart-badge-count", "Счётчик в значке корзины", "new", now, 3), 0, 1, 2, 4);
        badge["activity"] = "Начнётся, когда освободится сессия: сейчас заняты 2 из 2.";
        var search = At(Spent(Task("search-index-rebuild", "Пересборка поискового индекса", "in_progress", now, 120, pr: 21), 64_000, 0.20), 3, 2, 4);
        search["hold"] = new JsonObject { ["at"] = Ago(now, 35), ["reason"] = "manual" };
        search["activity"] = "Очередь продолжит её с того же места.";
        search["amend_pending"] = 1;
        var webhook = At(Running(Task("webhook-retries", "Пройти со мной политику повторов вебхуков", "discussing", now, 15), now,
            "Сессия с вами: последний ответ 2 мин назад."), 2, 1, 3, 4, 5, 6, 7);
        var money = At(Spent(Merged(Task("money-format", "Формат денежных сумм", "merged", now, 900, pr: 41), now, 600), 58_000, 0.17), 7, 2, 4, 6);
        var legacy = At(Spent(Task("legacy-coupons", "Перенос старых купонов", "cancelled", now, 2000, pr: 39), 22_000, 0.06), 3, 2, 4);
        legacy["pr_state"] = "closed";
        legacy["state_at"] = Ago(now, 1500);
        legacy["activity"] = "Сессии остановлены, PR #39 закрыт.";
        var tasks = new JsonArray(goal, cache, csv, login, xlsx, pagination, badge, search, webhook, money, legacy,
            After(Task("checkout-db-index", "Индекс заказов по корзине", "new", now, 8), "cache-cart-totals"),
            After(Task("api-docs-pagination", "Документация пагинации", "new", now, 7), "api-pagination-fix"),
            After(Task("refund-webhook", "Вебхук возвратов", "new", now, 6), "login-rate-limit"),
            After(Task("changelog-page", "Страница изменений", "new", now, 5), "search-index-rebuild"));
        GoalRounds(now, goal, tasks, "waiting");
        return Project("shop-api", "main", 2, now, tasks, baseCi: BaseCi(now, "main", "ok", ("CI", "ok")));
    }

    // ---------- the console scenario ----------

    // the board of the console scenario: shop-api with a task in each console mode, analytics with a goal task
    private static JsonArray ConsoleBoard(DateTimeOffset now)
    {
        var tasks = ConsoleTasks(now);
        var goal = tasks.First(t => JsonRead.Str(t["kind"]) == "goal");
        var shop = new JsonArray([.. tasks.Where(t => t != goal).Select(t => (JsonNode?)t)]);
        return
        [
            Project("analytics", "main", 2, now, [goal]),
            Project("shop-api", "main", 3, now, shop, baseCi: BaseCi(now, "main", "ok", ("CI", "ok"))),
        ];
    }

    // working, waiting for an answer, idle, in review (the opencode reviewer runs), ended,
    // failed, blocked without a session, and a goal task
    private static List<JsonObject> ConsoleTasks(DateTimeOffset now)
    {
        var plan = TaskStates.Station["planning"];
        var work = TaskStates.Station["in_progress"];
        var review = TaskStates.Station["in_review"];
        string Plan() => Lang.L("План", "Plan");
        string Work() => Lang.L("Реализация", "Implementation");

        var cache = ConsoleTask(Task("cache-cart-totals", "Кешировать итоги корзины", "in_progress", now, 45), now, "worker", "working",
            ("plan", "claude", "planner", plan, null, null, Plan(), "ended", 44),
            ("work", "claude", "worker", work, null, null, Work(), "working", 30));
        cache["activity"] = Lang.L("Пишет тесты для totals_cache.py", "Writes tests for totals_cache.py");

        var push = ConsoleTask(Task("push-settings", "Настройки push-уведомлений", "planning", now, 30), now, "planner", "waiting",
            ("plan", "claude", "planner", plan, null, null, Plan(), "waiting", 28));
        push["needs"] = Lang.L("вопрос планировщика: какие события слать по умолчанию?", "the planner asks: which events to send by default?");
        push["questions"] = new JsonArray(Lang.L("Какие события слать по умолчанию?", "Which events to send by default?"));

        var dark = ConsoleTask(Task("dark-mode", "Тёмная тема настроек", "in_progress", now, 55), now, "worker", "idle",
            ("plan", "claude", "planner", plan, null, null, Plan(), "ended", 54),
            ("work", "claude", "worker", work, null, null, Work(), "idle", 20));

        var csv = ConsoleTask(Task("csv-export", "CSV-выгрузка заказов", "in_progress", now, 90, pr: 56), now, "worker", "working",
            ("plan", "claude", "planner", plan, null, null, Plan(), "ended", 88),
            ("work", "claude", "worker", work, null, null, Work(), "working", 40));

        var pagination = ConsoleTask(Task("api-pagination-fix", "Пагинация в API заказов", "in_review", now, 180, pr: 58), now, null, null,
            ("plan", "claude", "planner", plan, null, null, Plan(), "ended", 178),
            ("work", "claude", "worker", work, null, null, Work(), "ended", 150),
            ("r1-review", "reviewer", "reviewer", review, 1, "review", Lang.L("р1 · ревью", "r1 · review"), "ended", 110),
            ("r1-fix", "claude", "worker", review, 1, "fix", Lang.L("р1 · правки", "r1 · fixes"), "ended", 90),
            ("r2-review", "reviewer", "reviewer", review, 2, "review", Lang.L("р2 · ревью", "r2 · review"), "working", 12));
        pagination["rounds"] = 2;
        pagination["session_now"] = new JsonObject { ["role"] = "reviewer", ["label"] = Lang.L("р2 · ревью", "r2 · review") };

        var done = ConsoleTask(Merged(Task("orders-index", "Индекс заказов по дате", "merged", now, 900, pr: 55), now, 600), now, null, null,
            ("plan", "claude", "planner", plan, null, null, Plan(), "ended", 890),
            ("work", "claude", "worker", work, null, null, Work(), "ended", 800),
            ("r1-review", "reviewer", "reviewer", review, 1, "review", Lang.L("р1 · ревью", "r1 · review"), "ended", 700));

        var reviewItem = (JsonObject)done["session_steps"]!["items"]![2]!;
        reviewItem["sid"] = ReviewerChatSid;
        reviewItem["chat"] = true;

        var login = ConsoleTask(Task("login-rate-limit", "Лимит попыток входа", "needs_human", now, 260, pr: 57), now, null, null,
            ("plan", "claude", "planner", plan, null, null, Plan(), "ended", 258),
            ("work", "claude", "worker", work, null, null, Work(), "ended", 200),
            ("r1-review", "reviewer", "reviewer", review, 1, "review", Lang.L("р1 · ревью", "r1 · review"), "ended", 150),
            ("r1-fix", "claude", "worker", review, 1, "fix", Lang.L("р1 · правки", "r1 · fixes"), "failed", 120));
        login["needs"] = Lang.L("CI падает на test_cart_totals — тест не из этой задачи.", "CI fails on test_cart_totals — a test outside this task.");
        login["rounds"] = 1;

        var refund = Task("refund-webhook", "Вебхук возвратов", "new", now, 10);
        refund["depends_on"] = new JsonArray("login-rate-limit");
        refund["waits_for"] = new JsonArray("login-rate-limit");

        var goal = ConsoleTask(Task(GoalId, "Дашборд воронки продаж: от визита до оплаты", "goal_working", now, 1600), now, "planner", "working",
            ("round1", "claude", "planner", plan, null, null, Plan(), "ended", 1500),
            ("round2", "claude", "planner", plan, null, null, Plan() + " 2", "working", 6));
        goal["kind"] = "goal";
        goal["goal_info"] = new JsonObject
        {
            ["round"] = 2,
            ["max"] = 10,
            ["tasks"] = 3,
            ["finished"] = 3,
            ["text"] = Lang.L("круг 2 закончен — сессия цели решает, что дальше", "round 2 is over — the goal session decides what is next"),
            ["log"] = new JsonArray(GoalLog(1, "Собрать события воронки в витрину.", "funnel-events", "funnel-mart", "funnel-tests")),
        };

        // the worker runs in the holder (opencode): its console is the chat, it waits for the answer to its question
        var suggest = ConsoleTask(Task(ChatTask, "Подсказки в поиске товаров", "in_progress", now, 35), now, "worker", "waiting",
            ("plan", "claude", "planner", plan, null, null, Plan(), "ended", 34),
            ("work", "claude", "worker", work, null, null, Work(), "waiting", 12));
        var chatItem = (JsonObject)suggest["session_steps"]!["items"]![1]!;
        chatItem["sid"] = ChatSid;
        chatItem["chat"] = true;
        var chatRow = (JsonObject)suggest["sessions"]![1]!;
        chatRow["id"] = ChatSid;
        chatRow["chat"] = true;
        chatRow["model"] = "deepseek-v4 · opencode";
        suggest["session"]!["id"] = ChatSid;
        suggest["needs"] = Lang.L("вопрос исполнителя: как сортировать подсказки?", "the worker asks: how to sort the suggestions?");

        return [cache, push, dark, suggest, csv, pagination, done, login, refund, goal];
    }

    // a task with its session steps (key, kind, role, step, round, half, label, state, minutes ago), the sessions of the
    // viewer and, for a live role, its current session (the last item)
    private static JsonObject ConsoleTask(JsonObject t, DateTimeOffset now, string? role, string? state,
        params (string Key, string Kind, string Role, int Step, int? Round, string? Half, string Label, string State, int Ago)[] steps)
    {
        var id = JsonRead.Str(t["id"]);
        var items = new JsonArray();
        var sessions = new JsonArray();
        var n = 0;
        foreach (var s in steps)
        {
            var sid = $"c-{id}-{s.Key}";
            items.Add(new JsonObject
            {
                ["key"] = s.Key,
                ["kind"] = s.Kind,
                ["sid"] = sid,
                ["role"] = s.Role,
                ["step"] = s.Step,
                ["round"] = s.Round,
                ["half"] = s.Half,
                ["label"] = s.Label,
                ["started_at"] = Ago(now, s.Ago),
                ["state"] = s.State,
            });
            var session = new JsonObject
            {
                ["id"] = sid,
                ["role"] = s.Role,
                ["n"] = ++n,
                ["started_at"] = Ago(now, s.Ago),
                ["state"] = s.State == "working" ? "working" : "ended",
                ["model"] = s.Kind == "reviewer" ? "deepseek-v4 · opencode" : "claude-sonnet-5-5",
            };
            if (s.Kind != "reviewer")
            {
                // the meta row of the console (the mockup's samples): api-pagination-fix shows the finished session of the
                // past console (23%, $0.89 · 211k, as its board row); elsewhere the last Claude session is the live one
                var pagination = id == "api-pagination-fix";
                var live = s.Key == steps.Last(x => x.Kind != "reviewer").Key;
                session["context"] = pagination ? 23 : live ? 41 : 18;
                session["cost"] = pagination || live ? 0.89 : 0.09;
                session["tokens"] = pagination || live ? 211_000 : 48_000;
            }

            sessions.Add(session);
        }

        t["session_steps"] = new JsonObject { ["items"] = items, ["rounds"] = new JsonArray() };
        t["sessions"] = sessions;
        if (role is not null && steps.Length > 0)
        {
            t["session"] = new JsonObject
            {
                ["role"] = role,
                ["id"] = $"c-{id}-{steps[^1].Key}",
                ["state"] = state == "idle" ? "idle" : state == "waiting" ? "waiting" : "working",
                ["waiting"] = state == "waiting",
            };
            t["active_at"] = Ago(now, 1);
        }

        return t;
    }

    // the finished sessions of a merged task: planner, worker, two review rounds (the first with fixes, the second approves)
    private static void PastSessions(JsonObject t, DateTimeOffset now, int mergedAgo)
    {
        var plan = TaskStates.Station["planning"];
        var work = TaskStates.Station["in_progress"];
        var review = TaskStates.Station["in_review"];
        ConsoleTask(t, now, null, null,
            ("plan", "claude", "planner", plan, null, null, Lang.L("План", "Plan"), "ended", mergedAgo + 200),
            ("work", "claude", "worker", work, null, null, Lang.L("Реализация", "Implementation"), "ended", mergedAgo + 170),
            ("r1-review", "reviewer", "reviewer", review, 1, "review", Lang.L("р1 · ревью", "r1 · review"), "ended", mergedAgo + 60),
            ("r1-fix", "claude", "worker", review, 1, "fix", Lang.L("р1 · правки", "r1 · fixes"), "ended", mergedAgo + 45),
            ("r2-review", "reviewer", "reviewer", review, 2, "review", Lang.L("р2 · ревью", "r2 · review"), "ended", mergedAgo + 25));
        var steps = (JsonObject)t["session_steps"]!;
        steps["rounds"] = new JsonArray(
            new JsonObject
            {
                ["n"] = 1,
                ["review"] = new JsonObject { ["key"] = "r1-review", ["state"] = "done" },
                ["fix"] = new JsonObject { ["key"] = "r1-fix", ["state"] = "done" },
                ["approved"] = false,
            },
            new JsonObject
            {
                ["n"] = 2,
                ["review"] = new JsonObject { ["key"] = "r2-review", ["state"] = "done" },
                ["fix"] = null,
                ["approved"] = true,
            });
    }

    private static JsonObject Opened(string? terminal, string kind, string? sid) => new()
    {
        ["ok"] = true,
        ["terminal"] = terminal,
        ["kind"] = kind,
        ["sid"] = sid,
    };

    // ---------- the parts ----------

    private static JsonObject Project(string name, string baseBranch, int concurrency, DateTimeOffset now, JsonArray tasks, JsonObject? baseCi = null,
        string? cd = null, JsonArray? folders = null, JsonArray? manual = null)
    {
        var p = new JsonObject
        {
            ["key"] = name,
            ["name"] = name,
            ["root"] = $"~/projects/{name}",
            ["sessions_loading"] = false,
            ["version"] = BuildInfo.Version,
            ["lang"] = Lang.Current,
            ["repo"] = name,
            ["repo_url"] = $"https://github.com/example/{name}",
            ["base"] = baseBranch,
        };
        if (baseCi is not null)
        {
            p["base_ci"] = baseCi;
        }

        if (manual is not null)
        {
            p["manual_workflows"] = manual;
        }

        p["cd"] = cd;
        p["paused"] = null;
        p["review_hold"] = null;
        p["review_lock"] = false;
        p["concurrency"] = concurrency;
        p["can_design"] = name != "shop-api"; // a server without an interface has no preview
        p["monitor_pid"] = 4242;
        p["tick_error"] = null;
        p["usage"] = new JsonObject();
        p["cost"] = 0;
        p["unpriced"] = new JsonArray();
        p["coordinator"] = null;
        p["tasks"] = tasks;
        p["events"] = Events(now, tasks);
        p["now"] = Time.Iso(now);
        p["stats"] = null;
        if (folders is not null)
        {
            p["folders"] = folders;
        }

        return p;
    }

    // one attached folder as /api/state has it (a missing folder has no file count and no time)
    private static JsonObject AttachedFolder(DateTimeOffset now, string path, string label, string description, string access, bool missing = false, int files = 0, int minutesAgo = 0)
    {
        return new JsonObject
        {
            ["path"] = path,
            ["label"] = label,
            ["description"] = description,
            ["access"] = access,
            ["roles"] = new JsonArray("planner", "worker", "reviewer"),
            ["status"] = missing ? "missing" : "ok",
            ["files"] = files,
            ["files_capped"] = false,
            ["modified"] = missing ? null : Ago(now, minutesAgo),
        };
    }

    // the last events of a project, the newest first: one per task
    private static JsonArray Events(DateTimeOffset now, JsonArray tasks)
    {
        var events = new JsonArray();
        foreach (var t in tasks.OfType<JsonObject>())
        {
            events.Add(new JsonObject
            {
                ["at"] = t["state_at"]?.DeepClone(),
                ["kind"] = "state",
                ["task"] = t["id"]?.DeepClone(),
                ["text"] = $"{JsonRead.Str(t["id"])}: {JsonRead.Str(t["label"])}",
            });
        }

        // older events (yesterday and before), so that the panel groups the list by day and every colour shows up
        var first = tasks.OfType<JsonObject>().Select(t => JsonRead.Str(t["id"])).FirstOrDefault();
        // anchored to the local calendar (the panel groups by the local day), and varied per project by the task id
        if (first is not null)
        {
            var local = now.ToLocalTime();
            var midnight = new DateTimeOffset(local.Date, local.Offset);
            var v = first.Length % 3;
            var yesterday = new[]
            {
                ("needs_human", 15, $"{first}: a human is needed — CI fails on a test from another task"),
                ("plan_ready", 11, $"{first}: the plan is ready for discussion"),
                ("needs_input", 13, $"{first}: the planner waits for your answer"),
            }[v];
            var older = new[]
            {
                ("error", 9, "tick failed: timeout 60 s"),
                ("after_merge_failed", 16, $"{first}: after_merge failed — npm run build (exit 1)"),
                ("merged", 10, $"{first}: merged into the base branch"),
            }[v];
            // the offset of `now`, so that the string sort by `at` stays the time order
            events.Add(new JsonObject { ["at"] = Time.Iso(midnight.AddDays(-1).AddHours(yesterday.Item2).ToOffset(now.Offset)), ["kind"] = yesterday.Item1, ["task"] = null, ["text"] = yesterday.Item3 });
            events.Add(new JsonObject { ["at"] = Time.Iso(midnight.AddDays(-3).AddHours(older.Item2).ToOffset(now.Offset)), ["kind"] = older.Item1, ["task"] = null, ["text"] = older.Item3 });
        }

        return new JsonArray([.. events.OrderByDescending(e => JsonRead.Str(e!["at"]), StringComparer.Ordinal).Select(e => e!.DeepClone())]);
    }

    // a task row with every key of ViewState.TaskRow; the scenario fills what differs
    private static JsonObject Task(string id, string title, string state, DateTimeOffset now, int ageMinutes, int? pr = null, bool interactive = false)
    {
        // ViewState.BoardPosition: a finished task stands on the last step (Done); no after-merge script is pending here
        var stage = TaskStates.Finished.Contains(state) ? TaskStates.Station["done"] : TaskStates.Station.GetValueOrDefault(state, 0);
        var at = Ago(now, Math.Max(1, ageMinutes / 3));
        return new JsonObject
        {
            ["id"] = id,
            ["title"] = title,
            ["state"] = state,
            ["label"] = TaskStates.StageLabel.GetValueOrDefault(state, state),
            ["kind"] = "task",
            ["interactive"] = interactive,
            ["answer"] = null,
            ["stage"] = stage,
            ["skipped"] = new JsonArray(),
            ["complexity"] = "complex",
            ["pr"] = pr,
            ["pr_state"] = pr is null ? null : state == "merged" ? "merged" : "open",
            ["pr_url"] = pr is null ? null : $"https://github.com/example/demo/pull/{pr}",
            ["rounds"] = 0,
            ["max_rounds"] = 5,
            ["allowed_paths"] = new JsonArray(),
            ["tokens"] = 0,
            ["cycles"] = new JsonObject(),
            ["steps"] = Steps(stage, ageMinutes),
            ["usage"] = new JsonObject(),
            ["cost"] = 0,
            ["session"] = null,
            ["sessions"] = new JsonArray(),
            ["session_steps"] = new JsonObject { ["items"] = new JsonArray(), ["rounds"] = new JsonArray() },
            ["session_now"] = null,
            ["pending"] = new JsonArray(),
            ["needs"] = null,
            ["action"] = null,
            // the task's hold object {at, reason?} when held, else null (as ViewState.TaskRow)
            ["hold"] = null,
            ["limit_hold"] = null,
            ["activity"] = null,
            ["waits_for"] = new JsonArray(),
            ["serve"] = new JsonArray(),
            ["ci"] = null,
            ["ci_checks"] = null,
            ["step_scripts"] = new JsonArray(),
            ["scripts_pending"] = false,
            ["models"] = new JsonObject(),
            ["reviewer_session"] = null,
            ["depends_on"] = new JsonArray(),
            ["state_at"] = at,
            ["split_of"] = null,
            ["split_into"] = new JsonArray(),
            ["goal"] = null,
            ["goal_round"] = null,
            ["goal_info"] = null,
            ["created_at"] = Ago(now, ageMinutes),
            ["updated_at"] = at,
            ["active_at"] = at,
            ["open_url"] = null,
            ["launching"] = false,
            ["review_lock"] = false,
            ["amendments"] = 0,
            ["amend_pending"] = 0,
            ["wants_paths"] = new JsonArray(),
            ["questions"] = new JsonArray(),
            ["asks_paths"] = false,
        };
    }

    // the goal task: its round, how many of its tasks finished, what the goal session decided in each round
    private static JsonObject Goal(DateTimeOffset now, string state, int round, int tasks, int finished, JsonArray log, int max = 10)
    {
        var goal = Task(GoalId, "Дашборд воронки продаж: от визита до оплаты", state, now, 1600);
        goal["kind"] = "goal";
        goal["goal_info"] = new JsonObject
        {
            ["state"] = null,
            ["round"] = round,
            ["max"] = max,
            ["tasks"] = tasks,
            ["finished"] = finished,
            ["text"] = state switch
            {
                "goal_waiting" => Lang.L($"круг {round} из 10: идут задачи круга", $"round {round} of 10: the round's tasks run"),
                "done" => Lang.L($"цель достигнута за {round} круга", $"the goal is reached in {round} rounds"),
                _ => Lang.L($"круг {round} закончен — сессия цели решает, что дальше", $"round {round} is over — the goal session decides what is next"),
            },
            ["log"] = log,
        };
        goal["session"] = Session("goal", state == "goal_working" ? "working" : "idle", waiting: false);
        return goal;
    }

    private static JsonObject GoalLog(int round, string summary, params string[] tasks) => new()
    {
        ["round"] = round,
        ["summary"] = summary,
        ["tasks"] = new JsonArray([.. tasks.Select(t => (JsonNode?)t)]),
    };

    // goal_info.state and, per round of the log, when it was reported and its tasks by their state now (as ViewState.GoalView)
    private static void GoalRounds(DateTimeOffset now, JsonObject goal, JsonArray tasks, string state)
    {
        var info = (JsonObject)goal["goal_info"]!;
        info["state"] = state;
        var rows = tasks.OfType<JsonObject>().ToList();
        var minutes = 1500;
        foreach (var e in ((JsonArray)info["log"]!).OfType<JsonObject>())
        {
            var round = JsonRead.Int(e["round"]);
            var of = rows.Where(t => JsonRead.Int(t["goal_round"]) == round).Select(t => JsonRead.Str(t["state"])).ToList();
            var merged = of.Count(s => s is "merged" or "done");
            var human = of.Count(s => s == "needs_human");
            var running = of.Count(s => !TaskStates.Terminal.Contains(s) && s != "needs_human");
            e["at"] = Ago(now, minutes);
            e["total"] = of.Count;
            e["merged"] = merged;
            e["running"] = running;
            e["human"] = human;
            e["dropped"] = of.Count - merged - running - human;
            minutes -= 500;
        }
    }

    private static JsonObject RoundTask(JsonObject t, int round)
    {
        t["goal"] = GoalId;
        t["goal_round"] = round;
        return t;
    }

    // what the task spent, as in the design: its tokens and their price, and a usage keyed by model as
    // ViewState.TaskRow gives it (Prices.Priced: the token parts and the price of each model)
    private static JsonObject Spent(JsonObject t, long tokens, double cost)
    {
        t["tokens"] = tokens;
        t["cost"] = cost;
        var write = tokens - (tokens / 5) - (tokens / 4);
        t["usage"] = new JsonObject
        {
            ["claude-sonnet-5-5"] = new JsonObject
            {
                ["input"] = tokens / 5,
                ["output"] = tokens / 4,
                ["cache_read"] = tokens * 12,
                ["cache_write"] = write,
                ["cache_write_1h"] = write,
                ["cost"] = cost,
            },
        };
        return t;
    }

    private static JsonObject Merged(JsonObject t, DateTimeOffset now, int minutesAgo)
    {
        t["state_at"] = Ago(now, minutesAgo);
        t["updated_at"] = Ago(now, minutesAgo);
        t["rounds"] = 1;
        return t;
    }

    private static JsonObject Running(JsonObject t, DateTimeOffset now, string? activity)
    {
        t["activity"] = activity;
        t["session"] = Session("worker", "working", waiting: false);
        t["session_now"] = new JsonObject { ["role"] = "worker", ["label"] = Lang.L("Реализация", "In progress") };
        t["active_at"] = Ago(now, 1);
        return t;
    }

    private static JsonObject Planning(JsonObject t, DateTimeOffset now)
    {
        t["session"] = Session("planner", "working", waiting: false);
        t["session_now"] = new JsonObject { ["role"] = "planner", ["label"] = Lang.L("План", "Plan") };
        t["active_at"] = Ago(now, 2);
        return t;
    }

    private static JsonObject Session(string role, string state, bool waiting) => new()
    {
        ["role"] = role,
        ["id"] = $"demo-{role}",
        ["state"] = state,
        ["waiting"] = waiting,
    };

    // the minutes on each passed step up to the current one
    private static JsonArray Steps(int stage, int ageMinutes)
    {
        var steps = new JsonArray();
        var each = Math.Max(1, ageMinutes / (stage + 1));
        for (var i = 0; i <= stage; i++)
        {
            steps.Add(new JsonObject
            {
                ["step"] = i,
                ["minutes"] = (double)each,
                ["human_minutes"] = 0.0,
                ["cycles"] = new JsonObject(),
            });
        }

        return steps;
    }

    // the review bricks: every round reviewed and fixed, the last one in review (or approved)
    private static JsonObject ReviewSteps(DateTimeOffset now, int rounds, bool approved)
    {
        var items = new JsonArray();
        var list = new JsonArray();
        for (var n = 1; n <= rounds; n++)
        {
            var lastRound = n == rounds;
            var reviewKey = $"r{n}-review";
            var fixKey = $"r{n}-fix";
            items.Add(StepItem(reviewKey, "reviewer", n, "review", Lang.L($"р{n} · ревью", $"r{n} · review"), lastRound && !approved ? "working" : "ended", now));
            JsonObject? fix = null;
            if (!lastRound)
            {
                items.Add(StepItem(fixKey, "claude", n, "fix", Lang.L($"р{n} · правки", $"r{n} · fixes"), "ended", now));
                fix = new JsonObject { ["key"] = fixKey, ["state"] = "done" };
            }

            list.Add(new JsonObject
            {
                ["n"] = n,
                ["review"] = new JsonObject { ["key"] = reviewKey, ["state"] = lastRound && !approved ? "run" : "done" },
                ["fix"] = fix,
                ["approved"] = lastRound && approved,
            });
        }

        return new JsonObject { ["items"] = items, ["rounds"] = list };
    }

    private static JsonObject StepItem(string key, string kind, int round, string half, string label, string state, DateTimeOffset now) => new()
    {
        ["key"] = key,
        ["kind"] = kind,
        ["sid"] = $"demo-{key}",
        ["role"] = kind == "reviewer" ? "reviewer" : "worker",
        ["step"] = 5,
        ["round"] = round,
        ["half"] = half,
        ["label"] = label,
        ["started_at"] = Ago(now, 20 * (3 - Math.Min(round, 2))),
        ["state"] = state,
    };

    // the checks of a PR: jobs with a GitHub status each
    private static JsonObject Checks(DateTimeOffset now, int pr, params (string Name, string Status)[] jobs) => new()
    {
        ["sha"] = $"{pr:x4}a1b2c3d4e5",
        ["started_at"] = Ago(now, 12),
        ["url"] = $"https://github.com/example/demo/pull/{pr}/checks",
        ["jobs"] = new JsonArray([.. jobs.Select(j => (JsonNode?)new JsonObject
        {
            ["status"] = j.Status,
            ["name"] = j.Name,
            ["workflow"] = "CI",
            ["event"] = "pull_request",
            ["note"] = null,
            ["started_at"] = Ago(now, 12),
            ["completed_at"] = j.Status == "in_progress" ? null : Ago(now, 6),
            ["run_id"] = 1000 + pr,
            ["url"] = $"https://github.com/example/demo/actions/runs/{1000 + pr}",
        })]),
    };

    // the build of the base branch: ok, fail or run, by workflow
    private static JsonObject BaseCi(DateTimeOffset now, string branch, string state, params (string Name, string State)[] workflows) => new()
    {
        ["state"] = state,
        ["branch"] = branch,
        ["sha"] = "9f8e7d6c5b4a",
        ["checked_at"] = Ago(now, 3),
        ["url"] = $"https://github.com/example/demo/actions?query=branch%3A{branch}",
        ["workflows"] = new JsonArray([.. workflows.Select(w => (JsonNode?)new JsonObject
        {
            ["name"] = w.Name,
            ["state"] = w.State,
            ["at"] = Ago(now, 8),
            ["url"] = null,
        })]),
    };

    // a day of the charts: numbers that vary from day to day but are the same on every request; share — one project's part
    private static JsonObject DailyRow(DateTime date, int daysAgo, double share, bool fresh)
    {
        var k = ((daysAgo * 7) + 3) % 11;
        int Part(int v) => (int)Math.Round(v * share);
        long PartL(long v) => (long)Math.Round(v * share);
        double Money(double v) => Math.Round(v * share, 4);
        var created = Part(2 + (k % 5));
        var finished = Part(1 + ((k + 2) % 5));
        JsonObject Roles(double planner, double designer, double worker, double reviewer, double coordinator) => new()
        {
            ["planner"] = planner,
            ["designer"] = designer,
            ["worker"] = worker,
            ["reviewer"] = reviewer,
            ["coordinator"] = coordinator,
        };
        JsonObject Cache(long input, long read, long write) => new() { ["input"] = PartL(input), ["cache_read"] = PartL(read), ["cache_write"] = PartL(write) };
        var cost = Roles(Money(0.4 + (k * 0.05)), Money(k * 0.03), Money(1.2 + (k * 0.15)), Money(0.3 + (k * 0.04)), Money(0.1));
        var tokens = Roles(PartL(40_000 + (k * 3_000)), PartL(k * 4_000), PartL(160_000 + (k * 12_000)), PartL(30_000 + (k * 2_500)), PartL(8_000));
        // the same numbers by model: a fifth of the worker is its subagents on a smaller one
        var models = new JsonObject();
        foreach (var role in cost.Select(p => p.Key))
        {
            var (n, c) = ((long)(double)tokens[role]!, (double)cost[role]!);
            if (n == 0 && c == 0)
            {
                continue;
            }

            var byModel = new JsonObject();
            var (part, partCost) = role == "worker" ? (n / 5, Math.Round(c / 5, 4)) : (0L, 0.0);
            var main = role switch
            {
                "reviewer" => DemoReviewerModel,
                "coordinator" => DemoSmallModel,
                _ => DemoModel(fresh),
            };
            byModel[main] = new JsonObject { ["tokens"] = n - part, ["cost"] = Math.Round(c - partCost, 4) };
            if (part > 0)
            {
                byModel[DemoSmallModel] = new JsonObject { ["tokens"] = part, ["cost"] = partCost };
            }

            models[role] = byModel;
        }

        return new JsonObject
        {
            ["date"] = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["created"] = created,
            ["finished"] = finished,
            ["cancelled"] = k == 4 && share >= 0.2 ? 1 : 0,
            ["cost"] = cost,
            ["tokens"] = tokens,
            ["finished_tokens"] = new JsonObject
            {
                ["planner"] = DemoTaskTokens(35_000, fresh) * finished,
                ["designer"] = DemoTaskTokens(12_000, fresh) * finished,
                ["worker"] = DemoTaskTokens(140_000, fresh) * finished,
                ["reviewer"] = DemoTaskTokens(25_000, fresh) * finished,
            },
            ["models"] = models,
            ["cache"] = Cache(20_000 + (k * 1_000), 900_000 + (k * 40_000), 60_000),
            ["cache_claude"] = Cache(15_000 + (k * 800), 700_000 + (k * 30_000), 45_000),
            ["cache_reviewer"] = Cache(5_000 + (k * 200), 200_000 + (k * 10_000), 15_000),
            ["lines"] = DemoLines(Part(300 + (k * 60)), Part(80 + (k * 15)), finished),
            ["compactions"] = Roles(Part(k % 3), 0, Part(1 + (k % 5)), Part(k % 2), Part(k % 4 == 0 ? 1 : 0)),
            ["work_minutes"] = Roles(Part(40 + (k * 6)), Part(k * 2), Part(150 + (k * 24)), Part(35 + (k * 5)), Part(20 + (k * 3))),
            ["human_calls"] = Part(k % 4),
        };
    }

    // half of the added lines is code, a quarter tests, a tenth docs, the rest lock files and the like
    private static JsonObject DemoLines(int added, int deleted, int prs) => new()
    {
        ["added"] = added,
        ["deleted"] = deleted,
        ["prs"] = prs,
        ["kinds"] = new JsonObject
        {
            [LineKinds.Code] = added / 2,
            [LineKinds.Tests] = added / 4,
            [LineKinds.Docs] = added / 10,
            [LineKinds.Other] = added - (added / 2) - (added / 4) - (added / 10),
        },
    };

    private const string DemoSmallModel = "claude-sonnet-5-5";

    private const string DemoReviewerModel = "opencode-go/deepseek-v4.1-flash";

    private static string DemoModel(bool fresh) => fresh ? "claude-opus-5-6" : "claude-opus-5-5";

    // the newer model takes fewer tokens for the same task
    private static long DemoTaskTokens(long tokens, bool fresh) => fresh ? tokens * 4 / 5 : tokens;

    // a finished task: what each model used in each role, a little different from task to task
    private static JsonObject DemoFinishedTask(DateTime date, int n, bool fresh)
    {
        JsonObject Use(long tokens, double rate, bool led = true) => new()
        {
            ["output"] = led ? tokens / 5 : 0,
            ["tokens"] = tokens,
            ["all_tokens"] = tokens * 24,
            ["cost"] = Math.Round(tokens * rate / 1_000_000, 4),
        };
        long Tokens(long tokens) => DemoTaskTokens(tokens, fresh) * (9 + (n % 3)) / 10;
        return new JsonObject
        {
            ["at"] = date.AddHours(1).AddMinutes(n).ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'", System.Globalization.CultureInfo.InvariantCulture),
            ["models"] = new JsonObject
            {
                ["planner"] = new JsonObject { [DemoModel(fresh)] = Use(Tokens(35_000), 14) },
                ["designer"] = new JsonObject { [DemoModel(fresh)] = Use(Tokens(12_000), 14) },
                ["worker"] = new JsonObject
                {
                    [DemoModel(fresh)] = Use(Tokens(112_000), 14),
                    [DemoSmallModel] = Use(Tokens(28_000), 8, led: false),
                },
                ["reviewer"] = new JsonObject { [DemoReviewerModel] = Use(Tokens(25_000), 0.3) },
            },
        };
    }

    // the part of the whole flow a demo project has: the charts of one project are its share of all
    private static double DemoShare(string key) => key switch
    {
        "shop-api" => 0.31,
        "mobile-app" => 0.24,
        "billing-worker" => 0.17,
        "analytics" => 0.14,
        "docs-site" => 0.06,
        "infra" => 0.05,
        "design-tokens" => 0.03,
        _ => 0.1,
    };

    // p.stats of the board projects (the shape of Stats.Build): tasks of the last 30 days, the reasons they needed a person,
    // the review rounds, the lead time, the time by stage and the cost
    private static JsonArray WithStats(JsonArray projects)
    {
        foreach (var p in projects.OfType<JsonObject>())
        {
            p["stats"] = JsonRead.Str(p["key"]) switch
            {
                "shop-api" => StatsOf(38, 31, 3, 4, 14, [("asks", 7), ("ci", 5), ("paths", 4), ("silent", 3)], 1.9, 9.4, 26, 14.2, 512),
                "mobile-app" => StatsOf(27, 22, 2, 3, 8, [("asks", 5), ("denied", 3), ("rounds", 2)], 1.6, 11.2, 31, 16.8, 437),
                "billing-worker" => StatsOf(19, 15, 1, 3, 5, [("ci", 3), ("asks", 2), ("merge", 1)], 1.4, 8.1, 20, 12.4, 236),
                "analytics" => StatsOf(14, 12, 0, 2, 2, [("asks", 2)], 1.2, 6.3, 14, 9.1, 131),
                "docs-site" => StatsOf(7, 6, 0, 1, 1, [("paths", 1)], 1.0, 4.7, 9, 5.3, 38),
                "infra" => StatsOf(5, 4, 1, 0, 1, [("noci", 2)], 1.0, 3.9, 8, 6.0, 29),
                "design-tokens" => StatsOf(3, 3, 0, 0, 0, [], 1.0, 2.2, 4, 3.8, 11),
                _ => null,
            };
        }

        return projects;
    }

    private static JsonObject StatsOf(int tasks, int finished, int cancelled, int active, int asked, (string Code, int N)[] codes,
        double rounds, double leadMedian, double leadP90, double costMedian, double costTotal)
    {
        // hours per task in each stage of Stats.Stages, in its order; waiting for a person grows with the share of such tasks
        (string State, double Hours, int Tasks)[] stages =
        [
            ("planning", 0.35, tasks), ("plan_check", 0.1, tasks), ("plan_review", 0.12, tasks), ("approved", 0.05, tasks),
            ("in_progress", 2.1, finished + active), ("ready", 0.9, finished), ("in_review", 0.6 + (rounds * 0.55), finished),
            ("needs_human", 1.2 + (asked * 6.0 / tasks), asked), (Stats.MergeStage, 0.3 + (rounds * 0.1), finished - cancelled),
        ];
        var stageRows = new JsonArray();
        foreach (var (state, hours, n) in stages.Where(s => s.Tasks > 0))
        {
            stageRows.Add(new JsonObject
            {
                ["state"] = state,
                ["label"] = Stats.StageLabelOf(state),
                ["tasks"] = n,
                ["median"] = Math.Round(hours, 2),
                ["total"] = Math.Round(hours * n, 1),
            });
        }

        return new JsonObject
        {
            ["days"] = 30,
            ["tasks"] = tasks,
            ["finished"] = finished,
            ["cancelled"] = cancelled,
            ["active"] = active,
            ["human"] = new JsonObject
            {
                ["tasks"] = asked,
                ["times"] = codes.Sum(c => c.N),
                ["codes"] = new JsonArray([.. codes.Select(c => (JsonNode?)new JsonObject
                {
                    ["code"] = c.Code,
                    ["label"] = HumanCodes.Codes[c.Code],
                    ["n"] = c.N,
                })]),
            },
            ["rounds"] = new JsonObject { ["by_round"] = new JsonObject(), ["reviewed"] = finished, ["average"] = rounds },
            ["hours"] = new JsonObject { ["median"] = leadMedian, ["p90"] = leadP90, ["tasks"] = finished },
            ["stages"] = stageRows,
            ["cost"] = new JsonObject { ["total"] = costTotal, ["median"] = costMedian, ["tasks"] = finished },
            ["cycles"] = new JsonArray(),
        };
    }

    private static string Ago(DateTimeOffset now, int minutes) => Time.Iso(now.AddMinutes(-minutes));
}
