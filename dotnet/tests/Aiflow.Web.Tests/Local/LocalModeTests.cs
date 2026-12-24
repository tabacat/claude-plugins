using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Server.Data;
using Aiflow.Server.Modes;
using Aiflow.Server.Tests.Panel;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Local;

[Collection(LocalCollection.Name)]
public sealed partial class LocalModeTests() : LocalCase("ru")
{
    [GeneratedRegex("<script\\b[^>]*>")]
    private static partial Regex ScriptTag();

    [GeneratedRegex("nonce-([^']+)'")]
    private static partial Regex CspNonce();

    [Fact]
    public async Task Files_of_the_page_are_served_without_the_token()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        await PanelFiles.AssertServedAsync(host.Client);
        Assert.Equal(HttpStatusCode.NotFound, (await host.BrowseAsync("/assets/missing.js")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await host.BrowseAsync("/licenses/missing.txt")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await host.GetAsync("/assets/..%2Findex.html")).Status);
    }

    [Theory]
    [MemberData(nameof(PanelFiles.OldPaths), MemberType = typeof(PanelFiles))]
    public async Task Paths_of_the_old_page_are_gone(string path)
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        Assert.Equal(HttpStatusCode.NotFound, (await host.GetAsync(path)).Status);
    }

    [Fact]
    public async Task State_lists_the_projects_of_every_source_in_order()
    {
        await using var host = await LocalHost.StartAsync(s =>
        {
            s.AddSingleton<IProjectSource>(new FakeSource("a", "b"));
            s.AddSingleton<IProjectSource>(new FakeSource("c"));
            s.AddSingleton<IActionTarget>(new FakeTarget());
        });

        var reply = await host.GetAsync("/api/state");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var state = reply.Json;
        Assert.Equal(["version", "lang", "service", "now", "node", "limits", "project_groups", "projects"],
            state.EnumerateObject().Select(p => p.Name));
        Assert.Equal(0, state.GetProperty("project_groups").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("node").ValueKind);
        Assert.Equal(JsonValueKind.Null, state.GetProperty("limits").ValueKind);
        Assert.Equal(BuildInfo.Version, state.GetProperty("version").GetString()); // numeric, also for a dev build
        Assert.Equal("ru", state.GetProperty("lang").GetString());
        Assert.True(state.GetProperty("service").GetBoolean());
        Assert.NotNull(Time.ParseIso(state.GetProperty("now").GetString()));
        Assert.Equal(["a", "b", "c"], state.GetProperty("projects").EnumerateArray().Select(p => p.GetProperty("key").GetString()));
    }

    private sealed class FakeNode(System.Text.Json.Nodes.JsonNode? info) : IPanelNode
    {
        public System.Text.Json.Nodes.JsonNode? Info() => info?.DeepClone();
    }

    private sealed class BrokenNode : IPanelNode
    {
        public System.Text.Json.Nodes.JsonNode? Info() => throw new IOException("status.json");
    }

    [Fact]
    public async Task State_carries_the_node_of_this_machine()
    {
        await using var host = await LocalHost.StartAsync(s =>
        {
            s.AddSingleton<IProjectSource>(new FakeSource("a"));
            s.AddSingleton<IActionTarget>(new FakeTarget());
            s.AddSingleton<IPanelNode>(new FakeNode(new System.Text.Json.Nodes.JsonObject
            {
                ["origin"] = "https://hub.example",
                ["status"] = "approved",
                ["text"] = "сервер https://hub.example: подключена",
            }));
        });

        var node = (await host.GetAsync("/api/state")).Json.GetProperty("node");

        Assert.Equal(("https://hub.example", "approved", "сервер https://hub.example: подключена"),
            (node.GetProperty("origin").GetString(), node.GetProperty("status").GetString(), node.GetProperty("text").GetString()));
    }

    [Fact]
    public async Task Broken_node_files_do_not_break_the_state()
    {
        await using var host = await LocalHost.StartAsync(s =>
        {
            s.AddSingleton<IProjectSource>(new FakeSource("a"));
            s.AddSingleton<IActionTarget>(new FakeTarget());
            s.AddSingleton<IPanelNode>(new BrokenNode());
        });

        var reply = await host.GetAsync("/api/state");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(JsonValueKind.Null, reply.Json.GetProperty("node").ValueKind);
    }

    private sealed class FakeLimits(Func<System.Text.Json.Nodes.JsonNode?> limits) : Aiflow.Server.Panel.IPanelLimits
    {
        public System.Text.Json.Nodes.JsonNode? Limits() => limits();
    }

    [Fact]
    public async Task State_of_the_service_carries_the_limits_and_a_broken_source_is_null()
    {
        await using var host = await LocalHost.StartAsync(s =>
        {
            s.AddSingleton<IProjectSource>(new FakeSource("a"));
            s.AddSingleton<IActionTarget>(new FakeTarget());
            s.AddSingleton<Aiflow.Server.Panel.IPanelLimits>(new FakeLimits(() => new System.Text.Json.Nodes.JsonObject
            {
                ["warn_percent"] = 90,
                ["providers"] = new System.Text.Json.Nodes.JsonArray(),
            }));
        });

        var limits = (await host.GetAsync("/api/state")).Json.GetProperty("limits");

        Assert.Equal(90, limits.GetProperty("warn_percent").GetInt32());

        await using var broken = await LocalHost.StartAsync(s =>
        {
            s.AddSingleton<IProjectSource>(new FakeSource("a"));
            s.AddSingleton<IActionTarget>(new FakeTarget());
            s.AddSingleton<Aiflow.Server.Panel.IPanelLimits>(new FakeLimits(() => throw new IOException("claude.json")));
        });

        var reply = await broken.GetAsync("/api/state");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(JsonValueKind.Null, reply.Json.GetProperty("limits").ValueKind);
    }

    [Fact]
    public async Task State_of_aiflow_ui_without_the_service_has_no_limits()
    {
        await using var host = await LocalHost.StartAsync(s =>
        {
            s.AddSingleton<IProjectSource>(new FakeSource("a"));
            s.AddSingleton<IActionTarget>(new FakeTarget());
        }, service: false);

        var state = (await host.GetAsync("/api/state")).Json;

        Assert.False(state.TryGetProperty("limits", out _));
    }

    [Fact]
    public async Task State_carries_the_groups_of_the_machine_cut_to_the_projects_it_lists()
    {
        File.WriteAllText(GlobalSettings.ConfigPath(), """
            {"project_groups": [
              {"id": "g00000001", "name": "Shop", "keys": ["a", "b", "offline"], "collapsed": true},
              {"id": "g00000002", "name": "Other", "keys": ["c", "offline-2"]}
            ]}
            """);
        await using var host = await LocalHost.StartAsync(s =>
        {
            s.AddSingleton<IProjectSource>(new FakeSource("a", "b", "c"));
            s.AddSingleton<IActionTarget>(new FakeTarget());
        });

        var groups = (await host.GetAsync("/api/state")).Json.GetProperty("project_groups").EnumerateArray().ToList();

        var group = Assert.Single(groups);
        Assert.Equal(("g00000001", "Shop", true), (group.GetProperty("id").GetString(), group.GetProperty("name").GetString(),
            group.GetProperty("collapsed").GetBoolean()));
        Assert.Equal(["a", "b"], group.GetProperty("keys").EnumerateArray().Select(k => k.GetString()));
        Assert.Contains("offline-2", File.ReadAllText(GlobalSettings.ConfigPath()), StringComparison.Ordinal); // the file keeps them
    }

    [Fact]
    public async Task Action_with_the_token_goes_to_the_target()
    {
        var target = new FakeTarget();
        await using var host = await LocalHost.StartAsync(new FakeSource(), target);

        var reply = await host.ActionAsync("""{"action": "tick", "project": "p"}""");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.True(reply.Json.GetProperty("ok").GetBoolean());
        Assert.Equal("""{"action": "tick", "project": "p"}""", Assert.Single(target.Bodies));
    }

    [Fact]
    public async Task Action_without_the_right_token_is_403_and_never_reaches_the_target()
    {
        var target = new FakeTarget();
        await using var host = await LocalHost.StartAsync(new FakeSource(), target);

        foreach (var token in new[] { null, string.Empty, "wrong", LocalHost.Token + "x", LocalHost.Token.ToUpperInvariant() })
        {
            var reply = await host.ActionAsync("""{"action": "tick"}""", token);
            LocalAssert.Error(reply, HttpStatusCode.Forbidden, "forbidden");
        }

        Assert.Empty(target.Bodies);
    }

    [Fact]
    public async Task Foreign_host_is_403_json_on_the_api_and_text_elsewhere()
    {
        var target = new FakeTarget();
        await using var host = await LocalHost.StartAsync(new FakeSource("a"), target);

        LocalAssert.Error(await host.GetAsync("/api/state", host: "evil.example"), HttpStatusCode.Forbidden, "forbidden");
        LocalAssert.Error(
            await host.SendAsync(HttpMethod.Post, "/api/action", """{"action": "tick"}""", host: "attacker.test:80"),
            HttpStatusCode.Forbidden, "forbidden");

        var page = await host.GetAsync("/", host: "127.0.0.1.evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, page.Status);
        Assert.Equal("forbidden", page.Body);
        Assert.StartsWith("text/plain", page.Response.Content.Headers.ContentType!.ToString(), StringComparison.Ordinal);
        Assert.Empty(target.Bodies);

        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/api/state", host: "localhost:1")).Status);
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/api/state", host: "127.0.0.1")).Status);
    }

    [Theory]
    [InlineData("/node/v1/ping")]
    [InlineData("/node/v1/commands")]
    [InlineData("/api/nodes")]
    [InlineData("/api/nodes/abc/approve")]
    [InlineData("/api/audit")]
    [InlineData("/api/commands/00000000-0000-0000-0000-000000000000")]
    [InlineData("/api/session")]
    [InlineData("/healthz")]
    [InlineData("/signin-oidc")]
    public async Task Hub_routes_do_not_exist(string path)
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        Assert.Equal(HttpStatusCode.NotFound, (await host.GetAsync(path)).Status);
    }

    [Fact]
    public async Task Unknown_api_path_is_404_json()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        LocalAssert.Error(await host.GetAsync("/api/nothing"), HttpStatusCode.NotFound, "not found");
        LocalAssert.Error(await host.SendAsync(HttpMethod.Post, "/api/nothing", "{}"), HttpStatusCode.NotFound, "not found");
    }

    [Fact]
    public async Task No_database_and_no_sign_in_are_registered()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        Assert.Null(host.App.Services.GetService<AiflowDbContext>());
        var schemes = host.App.Services.GetService<IAuthenticationSchemeProvider>();
        if (schemes is not null)
        {
            Assert.Empty(await schemes.GetAllSchemesAsync());
        }
    }

    [Fact]
    public async Task Page_has_the_token_the_local_mode_and_the_language_of_this_machine()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        var reply = await host.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("text/html; charset=utf-8", reply.Response.Content.Headers.ContentType!.ToString());
        Assert.Contains("no-store", reply.Response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.Equal("nosniff", reply.Response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.DoesNotContain("__AIFLOW_", reply.Body, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"aiflow-mode\" content=\"local\" />", reply.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"aiflow-token\" content=\"{LocalHost.Token}\"", reply.Body, StringComparison.Ordinal);
        Assert.Contains("<html lang=\"ru\">", reply.Body, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"aiflow-terminal\" content=\"\" />", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Terminal_window_page_is_the_panel_page_with_the_terminal_id()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        var reply = await host.GetAsync("/terminal/abc");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("text/html; charset=utf-8", reply.Response.Content.Headers.ContentType!.ToString());
        Assert.Contains("no-store", reply.Response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("__AIFLOW_", reply.Body, StringComparison.Ordinal);
        Assert.Contains($"name=\"aiflow-token\" content=\"{LocalHost.Token}\"", reply.Body, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"aiflow-terminal\" content=\"abc\" />", reply.Body, StringComparison.Ordinal);
        Assert.StartsWith("default-src 'self'; script-src 'nonce-",
            reply.Response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Terminal_window_id_is_html_encoded()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        const string id = "\"><img src=x data-a='1'>";
        var reply = await host.GetAsync("/terminal/" + Uri.EscapeDataString(id));

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.DoesNotContain("<img src=x", reply.Body, StringComparison.Ordinal);
        var content = TerminalMeta().Match(reply.Body).Groups[1].Value;
        Assert.Equal(id, WebUtility.HtmlDecode(content));
    }

    [Fact]
    public async Task Preview_window_is_the_local_page_that_may_frame_a_local_app()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        var reply = await host.GetAsync("/preview?project=p&task=t&name=preview");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Contains($"name=\"aiflow-token\" content=\"{LocalHost.Token}\"", reply.Body, StringComparison.Ordinal);
        Assert.Equal(string.Empty, TerminalMeta().Match(reply.Body).Groups[1].Value);
        Assert.Contains("; frame-src http://localhost:*; ",
            reply.Response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
    }

    [GeneratedRegex("<meta name=\"aiflow-terminal\" content=\"([^\"]*)\" />")]
    private static partial Regex TerminalMeta();

    [Fact]
    public async Task Terminal_window_links_its_files_from_the_root_and_checks_the_host()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        var page = (await host.GetAsync("/terminal/abc")).Body;
        var links = Regex.Matches(page, "(?:src|href)=\"([^\"]*)\"").Select(match => match.Groups[1].Value).ToList();
        Assert.NotEmpty(links);
        foreach (var link in links)
        {
            Assert.StartsWith("/", link, StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.OK, (await host.BrowseAsync(link)).Status);
        }

        var foreign = await host.GetAsync("/terminal/abc", host: "evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, foreign.Status);
        Assert.Equal("forbidden", foreign.Body);
    }

    [Fact]
    public async Task Page_runs_under_the_local_csp_with_a_fresh_nonce()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        var nonces = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            var reply = await host.GetAsync("/");
            var csp = reply.Response.Headers.GetValues("Content-Security-Policy").Single();
            var nonce = CspNonce().Match(csp).Groups[1].Value;

            Assert.NotEmpty(nonce);
            Assert.Equal(
                $"default-src 'self'; script-src 'nonce-{nonce}'; worker-src 'self'; style-src 'self' 'unsafe-inline'; "
                + "img-src 'self' data: http://127.0.0.1:* https://github.com https://avatars.githubusercontent.com; connect-src 'self'; manifest-src 'self'; object-src 'none'; base-uri 'none'; "
                + "frame-src http://localhost:*; frame-ancestors 'none'",
                csp);
            var scripts = ScriptTag().Matches(reply.Body);
            Assert.NotEmpty(scripts);
            foreach (Match script in scripts)
            {
                // The attribute is HTML-encoded; the browser compares the decoded value.
                Assert.Contains($"nonce=\"{nonce}\"", WebUtility.HtmlDecode(script.Value), StringComparison.Ordinal);
            }

            nonces.Add(nonce);
        }

        Assert.NotEqual(nonces[0], nonces[1]);
    }

    [Fact]
    public async Task Pwa_files_are_served_without_the_token()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        var manifest = await host.BrowseAsync("/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, manifest.Status);
        Assert.Equal(
            await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "plugin", "web", "manifest.ru.webmanifest")),
            manifest.Body);
        Assert.Equal(HttpStatusCode.OK, (await host.BrowseAsync("/icon-192.png")).Status);
    }

    [Fact]
    public async Task Installable_app_texts_follow_the_language()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());
        var web = Path.Combine(AppContext.BaseDirectory, "plugin", "web");

        var offline = await host.BrowseAsync("/offline.html");
        Assert.Equal(HttpStatusCode.OK, offline.Status);
        Assert.Contains("<html lang=\"ru\">", offline.Body, StringComparison.Ordinal);
        Assert.Contains("<main lang=\"en\" hidden>", offline.Body, StringComparison.Ordinal);
        Assert.Contains("<main lang=\"ru\">", offline.Body, StringComparison.Ordinal);

        // the service changes its language: the next requests get the other one, without a restart
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");
        Lang.Forget();

        var manifest = await host.GetAsync("/manifest.webmanifest");
        Assert.Equal(await File.ReadAllTextAsync(Path.Combine(web, "manifest.en.webmanifest")), manifest.Body);
        Assert.True(manifest.Response.Headers.CacheControl?.NoStore, "the browser must not keep the manifest of the old language");
        offline = await host.GetAsync("/offline.html");
        Assert.Contains("<html lang=\"en\">", offline.Body, StringComparison.Ordinal);
        Assert.Contains("<main lang=\"ru\" hidden>", offline.Body, StringComparison.Ordinal);
        Assert.Contains("The aiflow service is not running", offline.Body, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', offline.Body);
    }

    [Fact]
    public async Task Service_worker_is_served_to_cache_the_offline_page()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        var worker = await host.BrowseAsync("/sw.js");

        Assert.Equal(HttpStatusCode.OK, worker.Status);
        Assert.StartsWith("const CACHE = \"aiflow-v2\";\n", worker.Body, StringComparison.Ordinal);
        Assert.Contains("caches.match(\"/offline.html\")", worker.Body, StringComparison.Ordinal);
        Assert.Contains("caches.delete(n)", worker.Body, StringComparison.Ordinal); // the page of an older version goes
    }

    [Fact]
    public async Task Server_listens_on_the_loopback_address_only()
    {
        await using var host = await LocalHost.StartAsync(new FakeSource(), new FakeTarget());

        Assert.NotEmpty(host.Addresses);
        foreach (var address in host.Addresses)
        {
            Assert.Equal("127.0.0.1", new Uri(address).Host);
        }
    }

    [Fact]
    public async Task Bad_json_is_400_with_the_parser_message()
    {
        var target = new FakeTarget();
        await using var host = await LocalHost.StartAsync(new FakeSource(), target);

        var reply = await host.ActionAsync("{not json");

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.False(string.IsNullOrWhiteSpace(reply.Error));
        Assert.Empty(target.Bodies);
    }

    [Fact]
    public async Task Large_body_and_any_json_value_reach_the_target()
    {
        var target = new FakeTarget();
        await using var host = await LocalHost.StartAsync(new FakeSource(), target);
        var big = JsonSerializer.Serialize(new { action = "amend", value = new string('x', 100 * 1024) });

        Assert.Equal(HttpStatusCode.OK, (await host.ActionAsync(big)).Status);
        Assert.Equal(HttpStatusCode.OK, (await host.ActionAsync("[1, 2]")).Status);
        Assert.Equal(HttpStatusCode.OK, (await host.ActionAsync(string.Empty)).Status);

        Assert.Equal([big, "[1, 2]", "{}"], target.Bodies);
    }

    [Fact]
    public async Task Settings_go_to_the_target_with_the_refresh_flag()
    {
        var target = new FakeTarget();
        await using var host = await LocalHost.StartAsync(new FakeSource(), target);

        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/api/settings?project=k&refresh=1")).Status);
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/api/settings?project=k")).Status);

        Assert.Equal([("k", true), ("k", false)], target.Settings);
    }
}
