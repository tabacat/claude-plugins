using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Server.Auth;
using Aiflow.Server.Nodes;
using Aiflow.Server.Panel;
using Aiflow.Server.Panel.Demo;
using Aiflow.Server.Tests.Nodes;

namespace Aiflow.Server.Tests.Panel;

public sealed partial class PanelTests : IDisposable
{
    private readonly NodeTestHost _host = new();

    public void Dispose() => _host.Dispose();

    /// <summary>An icon or a manifest of the panel (<c>Aiflow.Web/Panel/web/*</c>), copied next to the tests.</summary>
    private static string PluginFile(string path) => Path.Combine(AppContext.BaseDirectory, "plugin", path);

    [GeneratedRegex("<script\\b[^>]*>")]
    private static partial Regex ScriptTag();

    [GeneratedRegex("nonce-([^']+)'")]
    private static partial Regex CspNonce();

    [Fact]
    public async Task Anonymous_page_goes_to_oidc()
    {
        using var client = _host.App.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
        });

        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(AiflowFactory.AuthorizationEndpoint, response.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task User_without_group_gets_403()
    {
        using var client = _host.HttpsClient();
        (await client.GetAsync("/test/signin?user=eve&groups=other")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Allowed_user_gets_page_with_all_placeholders_replaced()
    {
        using var user = await _host.UserAsync(antiforgery: false);
        var response = await user.GetAsync("/");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("__AIFLOW_", html, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"aiflow-mode\" content=\"server\" />", html, StringComparison.Ordinal);
        Assert.Contains("<html lang=\"en\">", html, StringComparison.Ordinal);

        // The page token is a valid antiforgery request token: the API accepts it.
        var pageToken = System.Net.WebUtility.HtmlDecode(
            Regex.Match(html, "name=\"aiflow-token\" content=\"([^\"]*)\"").Groups[1].Value);
        Assert.NotEmpty(pageToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/logout");
        request.Headers.Add(AuthSetup.AntiforgeryHeader, pageToken);
        Assert.NotEqual(HttpStatusCode.BadRequest, (await user.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Page_language_follows_the_option()
    {
        using var host = new NodeTestHost(configure: b => b.UseSetting("Aiflow:Lang", "ru"));
        using var user = await host.UserAsync();

        var html = await user.GetStringAsync("/");

        Assert.Contains("<html lang=\"ru\">", html, StringComparison.Ordinal);
        var manifest = await (await host.Client.GetAsync("/manifest.webmanifest")).Content.ReadAsByteArrayAsync();
        Assert.Equal(await File.ReadAllBytesAsync(PluginFile("web/manifest.ru.webmanifest")), manifest);
    }

    [Fact]
    public async Task Csp_nonce_is_fresh_and_equals_every_script_nonce()
    {
        using var user = await _host.UserAsync();

        var nonces = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            var response = await user.GetAsync("/");
            var html = await response.Content.ReadAsStringAsync();
            var csp = response.Headers.GetValues("Content-Security-Policy").Single();
            var nonce = CspNonce().Match(csp).Groups[1].Value;

            Assert.NotEmpty(nonce);
            Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
            Assert.Contains("script-src 'nonce-" + nonce + "';", csp, StringComparison.Ordinal);
            // the avatars of the owners of the repositories
            Assert.Contains("img-src 'self' data: https://github.com https://avatars.githubusercontent.com;", csp, StringComparison.Ordinal);
            // the server serves no service worker: its CSP has no worker rule
            Assert.DoesNotContain("worker-src", csp, StringComparison.Ordinal);
            // the preview of the interface is on the machine of the task only
            Assert.DoesNotContain("frame-src", csp, StringComparison.Ordinal);
            var scripts = ScriptTag().Matches(html);
            Assert.NotEmpty(scripts);
            foreach (Match script in scripts)
            {
                Assert.Contains($"nonce=\"{nonce}\"", System.Net.WebUtility.HtmlDecode(script.Value), StringComparison.Ordinal);
            }

            nonces.Add(nonce);
        }

        Assert.NotEqual(nonces[0], nonces[1]);
    }

    [Fact]
    public async Task Page_contains_no_node_token_or_hash()
    {
        using var node = new TestNode();
        var token = await _host.ApprovedTokenAsync(node);
        using var user = await _host.UserAsync();

        var html = await user.GetStringAsync("/");

        Assert.DoesNotContain(token, html, StringComparison.Ordinal);
        Assert.DoesNotContain(NodeKey.HashToken(token), html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/api/state", true)]
    [InlineData("/node/v1/ping", false)]
    [InlineData("/healthz", false)]
    [InlineData("/assets/missing.js", false)]
    [InlineData("/licenses/OFL-Inter.txt", false)]
    [InlineData("/", true)]
    [InlineData("/no-such-page", false)]
    public async Task Security_headers_are_on_every_response(string path, bool signedIn)
    {
        using var user = await _host.UserAsync();
        var client = signedIn ? user : _host.Client;

        var response = await client.GetAsync(path);

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
    }

    [Fact]
    public async Task Protocol_error_carries_security_headers()
    {
        using var client = _host.App.CreateClient();

        var response = await client.GetAsync("/node/v1/ping");

        Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
        Assert.True(response.Headers.Contains("X-Frame-Options"));
    }

    [Theory]
    [InlineData("/manifest.webmanifest", "web/manifest.en.webmanifest", "application/manifest+json")]
    [InlineData("/icon-192.png", "web/icon-192.png", "image/png")]
    [InlineData("/icon-512.png", "web/icon-512.png", "image/png")]
    public async Task Pwa_files_are_anonymous_and_equal_to_the_plugin_files(string path, string file, string type)
    {
        using var client = _host.App.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(type, response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("max-age=86400", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.Equal(await File.ReadAllBytesAsync(PluginFile(file)), await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Hub_has_no_terminal_routes()
    {
        using var user = await _host.UserAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/api/terminals")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/api/terminal/abc/ws")).StatusCode);
        // the torn-off console window and the window of the preview are pages of the local panel only
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/terminal/abc")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/preview")).StatusCode);
    }

    [Fact]
    public void Rows_demo_scenario_has_a_task_in_every_state_of_the_design()
    {
        Assert.Contains("rows", DemoFixture.Names);
        var state = DemoFixture.State(DemoFixture.RowsName, DateTimeOffset.UtcNow);
        var tasks = state["projects"]!.AsArray()[0]!["tasks"]!.AsArray();
        var states = tasks.Select(t => (string)t!["state"]!).ToHashSet();

        Assert.Superset(new HashSet<string> { "in_progress", "plan_review", "needs_human", "new", "in_review", "discussing", "merged", "cancelled" }, states);
    }

    [Fact]
    public void Demo_daily_answers_the_asked_period_and_the_share_of_one_project()
    {
        var now = DateTimeOffset.UtcNow;

        var week = DemoFixture.Daily("board", 7, string.Empty, now);
        var quarter = DemoFixture.Daily("board", 90, string.Empty, now);
        var shop = DemoFixture.Daily("board", 7, "shop-api", now);
        var unknown = DemoFixture.Daily("board", 7, "no-such-project", now);

        Assert.Equal(7, week["rows"]!.AsArray().Count);
        Assert.Equal(90, quarter["rows"]!.AsArray().Count);
        Assert.Equal(7, (int)week["days"]!);
        static double Cost(JsonObject d) => d["rows"]!.AsArray().Sum(r => r!["cost"]!.AsObject().Sum(c => (double)c.Value!));
        Assert.True(Cost(shop) < Cost(week) && Cost(shop) > 0);
        Assert.Equal(Cost(week), Cost(unknown), 6);
    }

    [Fact]
    public void Demo_board_projects_have_stats_with_stages()
    {
        var projects = DemoFixture.State("board", DateTimeOffset.UtcNow)["projects"]!.AsArray().OfType<JsonObject>().ToList();

        Assert.NotEmpty(projects);
        Assert.All(projects, p =>
        {
            var stats = Assert.IsType<JsonObject>(p["stats"]);
            Assert.True((int)stats["tasks"]! > 0);
            Assert.NotEmpty(stats["stages"]!.AsArray());
        });
        var shop = projects.Single(p => (string)p["key"]! == "shop-api")["stats"]!;
        Assert.Contains(shop["stages"]!.AsArray(), s => (string)s!["state"]! == "needs_human");
        Assert.NotEmpty(shop["human"]!["codes"]!.AsArray());
    }

    [Fact]
    public async Task Service_worker_is_not_served()
    {
        using var user = await _host.UserAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/sw.js")).StatusCode);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("EN")]
    public void Start_fails_on_invalid_lang(string lang)
    {
        var error = Assert.ThrowsAny<Exception>(
            () => new NodeTestHost(configure: b => b.UseSetting("Aiflow:Lang", lang)));

        Assert.Contains("Aiflow:Lang", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Files_of_the_page_are_anonymous_and_cached_for_ever() => await PanelFiles.AssertServedAsync(_host.Client);

    [Theory]
    [InlineData("/assets/missing.js")]
    [InlineData("/assets/index.html")]
    [InlineData("/assets/..%2Findex.html")]
    [InlineData("/assets/fonts/inter.woff2")]
    [InlineData("/licenses/missing.txt")]
    public async Task Unknown_and_nested_names_are_not_found(string path) =>
        Assert.Equal(HttpStatusCode.NotFound, (await _host.Client.GetAsync(path)).StatusCode);

    [Theory]
    [MemberData(nameof(PanelFiles.OldPaths), MemberType = typeof(PanelFiles))]
    public async Task Paths_of_the_old_page_are_gone(string path)
    {
        using var user = await _host.UserAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync(path)).StatusCode);
    }

    [Theory]
    [InlineData("__AIFLOW_MODE__")]
    [InlineData("__AIFLOW_TOKEN__")]
    [InlineData("__AIFLOW_LANG__")]
    [InlineData("__AIFLOW_NONCE__")]
    [InlineData("__AIFLOW_TERMINAL__")]
    public void Start_fails_when_the_page_has_no_placeholder(string missing)
    {
        var assets = PanelAssets.Load("en");
        var template = assets.Template.Replace(missing, "x", StringComparison.Ordinal);

        var error = Assert.Throws<InvalidOperationException>(() => PanelAssets.Check(template, assets.Assets));

        Assert.Contains(missing, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Start_fails_when_any_file_of_the_page_is_not_embedded()
    {
        var assets = PanelAssets.Load("en");
        // the script, the styles, the fonts and the terminal part that loads later
        Assert.Contains(assets.Assets.Keys, name => name.StartsWith("xterm-", StringComparison.Ordinal) && name.EndsWith(".js", StringComparison.Ordinal));

        foreach (var missing in assets.Assets.Keys)
        {
            var rest = assets.Assets.Where(asset => asset.Key != missing).ToDictionary(StringComparer.Ordinal);

            var error = Assert.Throws<InvalidOperationException>(() => PanelAssets.Check(assets.Template, rest));

            Assert.Contains(missing, error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("a.js", "const later = [\"assets/gone.css\"];")]
    [InlineData("a.js", "import(`./gone.css`)")]
    [InlineData("a.css", "@font-face { src: url(/assets/gone.css) }")]
    public void Start_fails_when_a_file_refers_to_one_that_is_not_embedded(string name, string text)
    {
        var assets = new Dictionary<string, byte[]> { [name] = Encoding.UTF8.GetBytes(text) };
        const string Page = "__AIFLOW_MODE__ __AIFLOW_TOKEN__ __AIFLOW_LANG__ __AIFLOW_NONCE__ __AIFLOW_TERMINAL__";

        var error = Assert.Throws<InvalidOperationException>(() => PanelAssets.Check(Page, assets));

        Assert.Contains($"gone.css ({name})", error.Message, StringComparison.Ordinal);
    }
}
