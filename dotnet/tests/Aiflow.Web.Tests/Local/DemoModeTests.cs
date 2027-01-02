using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Server.Panel.Demo;
using Aiflow.Server.Tests.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aiflow.Server.Tests.Local;

[Collection(LocalCollection.Name)]
public sealed class DemoModeTests() : LocalCase("ru")
{
    [Fact]
    public async Task Without_demo_the_panel_sets_no_cookie_and_shows_the_real_projects()
    {
        var target = new FakeTarget();
        await using var host = await LocalHost.StartAsync(new FakeSource("real"), target);

        var page = await host.GetAsync("/?demo=goal");
        var state = await host.GetAsync("/api/state");
        var action = await host.ActionAsync("""{"action":"pause","project":"real"}""");

        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.False(page.Response.Headers.Contains("Set-Cookie"));
        Assert.Equal(["real"], state.Json.GetProperty("projects").EnumerateArray().Select(p => p.GetProperty("key").GetString()));
        Assert.Equal(HttpStatusCode.OK, action.Status);
        Assert.Single(target.Bodies);
    }

    [Fact]
    public async Task App_plugins_have_the_answers_that_the_settings_read()
    {
        await using var host = await DemoHost.StartAsync("board");

        var state = (await host.GetAsync("/api/state")).Json.GetProperty("app_plugins").EnumerateArray().Select(p => p.GetProperty("id").GetString());
        foreach (var action in new[] { "get_app_plugins", "enable_app_plugin", "install_app_plugin" })
        {
            var list = (await host.SendAsync(HttpMethod.Post, "/api/action", $$"""{"action":"{{action}}"}""")).Json;
            Assert.Equal(state, list.GetProperty("plugins").EnumerateArray().Select(p => p.GetProperty("id").GetString()));
            Assert.Equal(1, list.GetProperty("sources").GetArrayLength());
        }

        var package = (await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"prepare_app_plugin","id":"time-report"}""")).Json.GetProperty("package");
        Assert.Equal("time-report", package.GetProperty("id").GetString());
    }

    [Fact]
    public async Task Board_has_tasks_in_every_main_state_and_a_running_goal()
    {
        await using var host = await DemoHost.StartAsync("board");

        var state = (await host.GetAsync("/api/state")).Json;

        Assert.True(state.GetProperty("service").GetBoolean());
        // the limits in the shape of the service: {warn_percent, providers}
        var limits = state.GetProperty("limits");
        Assert.Equal(90, limits.GetProperty("warn_percent").GetInt32());
        var providers = limits.GetProperty("providers").EnumerateArray().ToList();
        Assert.Equal(["claude", "opencode", "codex", "antigravity", "antigravity_3p"], providers.Select(p => p.GetProperty("id").GetString()));
        Assert.All(providers, p =>
        {
            foreach (var key in new[] { "name", "plan", "source", "status", "reason", "note", "fetched_at", "state", "windows" })
            {
                Assert.True(p.TryGetProperty(key, out _), key);
            }
        });
        Assert.Equal(["claude_code", "opencode_api", "codex_app_server", "antigravity_cli", "antigravity_cli"],
            providers.Select(p => p.GetProperty("source").GetString()));
        var projects = state.GetProperty("projects").EnumerateArray().ToList();
        Assert.InRange(projects.Count, 3, 10);
        var tasks = projects.SelectMany(p => p.GetProperty("tasks").EnumerateArray()).ToList();
        var states = tasks.Select(t => t.GetProperty("state").GetString()).ToHashSet();
        foreach (var s in new[] { "new", "planning", "plan_review", "in_progress", "ready", "in_review", "merged", "needs_human", "cancelled", "goal_waiting" })
        {
            Assert.Contains(s, states);
        }

        // only real states, every task with the keys of a task row
        Assert.All(states, s => Assert.True(TaskStates.Station.ContainsKey(s!) || TaskStates.SideStates.Contains(s!), s));
        Assert.All(tasks, t =>
        {
            foreach (var key in new[] { "id", "title", "state", "label", "stage", "skipped", "steps", "usage", "session_steps", "waits_for", "step_scripts", "ci" })
            {
                Assert.True(t.TryGetProperty(key, out _), key);
            }

            Assert.Equal(JsonValueKind.Object, t.GetProperty("usage").ValueKind);
        });
        Assert.Contains(tasks, t => t.GetProperty("needs").ValueKind == JsonValueKind.String);
        Assert.Contains(tasks, t => t.GetProperty("hold").ValueKind == JsonValueKind.Object && t.GetProperty("hold").TryGetProperty("at", out _));
        // a finished task stands on the Done step, as on a live board
        Assert.All(tasks.Where(t => t.GetProperty("state").GetString() == "merged"),
            t => Assert.Equal(TaskStates.Station["done"], t.GetProperty("stage").GetInt32()));
        Assert.Contains(tasks, t => t.GetProperty("rounds").GetInt32() > 0 && t.GetProperty("state").GetString() == "in_review");
        Assert.Contains(tasks, t => t.GetProperty("ci_checks").ValueKind == JsonValueKind.Object);
        Assert.Contains(projects, p => p.GetProperty("paused").ValueKind == JsonValueKind.Object);
        var ci = projects.Where(p => p.TryGetProperty("base_ci", out _)).Select(p => p.GetProperty("base_ci").GetProperty("state").GetString()).ToList();
        Assert.Contains("ok", ci);
        Assert.Contains("fail", ci);
        var goal = Assert.Single(tasks, t => t.GetProperty("kind").GetString() == "goal");
        Assert.Equal(2, goal.GetProperty("goal_info").GetProperty("round").GetInt32());
        Assert.Contains(tasks, t => t.GetProperty("goal").ValueKind == JsonValueKind.String && t.GetProperty("state").GetString() == "in_progress");
    }

    [Fact]
    public async Task Goal_scenarios_have_rounds_and_a_question()
    {
        await using var host = await DemoHost.StartAsync("goal");

        var goal = Goal((await host.GetAsync("/api/state")).Json);
        var human = Goal((await host.GetAsync("/api/state", cookie: "goalhuman")).Json);

        Assert.True(goal.GetProperty("goal_info").GetProperty("log").GetArrayLength() >= 3);
        Assert.Equal(JsonValueKind.Null, goal.GetProperty("needs").ValueKind);
        Assert.Equal("goal_working", human.GetProperty("state").GetString());
        Assert.Contains("задержкой в сутки", human.GetProperty("needs").GetString(), StringComparison.Ordinal);
        Assert.Equal("waiting", goal.GetProperty("goal_info").GetProperty("state").GetString());
        Assert.Equal("human", human.GetProperty("goal_info").GetProperty("state").GetString());
        var round = goal.GetProperty("goal_info").GetProperty("log")[0];
        Assert.Equal((3, 3), (round.GetProperty("total").GetInt32(), round.GetProperty("merged").GetInt32()));

        // the merged tasks of the past rounds keep their sessions for the All steps window
        var past = (await host.GetAsync("/api/state")).Json.GetProperty("projects").EnumerateArray()
            .SelectMany(p => p.GetProperty("tasks").EnumerateArray())
            .Where(t => t.GetProperty("state").GetString() == "merged" && t.TryGetProperty("goal", out var g) && g.ValueKind == JsonValueKind.String)
            .ToList();
        Assert.NotEmpty(past);
        foreach (var t in past)
        {
            var steps = t.GetProperty("session_steps");
            Assert.NotEmpty(t.GetProperty("sessions").EnumerateArray());
            Assert.Contains(steps.GetProperty("items").EnumerateArray(), i => i.GetProperty("kind").GetString() == "reviewer");
            Assert.NotEmpty(steps.GetProperty("rounds").EnumerateArray());
        }

        var outOf = Goal((await host.GetAsync("/api/state", cookie: "goalout")).Json);
        Assert.Equal(("needs_human", "out"), (outOf.GetProperty("state").GetString(),
            outOf.GetProperty("goal_info").GetProperty("state").GetString()));
        Assert.Equal(3, outOf.GetProperty("goal_info").GetProperty("max").GetInt32());

        var deciding = Goal((await host.GetAsync("/api/state", cookie: "goaldeciding")).Json);
        Assert.Equal(("goal_working", "deciding"), (deciding.GetProperty("state").GetString(),
            deciding.GetProperty("goal_info").GetProperty("state").GetString()));
        var reached = Goal((await host.GetAsync("/api/state", cookie: "goalreached")).Json);
        Assert.Equal(("done", "reached"), (reached.GetProperty("state").GetString(),
            reached.GetProperty("goal_info").GetProperty("state").GetString()));
        var last = reached.GetProperty("goal_info").GetProperty("log")[2];
        Assert.Equal((2, 2), (last.GetProperty("total").GetInt32(), last.GetProperty("merged").GetInt32()));
    }

    [Fact]
    public async Task Empty_has_projects_without_tasks_and_noprojects_has_none()
    {
        await using var host = await DemoHost.StartAsync("empty");

        var empty = (await host.GetAsync("/api/state")).Json.GetProperty("projects").EnumerateArray().ToList();
        var none = (await host.GetAsync("/api/state", cookie: "noprojects")).Json.GetProperty("projects");

        Assert.NotEmpty(empty);
        Assert.All(empty, p => Assert.Equal(0, p.GetProperty("tasks").GetArrayLength()));
        Assert.Equal(0, none.GetArrayLength());
    }

    private static string[][] GroupKeys(JsonElement state) => [.. state.GetProperty("project_groups").EnumerateArray()
        .Select(g => g.GetProperty("keys").EnumerateArray().Select(k => k.GetString()!).ToArray())];

    [Fact]
    public async Task Demo_groups_show_a_group_only_where_its_projects_are_and_the_action_changes_them()
    {
        await using var host = await DemoHost.StartAsync("board");

        var board = (await host.GetAsync("/api/state")).Json;
        string[][] both = [["shop-api", "billing-worker"], ["design-tokens", "docs-site", "infra"]];
        Assert.Equal(both, GroupKeys(board));
        // the demo ids are valid ones: normalization keeps both groups
        Assert.Equal(2, ProjectGroups.Normalize(ProjectGroups.ToJson(DemoFixture.DemoGroups())).Count);
        var groups = board.GetProperty("project_groups");
        Assert.Equal("Магазин", groups[0].GetProperty("name").GetString());
        Assert.False(groups[0].GetProperty("collapsed").GetBoolean());
        Assert.Equal("Внутреннее", groups[1].GetProperty("name").GetString());
        Assert.True(groups[1].GetProperty("collapsed").GetBoolean());
        foreach (var name in new[] { "goal", "goalreached" })
        {
            Assert.Equal(both, GroupKeys((await host.GetAsync("/api/state", cookie: name)).Json));
        }

        // «empty» has shop-api and billing-worker but only one project of «Внутреннее»
        Assert.Equal([["shop-api", "billing-worker"]], GroupKeys((await host.GetAsync("/api/state", cookie: "empty")).Json));
        foreach (var name in new[] { "rows", "console", "noprojects" })
        {
            Assert.Empty(GroupKeys((await host.GetAsync("/api/state", cookie: name)).Json));
        }

        var leave = await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"project_groups","op":"leave","key":"billing-worker"}""");
        Assert.Equal(HttpStatusCode.OK, leave.Status);
        Assert.True(leave.Json.GetProperty("ok").GetBoolean());
        Assert.Equal([["design-tokens", "docs-site", "infra"]], GroupKeys((await host.GetAsync("/api/state")).Json));

        var join = await host.SendAsync(HttpMethod.Post, "/api/action",
            """{"action":"project_groups","op":"join","key":"billing-worker","target":"shop-api"}""");
        Assert.Equal(HttpStatusCode.OK, join.Status);
        Assert.Equal([["design-tokens", "docs-site", "infra"], ["shop-api", "billing-worker"]], GroupKeys((await host.GetAsync("/api/state")).Json));

        var bad = await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"project_groups","op":"join","key":"nobody","target":"shop-api"}""");
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
    }

    [Fact]
    public async Task The_query_sets_the_cookie_and_an_unknown_name_falls_back_to_the_command()
    {
        await using var host = await DemoHost.StartAsync("board");

        var page = await host.GetAsync("/?demo=empty");
        var unknown = await host.GetAsync("/?demo=nope");

        Assert.Equal(HttpStatusCode.OK, page.Status);
        var cookie = Assert.Single(page.Response.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith(DemoPanel.Cookie + "=empty", cookie, StringComparison.Ordinal);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(DemoPanel.Cookie + "=board", Assert.Single(unknown.Response.Headers.GetValues("Set-Cookie")), StringComparison.Ordinal);
        var tasks = (await host.GetAsync("/api/state", cookie: "empty")).Json.GetProperty("projects").EnumerateArray()
            .Sum(p => p.GetProperty("tasks").GetArrayLength());
        Assert.Equal(0, tasks);
        var fallback = (await host.GetAsync("/api/state", cookie: "nope")).Json.GetProperty("projects").EnumerateArray()
            .Sum(p => p.GetProperty("tasks").GetArrayLength());
        Assert.True(fallback > 0);
    }

    [Fact]
    public async Task Offline_breaks_the_connection_and_loading_does_not_answer()
    {
        await using var host = await DemoHost.StartAsync("offline");

        await Assert.ThrowsAsync<HttpRequestException>(() => host.GetAsync("/api/state"));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.GetAsync("/api/state", cookie: "loading", ct: cancel.Token));
        // the other routes still answer
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/api/settings")).Status);
    }

    [Fact]
    public async Task Offlinestale_answers_the_board_once_then_breaks_the_connection_until_chosen_again()
    {
        await using var host = await DemoHost.StartAsync("offlinestale");

        var first = await host.GetAsync("/api/state");
        await Assert.ThrowsAsync<HttpRequestException>(() => host.GetAsync("/api/state"));
        await Assert.ThrowsAsync<HttpRequestException>(() => host.GetAsync("/api/state"));
        // choosing the scenario again restarts it
        await host.GetAsync("/?demo=offlinestale");
        var again = await host.GetAsync("/api/state");

        Assert.True(first.Json.GetProperty("projects").GetArrayLength() > 0);
        Assert.True(again.Json.GetProperty("projects").GetArrayLength() > 0);
        Assert.Contains("offlinestale", DemoFixture.Names);
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/api/settings")).Status);
    }

    [Fact]
    public async Task An_action_succeeds_runs_nothing_and_needs_the_token()
    {
        await using var host = await DemoHost.StartAsync("board");

        var action = await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"cancel","project":"shop-api","id":"csv-export"}""");
        var forbidden = await host.SendAsync(HttpMethod.Post, "/api/action", "{}", token: null);
        var delete = await host.SendAsync(HttpMethod.Delete, "/api/terminal/abc", null);

        Assert.Equal(HttpStatusCode.OK, action.Status);
        Assert.True(action.Json.GetProperty("ok").GetBoolean());
        Assert.False(action.Json.GetProperty("queued").GetBoolean());
        Assert.Equal("демо-режим: действие не выполнено", action.Json.GetProperty("notice").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.Status);
        Assert.Equal(HttpStatusCode.NoContent, delete.Status);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Env.AiflowHome));
    }

    [Fact]
    public async Task Panel_log_answers_204_and_creates_no_file()
    {
        await using var host = await DemoHost.StartAsync("board");

        var reply = await host.SendAsync(HttpMethod.Post, "/api/panel-log", """{"lines":[{"ev":"bind"}]}""");

        Assert.Equal(HttpStatusCode.NoContent, reply.Status);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Env.AiflowHome));
    }

    [Fact]
    public async Task Probe_of_the_fixed_demo_folder_answers_not_a_git_repository()
    {
        await using var host = await DemoHost.StartAsync("board");
        var body = JsonSerializer.Serialize(new { action = "probe_project", value = " " + DemoPanel.NoGitFolder + " " });

        var bad = await host.SendAsync(HttpMethod.Post, "/api/action", body);
        var other = await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"probe_project","value":"C:\\work\\webshop"}""");

        Assert.Equal(HttpStatusCode.OK, bad.Status);
        Assert.True(bad.Json.GetProperty("ok").GetBoolean());
        Assert.True(bad.Json.GetProperty("exists").GetBoolean());
        Assert.False(bad.Json.GetProperty("git").GetBoolean());
        Assert.False(bad.Json.GetProperty("registered").GetBoolean());
        Assert.Equal(DemoPanel.NoGitFolder, bad.Json.GetProperty("path").GetString());
        // any other folder gets the generic demo answer, not the not-a-git one
        Assert.False(other.Json.TryGetProperty("git", out _));
        Assert.Equal("демо-режим: действие не выполнено", other.Json.GetProperty("notice").GetString());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Env.AiflowHome));
    }

    [Fact]
    public async Task Machine_settings_and_the_update_check_answer_from_the_fixture()
    {
        await using var host = await DemoHost.StartAsync("noprojects");

        var settings = (await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"get_machine_settings"}""")).Json;
        var check = (await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"check_update"}""")).Json;
        var save = (await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"set_limits_warn_percent","value":95}""")).Json;

        Assert.Equal("panel", settings.GetProperty("session_open").GetString());
        Assert.True(settings.GetProperty("console_keep_tabs").GetBoolean());
        Assert.Equal(90, settings.GetProperty("limits_warn_percent").GetInt32());
        Assert.True(settings.GetProperty("limits_pace_notify").GetBoolean());
        Assert.Equal("pause", settings.GetProperty("limits_on_exhausted").GetString());
        Assert.True(settings.GetProperty("opencode_key_set").GetBoolean());
        Assert.Equal("stable", settings.GetProperty("update_channel").GetString());
        Assert.True(check.GetProperty("update").GetBoolean());
        Assert.Equal("stable", check.GetProperty("channel").GetString());
        Assert.NotEqual(BuildInfo.Version, check.GetProperty("latest").GetString());
        Assert.True(save.GetProperty("ok").GetBoolean());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Env.AiflowHome));
    }

    [Fact]
    public async Task Get_task_review_in_demo_mode_returns_threads_for_chat_task()
    {
        await using var host = await DemoHost.StartAsync("console");

        var found = await host.SendAsync(HttpMethod.Post, "/api/action",
            JsonSerializer.Serialize(new { action = "get_task_review", id = DemoFixture.ChatTask }));
        var empty = await host.SendAsync(HttpMethod.Post, "/api/action",
            """{"action":"get_task_review","id":"other-task"}""");

        Assert.Equal(HttpStatusCode.OK, found.Status);
        Assert.Equal(61, found.Json.GetProperty("pr").GetInt64());
        Assert.Equal(1, found.Json.GetProperty("rounds").GetArrayLength());
        Assert.Equal(1, found.Json.GetProperty("rounds")[0].GetProperty("threads").GetArrayLength());
        Assert.Equal("ok", found.Json.GetProperty("plan_review").GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.OK, empty.Status);
        Assert.Equal(0, empty.Json.GetProperty("rounds").GetArrayLength());
    }

    [Fact]
    public async Task Script_log_needs_the_token_and_the_transcript_route_is_gone()
    {
        await using var host = await DemoHost.StartAsync("board");

        var log = await host.GetAsync("/api/script_log?project=shop-api&id=x");
        var transcript = await host.SendAsync(HttpMethod.Get, "/api/transcript?project=shop-api&id=x", null);

        Assert.Equal(HttpStatusCode.Forbidden, log.Status);
        Assert.Equal(HttpStatusCode.NotFound, transcript.Status);
    }

    [Fact]
    public async Task The_other_routes_answer_with_fixture_data()
    {
        await using var host = await DemoHost.StartAsync("board");

        var settings = (await host.GetAsync("/api/settings?project=shop-api")).Json;
        var daily = (await host.GetAsync("/api/daily")).Json;
        var version = (await host.SendAsync(HttpMethod.Get, "/api/version", null)).Json;
        // how a page that was open over a restarted demo learns of its old token
        var stale = await host.GetAsync("/api/version");
        var tray = (await host.GetAsync("/api/tray")).Json;
        var terminals = await host.SendAsync(HttpMethod.Get, "/api/terminals", null);
        var foreign = await host.GetAsync("/api/state", host: "example.com");

        Assert.Equal(HttpStatusCode.Forbidden, stale.Status);
        Assert.NotEqual(0, settings.GetProperty("models").GetArrayLength());
        Assert.Equal(30, daily.GetProperty("rows").GetArrayLength());
        Assert.Contains(daily.GetProperty("projects").EnumerateArray(),
            p => p.GetProperty("key").GetString() == "shop-api" && p.GetProperty("name").GetString() == "shop-api");
        // a machine with Claude Code and its plugin, whose update can be checked
        Assert.True(version.GetProperty("version").GetProperty("can_update").GetBoolean());
        Assert.Equal("stable", version.GetProperty("version").GetProperty("channel").GetString());
        var harness = Assert.Single(version.GetProperty("version").GetProperty("harnesses").EnumerateArray());
        Assert.True(harness.GetProperty("installed").GetBoolean());
        Assert.True(harness.GetProperty("plugin").GetBoolean());
        Assert.NotEqual(0, tray.GetProperty("waiting").GetArrayLength());
        Assert.Equal(0, terminals.Json.GetProperty("terminals").GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden, foreign.Status);
    }

    [Fact]
    public async Task Board_and_limitsedge_have_every_window_state_and_a_provider_without_data()
    {
        await using var host = await DemoHost.StartAsync("board");

        var board = Providers((await host.GetAsync("/api/state")).Json);
        var edge = Providers((await host.GetAsync("/api/state", cookie: "limitsedge")).Json);

        Assert.Equal(["claude", "opencode", "codex", "antigravity", "antigravity_3p"], board.Select(p => p.GetProperty("id").GetString()));
        var states = board.Concat(edge).SelectMany(p => p.GetProperty("windows").EnumerateArray())
            .Select(w => w.GetProperty("state").GetString()).ToHashSet();
        Assert.Equal(["high", "idle", "no_data", "ok", "out", "pace"], states.Order(StringComparer.Ordinal));
        var claude = edge.Single(p => p.GetProperty("id").GetString() == "claude");
        // as the service does: a provider without data still lists its windows, each one no_data
        Assert.Equal(("no_data", "no_snapshot"), (claude.GetProperty("status").GetString(), claude.GetProperty("reason").GetString()));
        Assert.Equal(["no_data", "no_data"], claude.GetProperty("windows").EnumerateArray().Select(w => w.GetProperty("state").GetString()));
        Assert.Equal(JsonValueKind.Null, claude.GetProperty("state").ValueKind);
        var opencode = edge.Single(p => p.GetProperty("id").GetString() == "opencode");
        Assert.Equal("error", opencode.GetProperty("status").GetString());
        Assert.Equal("no_data", opencode.GetProperty("windows").EnumerateArray().Single(w => w.GetProperty("id").GetString() == "month")
            .GetProperty("state").GetString());
        // a plan of Codex without the 5 hours has no such window; an API key has no limits at all
        Assert.Equal("week", Assert.Single(board.Single(p => p.GetProperty("id").GetString() == "codex")
            .GetProperty("windows").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal("no_limits", edge.Single(p => p.GetProperty("id").GetString() == "codex").GetProperty("reason").GetString());
        Assert.Equal(["five_hour", "week"], board.Single(p => p.GetProperty("id").GetString() == "antigravity")
            .GetProperty("windows").EnumerateArray().Select(w => w.GetProperty("id").GetString()));
        Assert.Equal("idle", board.Single(p => p.GetProperty("id").GetString() == "antigravity_3p")
            .GetProperty("windows").EnumerateArray().Single(w => w.GetProperty("id").GetString() == "five_hour").GetProperty("state").GetString());
        Assert.Equal("no_limits", edge.Single(p => p.GetProperty("id").GetString() == "antigravity").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Usage_answers_by_period_and_project()
    {
        await using var host = await DemoHost.StartAsync("board");

        var week = (await host.GetAsync("/api/usage")).Json;
        var month = (await host.GetAsync("/api/usage?period=month")).Json;
        var all = (await host.GetAsync("/api/usage?period=all")).Json;
        var shop = (await host.GetAsync("/api/usage?period=week&project=shop-api")).Json;
        var empty = (await host.GetAsync("/api/usage", cookie: "empty")).Json;

        Assert.Equal(("week", "month", "all"), (week.GetProperty("period").GetString(), month.GetProperty("period").GetString(),
            all.GetProperty("period").GetString()));
        Assert.Equal(JsonValueKind.String, week.GetProperty("since").ValueKind);
        Assert.Equal(JsonValueKind.Null, all.GetProperty("since").ValueKind);
        double Cost(JsonElement r) => r.GetProperty("totals").GetProperty("cost").GetDouble();
        Assert.True(Cost(week) > 0 && Cost(week) < Cost(month) && Cost(month) < Cost(all));
        var kinds = week.GetProperty("rows").EnumerateArray().SelectMany(r => r.GetProperty("tasks").EnumerateArray())
            .Select(t => t.GetProperty("kind").GetString()).ToHashSet();
        Assert.Equal(["coordinator", "reviewer", "task"], kinds.Order(StringComparer.Ordinal));
        Assert.Equal("shop-api", Assert.Single(shop.GetProperty("rows").EnumerateArray()).GetProperty("project").GetString());
        Assert.True(shop.GetProperty("projects").GetArrayLength() > 1);
        Assert.Equal(0, empty.GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task Console_has_every_session_state_a_blocked_task_and_a_goal()
    {
        await using var host = await DemoHost.StartAsync(DemoFixture.ConsoleName);

        var tasks = (await host.GetAsync("/api/state")).Json.GetProperty("projects").EnumerateArray()
            .SelectMany(p => p.GetProperty("tasks").EnumerateArray()).ToList();

        var states = tasks.SelectMany(t => t.GetProperty("session_steps").GetProperty("items").EnumerateArray())
            .Select(s => s.GetProperty("state").GetString()).ToHashSet();
        Assert.Equal(["ended", "failed", "idle", "waiting", "working"], states.Order(StringComparer.Ordinal));
        Assert.Contains(tasks, t => t.GetProperty("session_steps").GetProperty("items").GetArrayLength() == 0
            && t.GetProperty("waits_for").GetArrayLength() > 0);
        var goal = Assert.Single(tasks, t => t.TryGetProperty("kind", out var k) && k.GetString() == "goal");
        Assert.True(goal.GetProperty("session_steps").GetProperty("items").GetArrayLength() > 1);
    }

    [Fact]
    public async Task Console_open_actions_return_a_terminal_and_list_it()
    {
        await using var host = await DemoHost.StartAsync(DemoFixture.ConsoleName);

        var open = (await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"open_session","project":"shop-api","id":"cache-cart-totals"}""")).Json;
        var home = (await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"open_orchestrator"}""")).Json;
        var none = (await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"open_session","project":"shop-api","id":"refund-webhook"}""")).Json;
        var terminals = (await host.SendAsync(HttpMethod.Get, "/api/terminals", null)).Json.GetProperty("terminals").EnumerateArray().ToList();

        Assert.True(open.GetProperty("ok").GetBoolean());
        Assert.Equal(DemoFixture.ConsoleTerminal("cache-cart-totals", false), open.GetProperty("terminal").GetString());
        Assert.Equal("attach", open.GetProperty("kind").GetString());
        Assert.False(string.IsNullOrEmpty(open.GetProperty("sid").GetString()));
        Assert.Equal(DemoFixture.HomeTerminal, home.GetProperty("terminal").GetString());
        Assert.Equal("none", none.GetProperty("kind").GetString());
        Assert.Equal(
            [DemoFixture.ConsoleTerminal("cache-cart-totals", false), DemoFixture.HomeTerminal],
            terminals.Select(t => t.GetProperty("id").GetString()!).Order(StringComparer.Ordinal));
        Assert.All(terminals, t => Assert.Equal(TerminalInfo.Running, t.GetProperty("state").GetString()));
        // a closed tab leaves the list
        var close = await host.SendAsync(HttpMethod.Delete, "/api/terminal/" + DemoFixture.HomeTerminal, null);
        var left = (await host.SendAsync(HttpMethod.Get, "/api/terminals", null)).Json.GetProperty("terminals").EnumerateArray()
            .Select(t => t.GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.NoContent, close.Status);
        Assert.Equal([DemoFixture.ConsoleTerminal("cache-cart-totals", false)], left);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Env.AiflowHome));
    }

    [Fact]
    public async Task Console_socket_sends_output_and_size()
    {
        await using var host = await DemoHost.StartAsync(DemoFixture.ConsoleName);

        var work = await host.ReadSocketAsync(DemoFixture.ConsoleTerminal("cache-cart-totals", false), frames: 2);

        Assert.Equal(WebSocketMessageType.Binary, work[0].Type);
        Assert.NotEmpty(work[0].Text);
        Assert.Equal(WebSocketMessageType.Text, work[1].Type);
        var size = JsonDocument.Parse(work[1].Text).RootElement;
        Assert.Equal("size", size.GetProperty("type").GetString());
        Assert.True(size.GetProperty("owner").GetBoolean());
    }

    [Fact]
    public async Task Console_holder_session_opens_as_a_chat_with_its_history_and_events()
    {
        await using var host = await DemoHost.StartAsync(DemoFixture.ConsoleName);

        var task = (await host.GetAsync("/api/state")).Json.GetProperty("projects").EnumerateArray()
            .SelectMany(p => p.GetProperty("tasks").EnumerateArray()).Single(t => t.GetProperty("id").GetString() == DemoFixture.ChatTask);
        var open = (await host.SendAsync(HttpMethod.Post, "/api/action", $$"""{"action":"open_session","project":"shop-api","id":"{{DemoFixture.ChatTask}}"}""")).Json;
        var history = await host.SendAsync(HttpMethod.Get, $"/api/session/{DemoFixture.ChatSid}/history", null);
        var forbidden = await host.SendAsync(HttpMethod.Get, $"/api/session/{DemoFixture.ChatSid}/history", null, token: null);
        var unknown = await host.SendAsync(HttpMethod.Get, "/api/session/opencode-00000000/history", null);
        var answer = (await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"session_answer","value":{"sid":"opencode-5e1a2b3c","ask_id":"que_1","reply":["x"]}}""")).Json;

        var item = task.GetProperty("session_steps").GetProperty("items").EnumerateArray().Single(i => i.GetProperty("sid").GetString() == DemoFixture.ChatSid);
        Assert.True(item.GetProperty("chat").GetBoolean());
        Assert.Equal("chat", open.GetProperty("kind").GetString());
        Assert.Equal(DemoFixture.ChatSid, open.GetProperty("sid").GetString());
        Assert.False(open.TryGetProperty("terminal", out _));
        var events = history.Json.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal("waiting", history.Json.GetProperty("status").GetProperty("status").GetString());
        Assert.Contains(events, e => e.GetProperty("kind").GetString() == "ask" && e.GetProperty("questions").GetArrayLength() == 2);
        Assert.Contains(events, e => e.GetProperty("kind").GetString() == "tool" && e.TryGetProperty("diff", out _));
        Assert.Equal(events.Select(e => e.GetProperty("seq").GetInt64()).Order(), events.Select(e => e.GetProperty("seq").GetInt64()));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.Status);
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.True(answer.GetProperty("ok").GetBoolean());

        // what fills the context, and the threshold that the page can change
        var context = Assert.Single(events, e => e.GetProperty("kind").GetString() == "context");
        var usage = events.Last(e => e.GetProperty("kind").GetString() == "usage");
        Assert.Equal(usage.GetProperty("context").GetInt64(), context.GetProperty("used").GetInt64());
        Assert.Equal(context.GetProperty("used").GetInt64(), context.GetProperty("categories").EnumerateArray()
            .Where(c => c.GetProperty("key").GetString() != "autocompact_buffer").Sum(c => c.GetProperty("tokens").GetInt64()));
        Assert.Equal(DemoFixture.ChatWindow, history.Json.GetProperty("status").GetProperty("window").GetInt64());
        await host.SendAsync(HttpMethod.Post, "/api/action", $$$"""{"action":"session_window","value":{"sid":"{{{DemoFixture.ChatSid}}}","tokens":150000}}""");
        var chosen = (await host.SendAsync(HttpMethod.Get, $"/api/session/{DemoFixture.ChatSid}/history", null)).Json.GetProperty("status");
        Assert.Equal((150_000, DemoFixture.ChatWindow), (chosen.GetProperty("window").GetInt64(), chosen.GetProperty("window_default").GetInt64()));

        // the models of its CLI, and the one that the page can change
        var models = (await host.SendAsync(HttpMethod.Post, "/api/action",
            $$$"""{"action":"session_models","value":{"sid":"{{{DemoFixture.ChatSid}}}"}}""")).Json;
        Assert.Contains(models.GetProperty("models").EnumerateArray(), m => m.GetProperty("value").GetString() == chosen.GetProperty("model").GetString());
        Assert.Contains(models.GetProperty("efforts").EnumerateArray(), e => e.GetString() == chosen.GetProperty("effort").GetString());
        await host.SendAsync(HttpMethod.Post, "/api/action",
            $$$"""{"action":"session_model","value":{"sid":"{{{DemoFixture.ChatSid}}}","model":"openai/gpt-5","effort":""}}""");
        chosen = (await host.SendAsync(HttpMethod.Get, $"/api/session/{DemoFixture.ChatSid}/history", null)).Json.GetProperty("status");
        Assert.Equal(("openai/gpt-5", "", "session"),
            (chosen.GetProperty("model").GetString(), chosen.GetProperty("effort").GetString(), chosen.GetProperty("model_source").GetString()));

        // the CLIs that the window offers, each with models; the demo has no session that could take the chat over
        var tools = (await host.SendAsync(HttpMethod.Post, "/api/action",
            $$$"""{"action":"session_tools","value":{"sid":"{{{DemoFixture.ChatSid}}}"}}""")).Json;
        Assert.Equal(tools.GetProperty("tool").GetString(), tools.GetProperty("tools")[0].GetProperty("id").GetString());
        foreach (var id in tools.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("id").GetString()))
        {
            var offered = (await host.SendAsync(HttpMethod.Post, "/api/action",
                $$$"""{"action":"session_models","value":{"sid":"{{{DemoFixture.ChatSid}}}","tool":"{{{id}}}"}}""")).Json;
            Assert.Equal(id, offered.GetProperty("tool").GetString());
            Assert.NotEmpty(offered.GetProperty("models").EnumerateArray());
        }

        var move = (await host.SendAsync(HttpMethod.Post, "/api/action",
            $$$"""{"action":"session_model","value":{"sid":"{{{DemoFixture.ChatSid}}}","tool":"claude","model":"opus","effort":""}}""")).Json;
        Assert.False(move.TryGetProperty("sid", out _));
        Assert.NotEmpty(move.GetProperty("notice").GetString()!);
        chosen = (await host.SendAsync(HttpMethod.Get, $"/api/session/{DemoFixture.ChatSid}/history", null)).Json.GetProperty("status");
        Assert.Equal("openai/gpt-5", chosen.GetProperty("model").GetString());

        // the socket of the page sends the events after the ones it has, then the status
        await using var page = await host.LiveAsync();
        await page.SendAsync($$"""{"type":"chat","sub":1,"sid":"{{DemoFixture.ChatSid}}","after":{{events.Count - 2}}}""");
        var added = await page.NextAsync("events");
        Assert.Equal([events.Count - 1, events.Count], added["events"]!.AsArray().Select(e => (int)e!["seq"]!));
        Assert.Equal("openai/gpt-5", (string?)(await page.NextAsync("session"))["status"]!["model"]);
    }

    [Theory]
    [InlineData("board")]
    [InlineData("empty")]
    public async Task The_socket_of_the_page_gives_the_board_of_the_scenario_of_the_browser(string scenario)
    {
        await using var host = await DemoHost.StartAsync("goal");
        await using var page = await host.LiveAsync(scenario);

        await page.SendAsync("""{"type":"state","visible":true}""");
        var state = (await page.NextAsync("state"))["state"]!;

        var route = (await host.GetAsync("/api/state", cookie: scenario)).Json.GetProperty("projects");
        Assert.Equal(route.EnumerateArray().Select(p => p.GetProperty("key").GetString()), state["projects"]!.AsArray().Select(p => (string?)p!["key"]));
    }

    [Fact]
    public async Task While_the_demo_loads_the_socket_is_open_and_has_no_board()
    {
        await using var host = await DemoHost.StartAsync("loading");
        await using var page = await host.LiveAsync();

        await page.SendAsync("""{"type":"state","visible":true}""");
        var message = page.NextAsync();

        Assert.NotSame(message, await Task.WhenAny(message, Task.Delay(500)));
        await page.DisposeAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => message);
    }

    [Fact]
    public async Task Offline_the_socket_does_not_open_and_offlinestale_breaks_after_the_first_board()
    {
        await using var host = await DemoHost.StartAsync("offline");
        await Assert.ThrowsAsync<WebSocketException>(() => host.LiveAsync());

        await using var page = await host.LiveAsync(DemoFixture.OfflineStale);
        await page.SendAsync("""{"type":"state","visible":true}""");
        await page.NextAsync("state");
        await page.SendAsync("""{"type":"refresh","id":1}""");

        await Assert.ThrowsAsync<WebSocketException>(() => page.NextAsync("refreshed"));
        await Assert.ThrowsAsync<WebSocketException>(() => host.LiveAsync(DemoFixture.OfflineStale));
    }

    [Fact]
    public async Task Console_reviewer_in_a_holder_opens_as_a_chat_with_its_history()
    {
        await using var host = await DemoHost.StartAsync(DemoFixture.ConsoleName);

        var open = (await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"open_reviewer","project":"shop-api","id":"orders-index"}""")).Json;
        var history = await host.SendAsync(HttpMethod.Get, $"/api/session/{DemoFixture.ReviewerChatSid}/history", null);

        Assert.Equal(("chat", "reviewer", DemoFixture.ReviewerChatSid),
            (open.GetProperty("kind").GetString(), open.GetProperty("role").GetString(), open.GetProperty("sid").GetString()));
        Assert.Equal("stopped", history.Json.GetProperty("status").GetProperty("status").GetString());
        Assert.NotEmpty(history.Json.GetProperty("events").EnumerateArray());
    }

    [Fact]
    public async Task Other_scenarios_have_no_console()
    {
        await using var host = await DemoHost.StartAsync("board");

        var socket = await host.SendAsync(HttpMethod.Get, "/api/terminal/demo-term-x/ws", null);
        var open = (await host.SendAsync(HttpMethod.Post, "/api/action", """{"action":"open_session","project":"shop-api","id":"csv-export"}""")).Json;

        Assert.Equal(HttpStatusCode.NotFound, socket.Status);
        Assert.False(open.TryGetProperty("terminal", out _));
    }

    [Fact]
    public async Task Board_tasks_in_progress_show_what_they_spent()
    {
        await using var host = await DemoHost.StartAsync("board");

        var state = (await host.GetAsync("/api/state")).Json;

        // every task that has worked (not queued, not the goal itself, not finished) has tokens, a price and their parts
        var worked = state.GetProperty("projects").EnumerateArray().SelectMany(p => p.GetProperty("tasks").EnumerateArray())
            .Where(t => t.GetProperty("kind").GetString() == "task"
                && t.GetProperty("state").GetString() is not ("new" or "merged" or "cancelled"))
            .ToList();
        Assert.NotEmpty(worked);
        Assert.All(worked, t =>
        {
            var id = t.GetProperty("id").GetString();
            Assert.True(t.GetProperty("tokens").GetInt64() > 0, id);
            Assert.True(t.GetProperty("cost").GetDouble() > 0, id);
            // usage is keyed by model, as ViewState.TaskRow gives it: the token parts and the price of each model
            var models = t.GetProperty("usage").EnumerateObject().ToList();
            Assert.NotEmpty(models);
            var parts = models.Sum(m => new[] { "input", "output", "cache_read", "cache_write" }.Sum(k => m.Value.GetProperty(k).GetInt64()));
            Assert.True(parts > t.GetProperty("tokens").GetInt64(), id);
            Assert.All(models, m =>
            {
                Assert.True(m.Value.GetProperty("cache_write_1h").GetInt64() <= m.Value.GetProperty("cache_write").GetInt64(), id);
                Assert.True(m.Value.GetProperty("cost").GetDouble() > 0, id);
            });
            Assert.Equal(t.GetProperty("cost").GetDouble(), models.Sum(m => m.Value.GetProperty("cost").GetDouble()), 6);
        });
    }

    private static List<JsonElement> Providers(JsonElement state) =>
        [.. state.GetProperty("limits").GetProperty("providers").EnumerateArray()];

    private static JsonElement Goal(JsonElement state) => state.GetProperty("projects").EnumerateArray()
        .SelectMany(p => p.GetProperty("tasks").EnumerateArray()).Single(t => t.GetProperty("kind").GetString() == "goal");

    /// <summary>The demo panel on a real Kestrel at <c>127.0.0.1</c> and a free port; cookies are sent by hand.</summary>
    private sealed class DemoHost : IAsyncDisposable
    {
        private DemoHost(WebApplication app, string address)
        {
            App = app;
            Address = new Uri(address);
            Client = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = Address };
        }

        public Uri Address { get; }

        private WebApplication App { get; }

        private HttpClient Client { get; }

        public static async Task<DemoHost> StartAsync(string scenario)
        {
            var builder = WebHost.CreateBuilder([]);
            builder.Logging.ClearProviders();
            var app = WebHost.Build(builder, AuthMode.LocalDemo(LocalHost.Token, 0, scenario));
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return new DemoHost(app, address);
        }

        public async Task<Reply> SendAsync(
            HttpMethod method, string path, string? body, string? token = LocalHost.Token, string? cookie = null, string? host = null,
            CancellationToken ct = default)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            if (token is not null)
            {
                request.Headers.Add(LocalAuth.TokenHeader, token);
            }

            if (cookie is not null)
            {
                request.Headers.Add("Cookie", $"{DemoPanel.Cookie}={cookie}");
            }

            if (host is not null)
            {
                request.Headers.Host = host;
            }

            var response = await Client.SendAsync(request, ct);
            return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(ct), response);
        }

        public Task<Reply> GetAsync(string path, string? cookie = null, string? host = null, CancellationToken ct = default) =>
            SendAsync(HttpMethod.Get, path, null, token: null, cookie: cookie, host: host, ct: ct);

        /// <summary>The socket of the page, in the scenario <paramref name="cookie"/> of the browser.</summary>
        public Task<LiveClient> LiveAsync(string? cookie = null) =>
            LiveClient.ConnectAsync(Address.ToString(), cookie is null ? null : $"{DemoPanel.Cookie}={cookie}");

        /// <summary>Opens the terminal socket as the panel does (token in the query, own origin) and reads the first frames.</summary>
        public async Task<List<(WebSocketMessageType Type, string Text)>> ReadSocketAsync(string terminal, int frames)
        {
            using var socket = new ClientWebSocket();
            socket.Options.SetRequestHeader("Origin", $"http://{Address.Authority}");
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var uri = new Uri($"ws://{Address.Authority}/api/terminal/{Uri.EscapeDataString(terminal)}/ws?token={LocalHost.Token}");
            await socket.ConnectAsync(uri, cancel.Token);
            var result = new List<(WebSocketMessageType, string)>();
            var buffer = new byte[64 * 1024];
            while (result.Count < frames)
            {
                using var frame = new MemoryStream();
                WebSocketReceiveResult part;
                do
                {
                    part = await socket.ReceiveAsync(buffer, cancel.Token);
                    frame.Write(buffer, 0, part.Count);
                }
                while (!part.EndOfMessage);
                if (part.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                result.Add((part.MessageType, Encoding.UTF8.GetString(frame.ToArray())));
            }

            return result;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }
}
