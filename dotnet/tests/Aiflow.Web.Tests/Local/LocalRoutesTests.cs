using System.Net;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Server.Tests.Nodes;
using Aiflow.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Local;

/// <summary>The tools of the service panel: records the requests and answers fixed bodies.</summary>
public sealed class FakeTools : IPanelTools
{
    public List<(string Name, string Args)> Calls { get; } = [];

    public string AppPage { get; set; } = "<p>app</p>";

    public JsonObject CallTool(string name, JsonObject args)
    {
        Calls.Add((name, args.ToJsonString()));
        return new JsonObject { ["structuredContent"] = new JsonObject { ["tool"] = name } };
    }
}

/// <summary>
/// The GET routes of the local panel: tray, daily, script log, version and the preview of the chat interface.
/// </summary>
[Collection(LocalCollection.Name)]
public sealed class LocalRoutesTests() : LocalCase("en"), IDisposable
{
    private readonly TempProject _one = new();
    private readonly TempProject _two = new();

    public new void Dispose()
    {
        _one.Dispose();
        _two.Dispose();
        base.Dispose();
    }

    private Task<LocalHost> StartAsync(IPanelTools? tools = null, FakeTarget? target = null, params string[] roots)
    {
        var projects = new LocalProjects(() => roots.Length > 0 ? roots : [_one.Root], TimeProvider.System, NoPanel.Instance);
        return LocalHost.StartAsync(s =>
        {
            s.AddSingleton<IProjectSource>(projects);
            s.AddSingleton<IActionTarget>(target ?? new FakeTarget());
            if (tools is not null)
            {
                s.AddSingleton(tools);
            }
        });
    }

    private static void Save(Store store, JsonObject task)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(store.TaskPath(JsonRead.Str(task["id"])))!);
        store.SaveTask(task);
    }

    private static JsonObject NewTask(string id, string? state, JsonObject? extra = null)
    {
        var t = new JsonObject
        {
            ["id"] = id,
            ["title"] = id,
            ["text"] = "do " + id,
            ["kind"] = "task",
            ["state"] = state,
            ["history"] = new JsonArray(),
            ["sessions"] = new JsonObject(),
            ["usage"] = new JsonObject(),
            ["created_at"] = Time.Iso(),
        };
        foreach (var (k, v) in extra ?? [])
        {
            t[k] = v?.DeepClone();
        }

        return t;
    }

    private static string Key(TempProject p) => PanelLinks.ProjectKey(p.Root);

    private static Task<Reply> GetWithToken(LocalHost host, string path, string? token = LocalHost.Token) =>
        host.SendAsync(HttpMethod.Get, path, token: token);

    [Fact]
    public async Task Tray_counts_the_running_tasks_and_names_the_projects()
    {
        // a waiting task is in waiting, not in active; answered is not active
        var reason = "test failed " + new string('x', 300);
        Save(_one.Store, NewTask("a", "needs_human", new JsonObject { ["human_reason"] = reason }));
        Save(_one.Store, NewTask("b", "in_progress"));
        Save(_one.Store, NewTask("c", "merged"));
        Save(_one.Store, NewTask("d", "answered"));
        Save(_one.Store, NewTask("e", "cancelled"));
        await using var host = await StartAsync();

        var reply = await host.GetAsync("/api/tray");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(1, reply.Json.GetProperty("active").GetInt32());
        Assert.False(reply.Json.GetProperty("paused").GetBoolean());
        var waiting = Assert.Single(reply.Json.GetProperty("waiting").EnumerateArray());
        Assert.Equal("a", waiting.GetProperty("id").GetString());
        Assert.Equal("a", waiting.GetProperty("title").GetString());
        Assert.Equal(Key(_one), waiting.GetProperty("key").GetString());
        Assert.Equal("repo", waiting.GetProperty("project").GetString());
        var needs = waiting.GetProperty("needs").GetString()!;
        Assert.Equal(160, needs.Length);
        Assert.Contains("test failed", needs, StringComparison.Ordinal);
        var project = Assert.Single(reply.Json.GetProperty("projects").EnumerateArray());
        Assert.Equal(Key(_one), project.GetProperty("key").GetString());
        Assert.Equal("repo", project.GetProperty("name").GetString());
    }

    [Fact]
    public async Task The_panel_sums_the_projects()
    {
        var now = Time.Iso();
        foreach (var p in new[] { _one, _two })
        {
            Save(p.Store, NewTask("a", "merged", new JsonObject
            {
                ["history"] = new JsonArray(new JsonObject { ["at"] = now, ["to"] = "merged" }),
                ["pr"] = 7,
                ["pr_lines"] = new JsonObject
                {
                    ["pr"] = 7,
                    ["additions"] = 3,
                    ["deletions"] = 1,
                    ["merged_at"] = now,
                    ["kinds"] = new JsonObject { [p == _one ? "code" : "tests"] = new JsonObject { ["added"] = 2 }, ["docs"] = new JsonObject { ["added"] = 1 } },
                },
                ["usage"] = new JsonObject { ["s"] = new JsonObject { ["role"] = "worker", ["input"] = 40, ["output"] = 2, ["cache_write"] = 0 } },
            }));
        }

        await using var host = await StartAsync(roots: [_one.Root, _two.Root]);

        var all = (await host.GetAsync("/api/daily?days=3")).Json;
        Assert.Equal(3, all.GetProperty("rows").GetArrayLength());
        var last = all.GetProperty("rows")[2];
        Assert.Equal(2, last.GetProperty("created").GetInt32());
        Assert.Equal(84, last.GetProperty("finished_tokens").GetProperty("worker").GetInt32());
        Assert.Equal("""{"added":6,"deleted":2,"prs":2,"kinds":{"code":2,"tests":2,"docs":2,"other":0}}""", last.GetProperty("lines").GetRawText());
        Assert.Equal(2, all.GetProperty("projects").GetArrayLength());

        var key = all.GetProperty("projects")[0].GetProperty("key").GetString();
        var one = (await host.GetAsync("/api/daily?days=3&project=" + key)).Json.GetProperty("rows")[2];
        Assert.Equal((1, 42), (one.GetProperty("created").GetInt32(), one.GetProperty("finished_tokens").GetProperty("worker").GetInt32()));
        Assert.Equal((3, 1), (one.GetProperty("lines").GetProperty("added").GetInt32(), one.GetProperty("lines").GetProperty("kinds").GetProperty("docs").GetInt32()));
    }

    // a session of a task with its log: one message of 1000 input and 100 output tokens, now
    private JsonObject Chat(string session, string model)
    {
        Env.Transcript(session + ".jsonl", new JsonObject
        {
            ["type"] = "assistant",
            ["timestamp"] = Time.Iso(),
            ["message"] = new JsonObject
            {
                ["id"] = "m-" + session,
                ["model"] = model,
                ["role"] = "assistant",
                ["content"] = new JsonArray(),
                ["usage"] = new JsonObject { ["input_tokens"] = 1000, ["output_tokens"] = 100 },
            },
        }.ToJsonString() + "\n");
        return new JsonObject { ["id"] = session, ["session_id"] = session };
    }

    [Fact]
    public async Task The_panel_sums_the_models_of_the_projects()
    {
        var now = Time.Iso();
        static JsonObject Session(string role, string model) => new() { ["role"] = role, ["model"] = model, ["input"] = 40, ["output"] = 2, ["cache_write"] = 0 };
        foreach (var p in new[] { _one, _two })
        {
            var usage = new JsonObject { ["s"] = Session("worker", "common") };
            if (p == _two)
            {
                usage["t"] = Session("worker", "other");
                usage["u"] = Session("planner", "common");
            }

            var sessions = new JsonObject { ["worker"] = new JsonArray(Chat(p == _one ? "s-one" : "s-two", "claude-sonnet-5-5")) };
            if (p == _two)
            {
                sessions["planner"] = new JsonArray(Chat("s-plan", "claude-opus-5-5"));  // a role only the second project has
            }

            Save(p.Store, NewTask("a", "merged", new JsonObject
            {
                ["history"] = new JsonArray(new JsonObject { ["at"] = now, ["to"] = "merged" }),
                ["sessions"] = sessions,
                ["usage"] = usage,
            }));
            Directory.CreateDirectory(Path.Combine(p.Store.Runs, "a"));
            var run = new JsonObject { ["at"] = now, ["model"] = p == _one ? "go/x" : "go/y", ["input"] = 100, ["output"] = 10, ["cost"] = 0.25 };
            AiflowJson.Write(Path.Combine(p.Store.Runs, "a", "reviewer.json"), new JsonObject { ["runs"] = new JsonArray(run, run.DeepClone()) });
        }

        await using var host = await StartAsync(roots: [_one.Root, _two.Root]);

        var all = (await host.GetAsync("/api/daily?days=3")).Json;
        var models = all.GetProperty("rows")[2].GetProperty("models");
        Assert.Equal("""{"go/x":{"tokens":220,"cost":0.5},"go/y":{"tokens":220,"cost":0.5}}""", models.GetProperty("reviewer").GetRawText());
        var worker = models.GetProperty("worker").GetProperty("claude-sonnet-5-5");  // the same model in both: summed
        var planner = models.GetProperty("planner").GetProperty("claude-opus-5-5");
        Assert.Equal((2200, 1100), (worker.GetProperty("tokens").GetInt32(), planner.GetProperty("tokens").GetInt32()));
        var one = (await host.GetAsync("/api/daily?days=3&project=" + Key(_one))).Json.GetProperty("rows")[2].GetProperty("models");
        var cost = one.GetProperty("worker").GetProperty("claude-sonnet-5-5").GetProperty("cost").GetDouble();
        Assert.True(cost > 0);
        Assert.Equal(2 * cost, worker.GetProperty("cost").GetDouble(), 4);
        Assert.True(planner.GetProperty("cost").GetDouble() > 0);
        var tasks = all.GetProperty("finished_tasks");
        Assert.Equal(2, tasks.GetArrayLength());
        Assert.Equal(84, tasks.EnumerateArray().Sum(t => t.GetProperty("models").GetProperty("worker").GetProperty("common").GetProperty("tokens").GetInt32()));
    }

    [Fact]
    public async Task Usage_sums_the_projects_and_filters_by_one()
    {
        var cost = 0.25;
        foreach (var p in new[] { _one, _two })
        {
            Save(p.Store, NewTask("a", "in_progress"));
            Directory.CreateDirectory(Path.Combine(p.Store.Runs, "a"));
            AiflowJson.Write(Path.Combine(p.Store.Runs, "a", "reviewer.json"), new JsonObject
            {
                ["runs"] = new JsonArray(new JsonObject
                {
                    ["at"] = Time.Iso(),
                    ["model"] = "m",
                    ["steps"] = 4,
                    ["input"] = 100,
                    ["output"] = 10,
                    ["cache_read"] = 0,
                    ["cache_write"] = 0,
                    ["cost"] = cost,
                }),
            });
            cost *= 4;
        }

        await using var host = await StartAsync(roots: [_one.Root, _two.Root]);

        var all = (await host.GetAsync("/api/usage?period=bogus")).Json;
        Assert.Equal("week", all.GetProperty("period").GetString());
        Assert.Equal(2, all.GetProperty("projects").GetArrayLength());
        Assert.Equal(2, all.GetProperty("rows").GetArrayLength());
        Assert.Equal(Key(_two), all.GetProperty("rows")[0].GetProperty("project").GetString());  // the dearest first
        Assert.Equal((220, 2, 1.25), (all.GetProperty("totals").GetProperty("opencode_tokens").GetInt32(),
            all.GetProperty("totals").GetProperty("opencode_tasks").GetInt32(), all.GetProperty("totals").GetProperty("cost").GetDouble()));

        var one = (await host.GetAsync($"/api/usage?period=month&project={Key(_one)}")).Json;
        Assert.Equal("month", one.GetProperty("period").GetString());
        var row = Assert.Single(one.GetProperty("rows").EnumerateArray());
        Assert.Equal("a · review", row.GetProperty("tasks")[0].GetProperty("label").GetString());
        Assert.Equal(2, one.GetProperty("projects").GetArrayLength());  // the filter still lists every project

        var none = (await host.GetAsync("/api/usage?period=all&project=0123456789")).Json;
        Assert.Equal(0, none.GetProperty("rows").GetArrayLength());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, none.GetProperty("since").ValueKind);
    }

    [Fact]
    public async Task Daily_days_are_clamped_and_default_to_30()
    {
        await using var host = await StartAsync();

        Assert.Equal(30, (await host.GetAsync("/api/daily?days=abc")).Json.GetProperty("days").GetInt32());
        Assert.Equal(365, (await host.GetAsync("/api/daily?days=9999")).Json.GetProperty("days").GetInt32());
        Assert.Equal(1, (await host.GetAsync("/api/daily?days=-5")).Json.GetProperty("days").GetInt32());
    }

    [Fact]
    public async Task The_transcript_route_is_gone()
    {
        var tools = new FakeTools();
        await using var host = await StartAsync(tools);

        Assert.Equal(HttpStatusCode.NotFound, (await GetWithToken(host, $"/api/transcript?project={Key(_one)}&id=a&sid=p1")).Status);
    }

    [Fact]
    public async Task Without_the_tools_the_chat_interface_is_404()
    {
        await using var host = await StartAsync();
        const string none = "this panel shows no chat interface";

        LocalAssert.Error(await host.GetAsync("/app-preview"), HttpStatusCode.NotFound, none);
        LocalAssert.Error(await host.GetAsync("/app-data"), HttpStatusCode.NotFound, none);
    }

    [Fact]
    public async Task Script_log_needs_the_panel_token_and_gives_the_end_of_the_log()
    {
        var cfgPath = Path.Combine(_one.Root, ".aiflow", "config.json");
        var cfg = AiflowJson.Read(cfgPath) as JsonObject ?? [];
        cfg["after_merge"] = new JsonArray("deploy", "notify");
        AiflowJson.Write(cfgPath, cfg);
        Save(_one.Store, NewTask("a", "merged", new JsonObject
        {
            ["after_merge"] = new JsonObject
            {
                ["wanted"] = "x",
                ["scripts"] = new JsonArray(
                    new JsonObject { ["cmd"] = "deploy", ["status"] = "ok" },
                    new JsonObject { ["cmd"] = "notify", ["status"] = "failed" }),
            },
        }));
        var logs = Path.Combine(_one.Store.Runs, "a", "after_merge");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "0.log"), new string('x', 300_000) + "tail-end");
        await using var host = await StartAsync();
        var ok = $"/api/script_log?project={Key(_one)}&id=a&hook=after_merge&index=";

        Assert.Equal(HttpStatusCode.Forbidden, (await GetWithToken(host, ok + "0", token: null)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetWithToken(host, ok + "0", token: "wrong")).Status);

        var log = (await GetWithToken(host, ok + "0")).Json;
        Assert.True(log.GetProperty("truncated").GetBoolean());
        Assert.EndsWith("tail-end", log.GetProperty("text").GetString());
        Assert.Equal((200 * 1024, 300_008L, "ok"),
            (log.GetProperty("text").GetString()!.Length, log.GetProperty("size").GetInt64(), log.GetProperty("status").GetString()));

        var missing = await GetWithToken(host, ok + "1");
        Assert.Equal(HttpStatusCode.OK, missing.Status);
        Assert.Equal(("", true, "failed"), (missing.Json.GetProperty("text").GetString(), missing.Json.GetProperty("missing").GetBoolean(),
            missing.Json.GetProperty("status").GetString()));

        foreach (var bad in new[] { ok + "5", ok + "-1", $"/api/script_log?project={Key(_one)}&id=zzz&hook=after_merge&index=0",
            $"/api/script_log?project={Key(_one)}&id=a&hook=other&index=0", "/api/script_log?project=0123456789&id=a&hook=after_merge&index=0" })
        {
            LocalAssert.Error(await GetWithToken(host, bad), HttpStatusCode.NotFound, "the task has no such script");
        }
    }

    [Fact]
    public async Task Version_runs_get_version_of_the_panel()
    {
        var target = new FakeTarget();
        await using var host = await StartAsync(target: target);

        var reply = await host.GetAsync("/api/version");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("""{"action":"get_version"}""", Assert.Single(target.Bodies));
    }

    [Fact]
    public async Task Chat_preview_page_follows_the_language()
    {
        var tools = new FakeTools { AppPage = "<script>x()</script>" };
        await using var host = await StartAsync(tools);

        var page = (await host.GetAsync("/app-preview?view=usage&project=k&days=7")).Body;
        Assert.Contains("<html lang=\"en\">", page, StringComparison.Ordinal);
        Assert.Contains("chat interface preview", page, StringComparison.Ordinal);
        Assert.DoesNotContain("__NOTE__", page, StringComparison.Ordinal);
        Assert.Contains("view = \"usage\", args = {\"project\": \"k\", \"days\": \"7\"};", page, StringComparison.Ordinal);
        // the interface is a JS string: its </script> does not close the script of the page
        Assert.Contains("f.srcdoc = \"<script>x()<\\/script>\";", page, StringComparison.Ordinal);

        Environment.SetEnvironmentVariable("AIFLOW_LANG", "ru");
        Lang.Forget();
        var ru = (await host.GetAsync("/app-preview")).Body;
        Assert.Contains("<html lang=\"ru\">", ru, StringComparison.Ordinal);
        Assert.Contains("просмотр интерфейса для чата", ru, StringComparison.Ordinal);
        Assert.Contains("view = \"tasks\", args = {};", ru, StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_data_gives_the_result_of_the_tool_of_the_view()
    {
        var tools = new FakeTools();
        await using var host = await StartAsync(tools);

        var usage = await host.GetAsync("/app-data?view=usage&scope=all&days=30&project=");
        var tasks = await host.GetAsync("/app-data?view=other");

        Assert.Equal(HttpStatusCode.OK, usage.Status);
        Assert.Equal("aiflow_usage", usage.Json.GetProperty("structuredContent").GetProperty("tool").GetString());
        Assert.Equal([("aiflow_usage", """{"scope":"all","days":"30"}"""), ("aiflow_tasks", "{}")], tools.Calls);
        Assert.Equal("aiflow_tasks", tasks.Json.GetProperty("structuredContent").GetProperty("tool").GetString());
    }
}
