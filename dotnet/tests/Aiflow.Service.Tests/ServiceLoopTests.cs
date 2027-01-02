using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server;
using Aiflow.Server.Modes;
using Aiflow.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Service.Tests;

public sealed class ServiceRoundTests : ServiceCase
{
    [Fact]
    public void Hurried_project_is_passed_between_the_others_and_not_again()
    {
        var host = new ServiceHost(Seams);
        var order = new List<(string Root, bool Forced)>();
        host.Hurry("/r/c");

        var done = host.TickRound(["/r/a", "/r/b", "/r/c"], forced: false, (root, forced) =>
        {
            order.Add((root, forced));
            if (root == "/r/a")
            {
                host.Hurry("/r/b");
            }
        });

        Assert.Equal([("/r/c", true), ("/r/a", false), ("/r/b", true)], order);
        Assert.Equal(3, done.Count);
    }

    [Fact]
    public void Project_hurried_after_its_pass_is_passed_again_at_the_end_of_the_round()
    {
        var host = new ServiceHost(Seams);
        var order = new List<(string Root, bool Forced)>();

        host.TickRound(["/r/a", "/r/b"], forced: false, (root, forced) =>
        {
            order.Add((root, forced));
            if (root == "/r/b")
            {
                host.Hurry("/r/a");
            }
        });

        Assert.Equal([("/r/a", false), ("/r/b", false), ("/r/a", true)], order);
    }

    [Fact]
    public void Hurry_of_a_project_outside_the_round_is_dropped()
    {
        var host = new ServiceHost(Seams);
        host.Hurry("/r/gone");
        var order = new List<string>();

        host.TickRound(["/r/a"], forced: true, (root, _) => order.Add(root));

        Assert.Equal(["/r/a"], order);
        Assert.Empty(host.TakeUrgent());
    }

    [Fact]
    public void Several_hurries_of_one_project_give_one_forced_pass()
    {
        var host = new ServiceHost(Seams);
        host.Hurry("/r/a");
        host.Hurry("/r/a");
        host.Hurry("/r/a");
        var order = new List<(string Root, bool Forced)>();

        host.TickRound(["/r/a", "/r/b"], forced: false, (root, forced) => order.Add((root, forced)));

        Assert.Equal([("/r/a", true), ("/r/b", false)], order);
    }

    [Fact]
    public void Pipe_hurry_hurries_a_registered_project_only()
    {
        var host = new ServiceHost(Seams);
        var known = Path.Combine(Path.GetTempPath(), "hurry-known-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(known);
        try
        {
            new ServiceClient().Register(known);

            var unknown = host.Answer(new JsonObject { ["cmd"] = "hurry", ["root"] = Path.Combine(known, "other") });
            Assert.True(ServiceInstance.Ok(unknown));
            Assert.False((bool)unknown["hurried"]!);
            Assert.Empty(host.TakeUrgent());

            var reply = host.Answer(new JsonObject { ["cmd"] = "hurry", ["root"] = known });
            Assert.True((bool)reply["hurried"]!);
            Assert.Single(host.TakeUrgent());

            Assert.False(ServiceInstance.Ok(host.Answer(new JsonObject { ["cmd"] = "hurry" })));
        }
        finally
        {
            TempDirs.Delete(known);
        }
    }

    [Fact]
    public void Take_urgent_gives_sorted_keys_once_and_hurry_wakes_the_loop()
    {
        var host = new ServiceHost(Seams);
        host.Hurry("/r/a");
        host.Hurry("/r/b");

        var keys = host.TakeUrgent();

        Assert.Equal(keys.Order(StringComparer.Ordinal), keys);
        Assert.Equal(2, keys.Count);
        Assert.Empty(host.TakeUrgent());
        Assert.True(host.Wake.IsSet);
    }

    [Fact]
    public void Hurry_ticks_only_hurried_project_via_FastTick_without_forcing_other_projects()
    {
        var projectB = Path.Combine(Path.GetDirectoryName(Root)!, "repo-b");
        Directory.CreateDirectory(Path.Combine(projectB, ".takt"));
        AiflowJson.Write(Path.Combine(projectB, ".takt", "config.json"), new JsonObject());
        new ServiceClient(clock: Clock).Register(Root);
        new ServiceClient(clock: Clock).Register(projectB);

        var fullTicks = new List<string>();
        var fastTicks = new List<string>();
        var host = new ServiceHost(Seams with
        {
            Tick = s =>
            {
                lock (fullTicks)
                {
                    fullTicks.Add(PanelLinks.ProjectKey(s.Root));
                }

                return [];
            },
            FastTick = s =>
            {
                lock (fastTicks)
                {
                    fastTicks.Add(PanelLinks.ProjectKey(s.Root));
                }

                return [];
            },
        });

        // Initial round ticks both projects via full Tick and sets _nextAt for both.
        host.Round(Time.Iso());
        Assert.Equal(2, fullTicks.Count);
        Assert.Empty(fastTicks);

        // Hurry only Root before tick_seconds elapses: only Root runs via FastTick; projectB is not forced.
        Clock.Now += TimeSpan.FromSeconds(5);
        host.Hurry(Root);
        host.Round(Time.Iso());

        Assert.Equal(2, fullTicks.Count);
        Assert.Equal([PanelLinks.ProjectKey(Root)], fastTicks);
        host.ReleaseProjects();
    }

    [Fact]
    public void WakeAll_forces_all_projects_via_full_Tick()
    {
        var projectB = Path.Combine(Path.GetDirectoryName(Root)!, "repo-b-wake");
        Directory.CreateDirectory(Path.Combine(projectB, ".takt"));
        AiflowJson.Write(Path.Combine(projectB, ".takt", "config.json"), new JsonObject());
        new ServiceClient(clock: Clock).Register(Root);
        new ServiceClient(clock: Clock).Register(projectB);

        var fullTicks = new List<string>();
        var fastTicks = 0;
        var host = new ServiceHost(Seams with
        {
            Tick = s =>
            {
                lock (fullTicks)
                {
                    fullTicks.Add(PanelLinks.ProjectKey(s.Root));
                }

                return [];
            },
            FastTick = _ =>
            {
                Interlocked.Increment(ref fastTicks);
                return [];
            },
        });

        host.Round(Time.Iso());
        Assert.Equal(2, fullTicks.Count);

        Clock.Now += TimeSpan.FromSeconds(5);
        host.WakeAll();
        host.Round(Time.Iso());

        Assert.Equal(4, fullTicks.Count);
        Assert.Equal(0, fastTicks);
        host.ReleaseProjects();
    }

    [Fact]
    public void HurryAfter_fires_after_delay_without_waiting_for_tick_seconds()
    {
        new ServiceClient(clock: Clock).Register(Root);
        var fullTicks = 0;
        var fastTicks = 0;
        var host = new ServiceHost(Seams with
        {
            Tick = _ =>
            {
                Interlocked.Increment(ref fullTicks);
                return [];
            },
            FastTick = _ =>
            {
                Interlocked.Increment(ref fastTicks);
                return [];
            },
        });

        host.Round(Time.Iso());
        Assert.Equal(1, fullTicks);

        host.HurryAfter(Root, TimeSpan.FromSeconds(16));
        Clock.Now += TimeSpan.FromSeconds(10);
        host.Round(Time.Iso());
        Assert.Equal(0, fastTicks);

        Clock.Now += TimeSpan.FromSeconds(6);
        host.Round(Time.Iso());
        Assert.Equal(1, fastTicks);
        Assert.Equal(1, fullTicks);
        host.ReleaseProjects();
    }

    [Fact]
    public void Hurried_project_runs_without_waiting_for_slow_pass_on_other_project_and_same_project_hurry_queues_followup()
    {
        var projectB = Path.Combine(Path.GetDirectoryName(Root)!, "repo-b-slow");
        Directory.CreateDirectory(Path.Combine(projectB, ".takt"));
        AiflowJson.Write(Path.Combine(projectB, ".takt", "config.json"), new JsonObject());
        new ServiceClient(clock: Clock).Register(Root);
        new ServiceClient(clock: Clock).Register(projectB);

        var keyA = PanelLinks.ProjectKey(Root);
        var keyB = PanelLinks.ProjectKey(projectB);
        using var bEntered = new ManualResetEventSlim(false);
        using var releaseB = new ManualResetEventSlim(false);
        using var aFastDone = new ManualResetEventSlim(false);
        var bCount = 0;
        var aFastCount = 0;
        var bFastCount = 0;

        var host = new ServiceHost(Seams with
        {
            Tick = s =>
            {
                var k = PanelLinks.ProjectKey(s.Root);
                if (k == keyB)
                {
                    var n = Interlocked.Increment(ref bCount);
                    if (n == 2)
                    {
                        bEntered.Set();
                        releaseB.Wait(TimeSpan.FromSeconds(10));
                    }
                }

                return [];
            },
            FastTick = s =>
            {
                var k = PanelLinks.ProjectKey(s.Root);
                if (k == keyA)
                {
                    Interlocked.Increment(ref aFastCount);
                    aFastDone.Set();
                }
                else if (k == keyB)
                {
                    Interlocked.Increment(ref bFastCount);
                }

                return [];
            },
        });

        // First round settles both projects.
        host.Round(Time.Iso());
        Assert.Equal(1, bCount);

        // Advance time so projectB starts a slow periodic pass; Root is also due so let's keep Root fresh by hurrying only B first,
        // or let both start and wait for B to block while A finishes immediately.
        Clock.Now += TimeSpan.FromSeconds(50);
        host.Round(Time.Iso(), wait: false);
        Assert.True(bEntered.Wait(TimeSpan.FromSeconds(5)));

        // While projectB is blocked in its periodic pass, hurrying Root runs FastTick immediately without waiting for B.
        host.Hurry(Root);
        host.Round(Time.Iso(), wait: false);
        Assert.True(aFastDone.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, Volatile.Read(ref aFastCount));

        // Hurrying projectB while its pass is still in flight queues a follow-up pass as soon as B finishes.
        host.Hurry(projectB);
        host.Round(Time.Iso(), wait: false);
        Assert.Equal(0, Volatile.Read(ref bFastCount));

        releaseB.Set();
        host.WaitInFlight(TimeSpan.FromSeconds(5));
        host.Round(Time.Iso());
        Assert.Equal(1, Volatile.Read(ref bFastCount));
        host.ReleaseProjects();
    }
}

public sealed class TickProjectTests : ServiceCase
{
    [Fact]
    public void Pass_runs_once_per_interval_unless_forced()
    {
        var passes = 0;
        var host = new ServiceHost(Seams with { Tick = _ => { passes++; return []; } });

        Assert.True(host.TickProject(Root, forced: false, many: false));
        Assert.False(host.TickProject(Root, forced: false, many: false));
        Assert.True(host.TickProject(Root, forced: true, many: false));
        Clock.Now += TimeSpan.FromSeconds(46);
        Assert.True(host.TickProject(Root, forced: false, many: false));

        Assert.Equal(3, passes);
        host.ReleaseProjects();
    }

    [Fact]
    public void Project_without_config_is_not_passed()
    {
        File.Delete(Path.Combine(Root, ".aiflow", "config.json"));
        var host = new ServiceHost(Seams with { Tick = _ => throw new InvalidOperationException("must not run") });

        Assert.False(host.TickProject(Root, forced: true, many: false));
    }

    [Fact]
    public void Events_of_a_pass_become_notifications_with_the_project_name_when_there_are_many()
    {
        var host = new ServiceHost(Seams with
        {
            Tick = _ => [new JsonObject { ["kind"] = "plan_ready", ["task"] = "a", ["text"] = "a: план готов" }],
        });

        host.TickProject(Root, forced: true, many: true);
        host.Toasts.Flush();

        var item = Assert.Single(Assert.Single(Shown));
        Assert.Equal("Takt · repo", item.Title);
        Assert.Equal("a: план готов", item.Text);
        Assert.True(host.Feed.Current > 0);
        host.ReleaseProjects();
    }

    [Fact]
    public void Failed_pass_is_written_logged_once_and_notified_from_the_second_time_once()
    {
        var host = new ServiceHost(Seams with { Tick = _ => throw new AiflowError("boom") });
        var errorFile = Path.Combine(Store.Runs, ServiceHost.TickError);

        host.TickProject(Root, forced: true, many: false);
        host.Toasts.Flush();
        Assert.Empty(Shown);
        var first = (JsonObject)AiflowJson.Read(errorFile)!;
        Assert.Equal("сбой прохода очереди: boom", JsonRead.Str(first["text"]));
        Assert.Equal(1, JsonRead.Int(first["count"]));

        host.TickProject(Root, forced: true, many: false);
        host.Toasts.Flush();
        host.TickProject(Root, forced: true, many: false);
        host.Toasts.Flush();

        var item = Assert.Single(Assert.Single(Shown));
        Assert.Equal("сбой прохода очереди: boom", item.Text);
        var third = (JsonObject)AiflowJson.Read(errorFile)!;
        Assert.Equal(3, JsonRead.Int(third["count"]));
        Assert.True(JsonRead.Truthy(third["notified"]));
        Assert.Equal(JsonRead.Str(first["since"]), JsonRead.Str(third["since"]));
        Assert.Single(LoggedEvents(), e => JsonRead.Str(e["kind"]) == "error");
        host.ReleaseProjects();
    }

    [Fact]
    public void Unexpected_exception_is_told_with_its_type()
    {
        var host = new ServiceHost(Seams with { Tick = _ => throw new InvalidOperationException("bad state") });

        host.TickProject(Root, forced: true, many: false);

        Assert.Equal("сбой прохода очереди: InvalidOperationException: bad state",
            JsonRead.Str(host.Errors.Values.Single()["text"]));
        host.ReleaseProjects();
    }

    [Fact]
    public void Failure_after_a_sleep_is_not_notified()
    {
        var host = new ServiceHost(Seams with { Tick = _ => throw new AiflowError("offline") });
        host.Toasts.Loop();
        Clock.Now += TimeSpan.FromSeconds(ToastQueue.WakeGap + 1);
        host.Toasts.Loop();

        host.TickProject(Root, forced: true, many: false);
        host.TickProject(Root, forced: true, many: false);

        Assert.Empty(host.Toasts.Items);
        Assert.False(JsonRead.Truthy(host.Errors.Values.Single()["notified"]));
        host.ReleaseProjects();
    }

    [Fact]
    public void Failure_that_outlives_the_quiet_time_is_notified_once_and_silently()
    {
        var host = new ServiceHost(Seams with { Tick = _ => throw new AiflowError("offline") });
        host.Toasts.Loop();
        Clock.Now += TimeSpan.FromSeconds(ToastQueue.WakeGap + 1);
        host.Toasts.Loop();
        host.TickProject(Root, forced: true, many: false);
        host.TickProject(Root, forced: true, many: false);
        host.Toasts.Flush();
        Assert.Empty(Shown);

        Clock.Now += TimeSpan.FromSeconds(ToastQueue.WakeQuiet + 1);
        host.Toasts.Loop();
        host.TickProject(Root, forced: true, many: false);
        host.Toasts.Flush();
        host.TickProject(Root, forced: true, many: false);
        host.Toasts.Flush();

        var item = Assert.Single(Assert.Single(Shown));
        Assert.Equal("сбой прохода очереди: offline", item.Text);
        Assert.Equal("Takt · repo", item.Title);
        Assert.False(item.Loud);
        Assert.True(JsonRead.Truthy(host.Errors.Values.Single()["notified"]));
        host.ReleaseProjects();
    }

    [Fact]
    public void Successful_pass_removes_the_failure()
    {
        var fail = true;
        var host = new ServiceHost(Seams with { Tick = _ => fail ? throw new AiflowError("boom") : [] });
        host.TickProject(Root, forced: true, many: false);
        fail = false;

        host.TickProject(Root, forced: true, many: false);

        Assert.False(File.Exists(Path.Combine(Store.Runs, ServiceHost.TickError)));
        Assert.Empty(host.Errors);
        host.ReleaseProjects();
    }

    [Fact]
    public void Task_crash_keeps_the_events_of_the_other_tasks()
    {
        var events = new List<JsonObject> { new() { ["kind"] = "plan_ready", ["task"] = "b", ["text"] = "b: план готов" } };
        var host = new ServiceHost(Seams with { Tick = _ => throw new TaskErrors("задача a: сбой", events) });

        host.TickProject(Root, forced: true, many: false);
        host.Toasts.Flush();

        Assert.Equal("задача a: сбой", JsonRead.Str(host.Errors.Values.Single()["text"]));
        var item = Assert.Single(Assert.Single(Shown));
        Assert.Equal("b: план готов", item.Text);
        Assert.Equal("Takt", item.Title);
        host.ReleaseProjects();
    }

    [Fact]
    public void Task_crash_events_carry_the_project_name_when_there_are_many()
    {
        var events = new List<JsonObject> { new() { ["kind"] = "plan_ready", ["task"] = "b", ["text"] = "b: план готов" } };
        var host = new ServiceHost(Seams with { Tick = _ => throw new TaskErrors("задача a: сбой", events) });

        host.TickProject(Root, forced: true, many: true);
        host.Toasts.Flush();

        Assert.Equal("Takt · repo", Assert.Single(Assert.Single(Shown)).Title);
        host.ReleaseProjects();
    }

    [Fact]
    public void Busy_pass_is_not_counted_as_a_pass()
    {
        var host = new ServiceHost(Seams with { Tick = _ => throw new TickBusy("busy") });

        Assert.False(host.TickProject(Root, forced: true, many: false));
        Assert.Empty(host.Errors);
        host.ReleaseProjects();
    }

    [Fact]
    public void TickBusy_on_hurried_pass_does_not_advance_nextAt_and_schedules_retry()
    {
        var busy = true;
        var fastCalls = 0;
        var host = new ServiceHost(Seams with
        {
            Tick = _ => [],
            FastTick = _ =>
            {
                fastCalls++;
                if (busy)
                {
                    throw new TickBusy("busy");
                }

                return [];
            },
        });

        // Initial full pass sets _nextAt to Now + 45s.
        Assert.True(host.TickProject(Root, forced: false, many: false));

        // Hurried localOnly pass hits TickBusy: returns false and schedules delayed hurry (~1s).
        Assert.False(host.TickProject(Root, forced: true, many: false, localOnly: true));
        Assert.Equal(1, fastCalls);
        Assert.Empty(host.TakeUrgent());

        // After 1s, TakeUrgent promotes the retry; running FastTick succeeds without waiting for 45s.
        busy = false;
        Clock.Now += TimeSpan.FromSeconds(1);
        Assert.Equal([PanelLinks.ProjectKey(Root)], host.TakeUrgent());
        Assert.True(host.TickProject(Root, forced: true, many: false, localOnly: true));
        Assert.Equal(2, fastCalls);
        host.ReleaseProjects();
    }

    [Fact]
    public void Hurried_localOnly_pass_with_no_events_still_triggers_Feed_Changed()
    {
        var host = new ServiceHost(Seams with { Tick = _ => [], FastTick = _ => [] });
        Assert.True(host.TickProject(Root, forced: false, many: false));
        var gen = host.Feed.Current;

        Assert.True(host.TickProject(Root, forced: true, many: false, localOnly: true));

        Assert.True(host.Feed.Current > gen);
        host.ReleaseProjects();
    }

    [Fact]
    public void Project_held_by_another_monitor_is_left_alone_and_told_once()
    {
        // a live process that is not this one stands for the monitor of an old session
        var other = System.Diagnostics.Process.GetProcesses().Select(p => (long)p.Id)
            .First(id => id > 4 && id != Environment.ProcessId && ProcessInfo.PidAlive(id));
        AiflowJson.Write(Path.Combine(Store.Runs, "monitor.lock"), new JsonObject { ["pid"] = other, ["at"] = Time.Iso() });
        var host = new ServiceHost(Seams with { Tick = _ => throw new InvalidOperationException("must not run") });

        Assert.False(host.TickProject(Root, forced: true, many: false));
        Assert.False(host.TickProject(Root, forced: true, many: false));

        var told = Assert.Single(LoggedEvents(), e => JsonRead.Str(e["kind"]) == "error");
        Assert.Contains($"pid {other}", JsonRead.Str(told["text"]), StringComparison.Ordinal);
    }
}

public sealed class ServiceMigrationTests : ServiceCase
{
    [Fact]
    public void New_settings_are_added_and_told_in_the_project_log()
    {
        var host = new ServiceHost(Seams);

        host.MigrateConfig(Root);

        var config = (JsonObject)AiflowJson.Read(Path.Combine(Root, ".takt", "config.json"))!;
        Assert.True(config.ContainsKey("max_rounds"));
        Assert.False(config.ContainsKey("tick_seconds")); // a service setting, not a project option
        var told = Assert.Single(LoggedEvents(), e => JsonRead.Str(e["kind"]) == "config"
            && JsonRead.Str(e["text"]).StartsWith($"Takt {BuildInfo.Current}: в .takt/config.json добавлены настройки ", StringComparison.Ordinal));
        Assert.Contains("max_rounds", JsonRead.Str(told["text"]), StringComparison.Ordinal);
    }

    [Fact]
    public void Old_setting_is_told_once()
    {
        var cfg = (JsonObject)AiflowJson.Read(Path.Combine(Root, ".aiflow", "config.json"))!;
        cfg["base_fix"] = "auto";
        AiflowJson.Write(Path.Combine(Root, ".aiflow", "config.json"), cfg);
        var host = new ServiceHost(Seams);

        host.MigrateConfig(Root);
        host.MigrateConfig(Root);

        var advice = LoggedEvents().Where(e => JsonRead.Str(e["text"]).StartsWith("настройка из прежней версии — ", StringComparison.Ordinal));
        Assert.Single(advice);
    }

    [Fact]
    public void Delivered_annotations_move_into_the_seen_events()
    {
        AiflowJson.Write(Path.Combine(Home, "agentation.json"), new JsonObject { ["seen"] = new JsonObject { ["x1"] = "t1", ["x2"] = "t2" } });
        AiflowJson.Write(Path.Combine(Home, "events-seen.json"),
            new JsonObject { ["seen"] = new JsonObject { ["agentation:x1"] = "kept", ["other:y"] = "t3" } });

        ServiceHost.MigrateSeen();

        var seen = (JsonObject)((JsonObject)AiflowJson.Read(Path.Combine(Home, "events-seen.json"))!)["seen"]!;
        Assert.Equal("kept", JsonRead.Str(seen["agentation:x1"]));
        Assert.Equal("t2", JsonRead.Str(seen["agentation:x2"]));
        Assert.Equal("t3", JsonRead.Str(seen["other:y"]));
        Assert.False(File.Exists(Path.Combine(Home, "agentation.json")));
    }

    [Fact]
    public void Sources_default_to_agentation_and_follow_the_old_url_setting()
    {
        Assert.Equal("agentation", JsonRead.Str(Assert.Single(ServiceHost.SourcesConfig())["type"]));

        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["agentation_url"] = "" });
        Assert.Empty(ServiceHost.SourcesConfig());

        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["agentation_url"] = "http://a" });
        Assert.Equal("http://a", JsonRead.Str(Assert.Single(ServiceHost.SourcesConfig())["url"]));

        AiflowJson.Write(Path.Combine(Home, "config.json"),
            new JsonObject { ["sources"] = new JsonArray(new JsonObject { ["type"] = "x" }, new JsonObject { ["url"] = "no type" }) });
        Assert.Equal("x", JsonRead.Str(Assert.Single(ServiceHost.SourcesConfig())["type"]));
    }
}

public sealed class ServicePanelTests : ServiceCase
{
    [Fact]
    public async Task Tick_from_the_panel_hurries_that_project()
    {
        new ServiceClient(clock: Clock).Register(Root);
        var host = new ServiceHost(Seams);
        await using var app = PanelHost.Build("tok", 0, service: true, () => [Root], TimeProvider.System, host);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using var client = new HttpClient { BaseAddress = new Uri(address) };
        var key = PanelLinks.ProjectKey(Root);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/action")
        {
            Content = new StringContent($$"""{"action": "tick", "project": "{{key}}"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(LocalAuth.TokenHeader, "tok");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([key], host.TakeUrgent());
        await app.StopAsync();
    }

    [Fact]
    public async Task Rounds_of_the_loop_reach_the_panel_and_clear_a_failure()
    {
        new ServiceClient(clock: Clock).Register(Root);
        var calls = 0;
        var host = new ServiceHost(Seams with
        {
            Tick = _ => ++calls switch
            {
                1 => [new JsonObject { ["kind"] = "plan_ready", ["task"] = "a", ["text"] = "a: план готов" }],
                2 => throw new AiflowError("boom"),
                _ => [],
            },
        });
        await using var app = PanelHost.Build("tok", 0, service: true, () => [Root], TimeProvider.System, host);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using var client = new HttpClient { BaseAddress = new Uri(address) };
        client.DefaultRequestHeaders.Add(LocalAuth.TokenHeader, "tok");
        var key = PanelLinks.ProjectKey(Root);
        var changes = app.Services.GetRequiredService<ChangeFeed>(); // what the open pages of the panel follow
        var gen0 = changes.Current;

        host.Round(Time.Iso());

        var runs = new Store(Root, Clock).Runs;
        var errorFile = Path.Combine(runs, ServiceHost.TickError);
        var monitor = (JsonObject)AiflowJson.Read(Path.Combine(runs, "monitor.lock"))!;
        Assert.Equal(Environment.ProcessId, JsonRead.Int(monitor["pid"]));
        Assert.True(changes.Current > gen0);
        Assert.Contains(key, await client.GetStringAsync("/api/state"), StringComparison.Ordinal);

        Clock.Now += TimeSpan.FromSeconds(46);
        host.Round(Time.Iso());
        Assert.True(File.Exists(errorFile));
        Assert.Contains("boom", await client.GetStringAsync("/api/state"), StringComparison.Ordinal);

        Clock.Now += TimeSpan.FromSeconds(46);
        host.Round(Time.Iso());
        Assert.False(File.Exists(errorFile));
        Assert.Equal(3, calls);

        host.ReleaseProjects();
        await app.StopAsync();
    }

    [Fact]
    public void Pass_count_that_cannot_be_written_does_not_stop_the_round()
    {
        new ServiceClient(clock: Clock).Register(Root);
        var ticks = 0;
        var records = 0;
        var host = new ServiceHost(Seams with
        {
            Tick = _ =>
            {
                ticks++;
                return [];
            },
            RecordPass = _ =>
            {
                records++;
                throw new IOException("passes.json is locked");
            },
        });

        host.Round(Time.Iso());
        Clock.Now += TimeSpan.FromSeconds(46);
        host.Round(Time.Iso());

        Assert.Equal(2, ticks);
        Assert.Equal(2, records);
        Assert.False(File.Exists(Path.Combine(Store.Runs, ServiceHost.TickError)));
        host.ReleaseProjects();
    }

    [Fact]
    public void Node_client_is_poked_after_each_pass_also_when_the_count_fails()
    {
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["ui_port"] = 0 });
        new ServiceClient(clock: Clock).Register(Root);
        var node = new FakeNode();
        var started = 0;
        var host = new ServiceHost(Seams with
        {
            RecordPass = _ => throw new IOException("passes.json is locked"),
            StartNode = _ =>
            {
                started++;
                return node;
            },
        });
        var serve = new Thread(() => host.Serve()) { IsBackground = true };
        serve.Start();

        Assert.True(Aiflow.Testing.NodeServerStub.WaitFor(() => node.Pokes >= 1, TimeSpan.FromSeconds(20)));
        host.RequestStop();
        Assert.True(serve.Join(TimeSpan.FromSeconds(20)));

        Assert.Equal(1, started);
        Assert.Equal([TimeSpan.Zero], node.Closed);
    }

    [Fact]
    public void Round_without_a_pass_does_not_poke()
    {
        var node = new FakeNode();
        var host = new ServiceHost(Seams with { StartNode = _ => node });

        host.Round(Time.Iso());

        Assert.Equal(0, node.Pokes);
    }

    private sealed class FakeNode : Aiflow.Service.Node.INodeClient
    {
        private int _pokes;

        public int Pokes => Volatile.Read(ref _pokes);

        public List<TimeSpan> Closed { get; } = [];

        public void Poke() => Interlocked.Increment(ref _pokes);

        public void ChatsChanged()
        {
        }

        public void Joined()
        {
        }

        public void Close(TimeSpan wait) => Closed.Add(wait);
    }

    [Fact]
    public void Panel_port_zero_is_off()
    {
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["ui_port"] = 0 });
        using var panel = new PanelHost(new ServiceHost(Seams));

        panel.Ensure();

        Assert.False(panel.Running);
        Assert.Equal(string.Empty, panel.Error);
    }

    [Fact]
    public void A_changed_port_moves_the_panel_without_a_restart()
    {
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["ui_port"] = 0 });
        using var panel = new PanelHost(new ServiceHost(Seams));
        panel.Ensure();
        Assert.False(panel.Running);

        var port = FreePort();
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["ui_port"] = port });
        panel.Ensure();

        Assert.True(panel.Running, panel.Error);
        Assert.Equal(port, panel.Port);

        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["ui_port"] = 0 });
        panel.Ensure();

        Assert.False(panel.Running);
        Assert.Equal(0, panel.Port);
    }

    [Theory]
    [InlineData("busy", "занят")]
    [InlineData("bound", "занят")]
    [InlineData("refused", "не разрешён системой")]
    [InlineData("other", "не запустилась")]
    public void Panel_that_cannot_start_says_why_once_and_starts_later(string failure, string reason)
    {
        var port = FreePort();
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["ui_port"] = port });
        var (tries, broken) = (0, true);
        var start = Seams.StartPanel;
        using var panel = new PanelHost(new ServiceHost(Seams with
        {
            StartPanel = app =>
            {
                tries++;
                if (broken)
                {
                    throw failure switch
                    {
                        "busy" => new IOException("bind", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.AddressAlreadyInUse)),
                        "bound" => new IOException("bind", new Microsoft.AspNetCore.Connections.AddressInUseException("in use")),
                        "refused" => new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.AccessDenied),
                        _ => new InvalidOperationException("no certificate"),
                    };
                }

                start(app);
            },
        }));

        panel.Ensure();
        panel.Ensure(); // too early for another try
        Assert.Equal(1, tries);
        Clock.Now += TimeSpan.FromSeconds(31);
        panel.Ensure();

        Assert.Equal(2, tries);
        Assert.False(panel.Running);
        Assert.Contains($"{port}", panel.Error, StringComparison.Ordinal);
        Assert.Contains(reason, panel.Error, StringComparison.Ordinal);
        Assert.Contains("повтор через 30 с", panel.Error, StringComparison.Ordinal);
        Assert.Single(LogText.ToString().Split('\n'), l => l.Contains(panel.Error, StringComparison.Ordinal));

        broken = false;
        Clock.Now += TimeSpan.FromSeconds(31);
        panel.Ensure();

        Assert.True(panel.Running, panel.Error);
        Assert.Equal(string.Empty, panel.Error);
    }

    [Fact]
    public void Panel_that_fails_to_stop_does_not_hold_a_change_of_the_port()
    {
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["ui_port"] = FreePort() });
        using var panel = new PanelHost(new ServiceHost(Seams with { StopPanel = _ => throw new IOException("stuck") }));
        panel.Ensure();
        Assert.True(panel.Running, panel.Error);

        var port = FreePort();
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["ui_port"] = port });
        panel.Ensure();

        Assert.True(panel.Running, panel.Error);
        Assert.Equal(port, panel.Port);
        Assert.Contains("stuck", LogText.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Service_passes_its_projects_without_the_panel_and_ends_clean_when_the_panel_does_not_stop()
    {
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["ui_port"] = FreePort() });
        new ServiceClient(clock: Clock).Register(Root);
        var ticks = 0;
        var broken = true;
        var start = Seams.StartPanel;
        var host = new ServiceHost(Seams with
        {
            Tick = _ =>
            {
                Interlocked.Increment(ref ticks);
                return [];
            },
            StartPanel = app =>
            {
                if (Volatile.Read(ref broken))
                {
                    throw new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.AccessDenied);
                }

                start(app);
            },
            StopPanel = _ => throw new InvalidOperationException("stuck"),
        });
        var info = Path.Combine(Home, "service.json");
        JsonNode? Info(string key) => (AiflowJson.Read(info) as JsonObject)?[key];
        var result = -1;
        var serve = new Thread(() => result = host.Serve()) { IsBackground = true };
        serve.Start();

        Assert.True(NodeServerStub.WaitFor(() => Volatile.Read(ref ticks) >= 1, TimeSpan.FromSeconds(20)));
        Assert.Contains("не разрешён системой", JsonRead.Str(Info("panel_error")), StringComparison.Ordinal);

        Volatile.Write(ref broken, false);
        Clock.Now += TimeSpan.FromSeconds(31);
        Assert.True(NodeServerStub.WaitFor(() => JsonRead.Int(Info("port")) > 0, TimeSpan.FromSeconds(20)));
        Assert.Equal(string.Empty, JsonRead.Str(Info("panel_error")));

        host.RequestStop();
        Assert.True(serve.Join(TimeSpan.FromSeconds(20)));
        Assert.Equal(0, result);
        Assert.False(File.Exists(info));
        Assert.False(File.Exists(Path.Combine(Home, "service.lock")));
        Assert.False(ServiceInstance.Held(Home));
    }

    [Fact]
    public void Pass_interval_comes_from_the_service_settings_not_the_project()
    {
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["tick_seconds"] = 10 });
        Store.SetConfig("tick_seconds", 600); // an old key of the project file: ignored
        new ServiceClient(clock: Clock).Register(Root);
        var ticks = 0;
        var host = new ServiceHost(Seams with
        {
            Tick = _ =>
            {
                ticks++;
                return [];
            },
        });

        host.Round(Time.Iso());
        Clock.Now += TimeSpan.FromSeconds(5);
        host.Round(Time.Iso());
        Clock.Now += TimeSpan.FromSeconds(6);
        host.Round(Time.Iso());

        Assert.Equal(2, ticks);
        host.ReleaseProjects();
    }

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

public sealed class SessionCacheTests : ServiceCase
{
    [Fact]
    public void Stale_sessions_are_read_again_before_the_answer()
    {
        Claude.Sessions["s1"] = new JsonObject { ["state"] = "done" };
        var cache = new SessionCache(Seams with { Clock = TimeProvider.System });
        var entry = cache.Of("k", Store);
        entry.Sessions = new Dictionary<string, JsonObject> { ["s1"] = new() { ["state"] = "working" } };
        entry.SessionsAt = DateTimeOffset.UtcNow - SessionCache.SessionsTtl - TimeSpan.FromSeconds(1);
        entry.Loaded = true;

        var (sessions, _, loaded) = cache.Get("k", Store);

        Assert.True(loaded);
        Assert.Equal("done", JsonRead.Str(sessions!["s1"]!["state"]));
    }

    [Fact]
    public void Fresh_sessions_are_answered_without_reading()
    {
        var reads = 0;
        var cache = new SessionCache(Seams with { Clock = TimeProvider.System, Sessions = root => { reads++; return Claude.With(root); } });
        var entry = cache.Of("k", Store);
        entry.Sessions = new Dictionary<string, JsonObject> { ["s1"] = new() { ["state"] = "working" } };
        entry.SessionsAt = DateTimeOffset.UtcNow;
        entry.Loaded = true;

        var (sessions, _, _) = cache.Get("k", Store);

        Assert.Equal("working", JsonRead.Str(sessions!["s1"]!["state"]));
        Assert.Equal(0, reads);
    }

    [Fact]
    public void Session_files_are_read_again_after_the_ttl_and_no_program_runs()
    {
        var clock = new FixedClock(Clock.Now);
        var cache = new SessionCache(Seams with { Clock = clock, Sessions = root => Aiflow.Tools.Sessions.SessionClis.ForRoot(root) });
        JsonObject Read()
        {
            clock.Now += SessionCache.SessionsTtl + TimeSpan.FromSeconds(1);
            cache.Get("k", Store);
            Assert.True(cache.Of("k", Store).Done.Wait(TimeSpan.FromSeconds(10)));
            return cache.Get("k", Store).Sessions!;
        }

        Assert.Empty(Read());
        foreach (var tool in (string[])["claude", "codex"])
        {
            Aiflow.Tools.Sessions.HostedSessions.Write(new JsonObject
            {
                ["sid"] = $"{tool}-1a2b3c4d",
                ["tool"] = tool,
                ["root"] = Aiflow.Tools.ClaudeEnv.NormCase(Path.GetFullPath(Store.Root)),
                ["cwd"] = Store.Root,
                ["status"] = "idle",
                ["name"] = "worker: a",
            });
        }

        var sessions = Read();
        Assert.Equal(("done", "done"), (JsonRead.AsString(sessions["claude-1a2b3c4d"]?["state"]), JsonRead.AsString(sessions["codex-1a2b3c4d"]?["state"])));

        Aiflow.Tools.Sessions.HostedSessions.Remove("codex-1a2b3c4d");
        Assert.Equal(["claude-1a2b3c4d"], Read().Select(s => s.Key));
    }

    [Fact]
    public void Sessions_are_read_again_while_the_address_lookup_still_runs()
    {
        var clock = new FixedClock(Clock.Now);
        using var held = new ManualResetEventSlim(false);
        using var lookingUp = new ManualResetEventSlim(false);
        var lookups = 0;
        var reads = 0;
        Thread? reader = null;
        Thread? lookup = null;
        Gh.OnRepoUrl = () =>
        {
            lookup = Thread.CurrentThread;
            Interlocked.Increment(ref lookups);
            lookingUp.Set();
            held.Wait(TimeSpan.FromSeconds(30));
            return "https://example.test/o/r";
        };
        var cache = new SessionCache(Seams with
        {
            Clock = clock,
            Sessions = root =>
            {
                reads++;
                reader = Thread.CurrentThread;
                return Claude.With(root);
            },
        });
        var entry = cache.Of("k", Store);
        entry.Refresh();
        Assert.True(entry.Done.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(lookingUp.Wait(TimeSpan.FromSeconds(10)));

        entry.Refresh(); // fresh: nothing to read
        Assert.True(entry.Done.IsSet);

        clock.Now += SessionCache.SessionsTtl + TimeSpan.FromSeconds(1);
        entry.Refresh();
        Assert.True(entry.Done.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(reader!.Join(TimeSpan.FromSeconds(10))); // a second lookup would hold this thread
        Assert.Equal((2, 1), (reads, lookups));
        held.Set();
        Assert.True(lookup!.Join(TimeSpan.FromSeconds(10))); // it saves the address: before the temporary home is gone
    }

    [Fact]
    public void A_late_address_lookup_changes_neither_the_time_nor_the_end_of_a_later_read()
    {
        var clock = new FixedClock(Clock.Now);
        using var lookupHeld = new ManualResetEventSlim(false);
        using var readHeld = new ManualResetEventSlim(true);
        using var lookingUp = new ManualResetEventSlim(false);
        Thread? lookup = null;
        Gh.OnRepoUrl = () =>
        {
            lookup = Thread.CurrentThread;
            lookingUp.Set();
            lookupHeld.Wait(TimeSpan.FromSeconds(30));
            return "https://example.test/o/r";
        };
        var cache = new SessionCache(Seams with
        {
            Clock = clock,
            Sessions = root =>
            {
                readHeld.Wait(TimeSpan.FromSeconds(30));
                return Claude.With(root);
            },
        });
        var entry = cache.Of("k", Store);
        entry.Refresh();
        Assert.True(entry.Done.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(lookingUp.Wait(TimeSpan.FromSeconds(10)));
        var readAt = entry.SessionsAt;

        clock.Now += SessionCache.SessionsTtl + TimeSpan.FromSeconds(1);
        readHeld.Reset();
        entry.Refresh();
        lookupHeld.Set();
        Assert.True(lookup!.Join(TimeSpan.FromSeconds(10)));

        Assert.False(entry.Done.IsSet);
        Assert.Equal(readAt, entry.SessionsAt);
        readHeld.Set();
        Assert.True(entry.Done.Wait(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void First_load_does_not_wait()
    {
        using var gate = new ManualResetEventSlim(false);
        var cache = new SessionCache(Seams with
        {
            Clock = TimeProvider.System,
            Sessions = root =>
            {
                gate.Wait(TimeSpan.FromSeconds(10));
                return Claude.With(root);
            },
        });
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var (_, _, loaded) = cache.Get("k", Store);

        Assert.False(loaded);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"First_load_does_not_wait took {watch.Elapsed}");
        gate.Set();
        Assert.True(cache.Of("k", Store).Done.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(cache.Of("k", Store).Loaded);
    }

    [Fact]
    public void Repository_address_is_kept_between_restarts()
    {
        var cache = new SessionCache(Seams with { Clock = TimeProvider.System });
        cache.Get("k", Store);
        Assert.True(cache.Of("k", Store).Done.Wait(TimeSpan.FromSeconds(10)));
        TestWait.WaitUntil(() => File.Exists(Path.Combine(Home, "repo_urls.json")), TimeSpan.FromSeconds(15), "repo_urls.json was not written.");

        var again = new SessionCache(Seams with { Clock = TimeProvider.System, Gh = _ => throw new InvalidOperationException("no gh") });

        Assert.Equal("https://example.test/o/r", again.Of("k", Store).State().RepoUrl);
    }

    [Fact]
    public void Invalidate_forces_reload_before_ttl_expires()
    {
        var clock = new FixedClock(Clock.Now);
        var reads = 0;
        Claude.Sessions["s1"] = new JsonObject { ["state"] = "working" };
        var cache = new SessionCache(Seams with
        {
            Clock = clock,
            Sessions = root =>
            {
                reads++;
                return Claude.With(root);
            },
        });
        cache.Get("k", Store);
        Assert.True(cache.Of("k", Store).Done.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, reads);

        Claude.Sessions["s1"] = new JsonObject { ["state"] = "done" };
        cache.Invalidate("k");

        var (sessions, _, loaded) = cache.Get("k", Store);

        Assert.True(loaded);
        Assert.Equal(2, reads);
        Assert.Equal("done", JsonRead.Str(sessions!["s1"]!["state"]));
    }

    [Fact]
    public void Invalidate_during_in_flight_load_does_not_mark_pre_invalidation_sessions_fresh()
    {
        var clock = new FixedClock(Clock.Now);
        using var firstStarted = new ManualResetEventSlim(false);
        using var releaseFirst = new ManualResetEventSlim(false);
        var reads = 0;
        Claude.Sessions["s1"] = new JsonObject { ["state"] = "working" };
        var cache = new SessionCache(Seams with
        {
            Clock = clock,
            Sessions = root =>
            {
                var n = Interlocked.Increment(ref reads);
                if (n == 1)
                {
                    firstStarted.Set();
                    releaseFirst.Wait(TimeSpan.FromSeconds(10));
                }

                return Claude.With(root);
            },
        });
        var entry = cache.Of("k", Store);
        entry.Sessions = new Dictionary<string, JsonObject> { ["s1"] = new() { ["state"] = "working" } };
        entry.SessionsAt = DateTimeOffset.MinValue;
        entry.Loaded = true;

        entry.Refresh();
        Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(10)));

        // invalidate while the first Load() is still reading the old "working" state
        Claude.Sessions["s1"] = new JsonObject { ["state"] = "done" };
        cache.Invalidate("k");
        releaseFirst.Set();
        Assert.True(entry.Done.Wait(TimeSpan.FromSeconds(10)));

        // pre-invalidation load must not mark SessionsAt fresh; the next Get() reloads post-invalidation sessions
        Assert.Equal(DateTimeOffset.MinValue, entry.SessionsAt);
        var (sessions, _, _) = cache.Get("k", Store);
        Assert.Equal(2, reads);
        Assert.Equal("done", JsonRead.Str(sessions!["s1"]!["state"]));
    }

    [Fact]
    public void TickProject_invalidates_session_cache_before_signalling_feed()
    {
        var clock = new FixedClock(Clock.Now);
        Claude.Sessions["s1"] = new JsonObject { ["state"] = "working" };
        var host = new ServiceHost(Seams with
        {
            Clock = clock,
            FastTick = _ => [],
            Tick = _ => [],
        });
        var key = PanelLinks.ProjectKey(Store.Root);
        host.Sessions.Get(key, Store);
        Assert.True(host.Sessions.Of(key, Store).Done.Wait(TimeSpan.FromSeconds(10)));
        Assert.NotEqual(DateTimeOffset.MinValue, host.Sessions.Of(key, Store).SessionsAt);

        Claude.Sessions["s1"] = new JsonObject { ["state"] = "done" };
        Assert.True(host.TickProject(Store.Root, forced: true, many: false, localOnly: true));

        Assert.Equal(DateTimeOffset.MinValue, host.Sessions.Of(key, Store).SessionsAt);
        var (sessions, _, _) = host.Sessions.Get(key, Store);
        Assert.Equal("done", JsonRead.Str(sessions!["s1"]!["state"]));
    }
}
