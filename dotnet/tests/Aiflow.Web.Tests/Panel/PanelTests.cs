using System.Net;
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

    /// <summary>A panel file (<c>Aiflow.Web/Panel/ui.html</c>, <c>plugins/aiflow/web/*</c>), copied next to the tests.</summary>
    private static string PluginFile(string path) => Path.Combine(AppContext.BaseDirectory, "plugin", path);

    [GeneratedRegex("<script\\b[^>]*>")]
    private static partial Regex ScriptTag();

    [GeneratedRegex("nonce-([^']+)'")]
    private static partial Regex CspNonce();

    // the served page and every served style and module of it: for a string that must be nowhere in what the hub serves
    private static async Task<string> ServedWholeAsync(HttpClient client)
    {
        var whole = new System.Text.StringBuilder(await client.GetStringAsync("/"));
        foreach (var name in PanelFiles.Names())
        {
            whole.Append('\n').Append(await client.GetStringAsync("/" + name));
        }

        return whole.ToString();
    }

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
        using var client = _host.App.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
        });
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
        Assert.Contains("<meta name=\"aiflow-mode\" content=\"server\">", html, StringComparison.Ordinal);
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
    public async Task Page_is_the_current_ui_html()
    {
        // The node settings form came after the last vendored copy: the page is built from Aiflow.Web/Panel/ui.html.
        const string Marker = "id=\"nodeform\"";
        Assert.Contains(Marker, File.ReadAllText(PluginFile("ui.html")), StringComparison.Ordinal);
        using var user = await _host.UserAsync();

        var html = await user.GetStringAsync("/");

        Assert.Contains(Marker, html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Page_has_the_project_settings_modal_and_no_project_selector_in_the_tab()
    {
        using var user = await _host.UserAsync();

        var html = await user.GetStringAsync("/");
        var render = await user.GetStringAsync("/js/render.js");

        Assert.Contains("id=\"pset\"", html, StringComparison.Ordinal);
        // the gear stands in the project heading right after the folder icon, not among the queue buttons
        Assert.Contains("folderBtn(k)}${psBtn}</h2>", render, StringComparison.Ordinal);
        Assert.Contains("<div class=\"pacts\">${qbtn}${forget}</div>", render, StringComparison.Ordinal);
        Assert.Contains("data-psettings=\"${k}\"", render, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"rmproj\"", await ServedWholeAsync(user), StringComparison.Ordinal);
        // the window parts live inside the modal, after its opening tag; the options come from get_project_config
        var modal = html.IndexOf("id=\"pset\"", StringComparison.Ordinal);
        foreach (var id in new[] { "psttl", "psq", "psnav", "psbody", "psstatus", "psundo", "pssave" })
        {
            Assert.True(html.IndexOf($"id=\"{id}\"", StringComparison.Ordinal) > modal, id);
        }
    }

    [Fact]
    public async Task Project_settings_role_row_has_the_tool_segments_the_model_and_the_tools_fetch()
    {
        using var user = await _host.UserAsync();

        // the window (psettings.js) and its role row (prole.js)
        var js = await user.GetStringAsync("/js/psettings.js") + await user.GetStringAsync("/js/prole.js");
        var css = await user.GetStringAsync("/css/psettings.css");

        // a tool segment: its key, off when the CLI is not connected or cannot run the role, a vanished CLI stays shown
        Assert.Contains("data-tool=\"${esc(tc.key)}\"", js, StringComparison.Ordinal);
        Assert.Contains("aria-disabled=\"${off}\"", js, StringComparison.Ordinal);
        Assert.Contains("${off ? \" off\" : \"\"}", js, StringComparison.Ordinal);
        Assert.Contains("\" gone\"", js, StringComparison.Ordinal);
        Assert.Contains("появится с запуском сессий на других CLI", js, StringComparison.Ordinal);
        // clicks and arrow keys skip the off segments
        Assert.Contains("el.getAttribute(\"aria-disabled\") === \"true\"", js, StringComparison.Ordinal);
        Assert.Contains(".ps-seg[aria-disabled=\"false\"]", js, StringComparison.Ordinal);
        // a CLI without a model list: the model is typed; the note under the row names the CLIs to connect
        Assert.Contains("class=\"ps-in mono ps-mi\"", js, StringComparison.Ordinal);
        Assert.Contains("<p class=\"ps-off\">", js, StringComparison.Ordinal);
        // a cold detector cache: the window asks for the tools itself
        Assert.Contains("postAction({ action: \"get_tools\" })", js, StringComparison.Ordinal);
        foreach (var rule in new[] { ".ps-seg.off", ".ps-seg.gone", ".ps-mi", ".ps-off", ".ps-merr" })
        {
            Assert.Contains(rule, css, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Page_adds_and_removes_projects_through_dialogs_and_shows_ci_on_project_rows()
    {
        using var user = await _host.UserAsync();

        var html = await user.GetStringAsync("/");
        var render = await user.GetStringAsync("/js/render.js");
        var dialogs = await user.GetStringAsync("/js/dialogs.js");
        var columns = await user.GetStringAsync("/js/columns.js");

        // «+» at the heading of the list: hidden until the state says the panel is the service one
        Assert.Contains("<button type=\"button\" class=\"addp\" id=\"addproj\" hidden aria-label=\"Добавить проект\"", html, StringComparison.Ordinal);
        Assert.Contains("$(\"addproj\").hidden = !(s.service && !SERVER)", render, StringComparison.Ordinal);
        foreach (var id in new[] { "addp-dir", "addp-checks", "addp-name", "addp-base", "addp-par", "addp-pick" })
        {
            Assert.Contains($"id=\"{id}\"", dialogs, StringComparison.Ordinal);
        }

        Assert.Contains("action: \"probe_project\"", dialogs, StringComparison.Ordinal);
        Assert.Contains("action: \"add_project\"", dialogs, StringComparison.Ordinal);
        Assert.Contains("origin не задан — PR и CI не будут видны", dialogs, StringComparison.Ordinal);
        Assert.Contains("проект уже есть в службе", dialogs, StringComparison.Ordinal);
        // remove confirm: the sentence about working sessions only when there are some
        Assert.Contains("Убрать проект ${p.name} из службы?", dialogs, StringComparison.Ordinal);
        Assert.Contains("const now = n ? \" \" + T(`Сейчас в работе ${n} ${plRu(n, \"сессия\", \"сессии\", \"сессий\")}", dialogs, StringComparison.Ordinal);
        // the base CI chip in the project row of the left list, the PR CI chip in the first line of a step card
        // and the CD chip of the last merge right after it
        Assert.Contains("${rowCiChip(p)}${rowCdChip(p)}</span>${projBar(c)}", columns, StringComparison.Ordinal);
        Assert.Contains("<span class=\"sci\">${ciChip(me, t)}</span>", columns, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Project_groups_come_from_the_state_and_change_only_through_the_action()
    {
        using var user = await _host.UserAsync();

        var html = await user.GetStringAsync("/");
        var groups = await user.GetStringAsync("/js/groups.js");
        var columns = await user.GetStringAsync("/js/columns.js");
        var main = await user.GetStringAsync("/js/main.js");
        var shell = PanelFiles.Read("css/shell.css");

        // header: «Проекты», right after it «+», the sort select last; the header is a «leave» drop target
        var head = html.IndexOf("<div class=\"ph\" id=\"plisthead\">", StringComparison.Ordinal);
        var title = html.IndexOf("id=\"plistttl\"", head, StringComparison.Ordinal);
        var add = html.IndexOf("id=\"addproj\"", head, StringComparison.Ordinal);
        var sort = html.IndexOf("id=\"projsort\"", head, StringComparison.Ordinal);
        Assert.True(head > 0 && head < title && title < add && add < sort);
        Assert.Contains(".plist .ph h2 { font-size: 14px; font-weight: 600; margin: 0; flex: none; }", shell, StringComparison.Ordinal);
        Assert.Contains(".plist .ph .addp { margin-right: auto; }", shell, StringComparison.Ordinal);
        Assert.Contains("#plisthead", groups, StringComparison.Ordinal);
        Assert.Matches(@"initColumns\(\);\s*initGroups\(\);", main);

        // grips and group rows only when the state carries project_groups (the remote panel does not) and the panel is online
        Assert.Contains("return Array.isArray(s && s.project_groups) && !document.body.classList.contains(\"is-off\");", groups, StringComparison.Ordinal);
        Assert.Contains("const groups = groupsOf(s), grip = groupsOn(s)", columns, StringComparison.Ordinal);
        Assert.Contains("${grip ? gripHTML(p.key) : \"\"}", columns, StringComparison.Ordinal);
        Assert.Contains("draggable=\"true\" data-drag=", groups, StringComparison.Ordinal);
        // a selected group filters the steps and names itself in the scope switch
        Assert.Contains("T(`Группа «${g.name}»`, `Group “${g.name}”`)", columns, StringComparison.Ordinal);
        Assert.Contains("grp ? s.projects.filter(p => grp.keys.includes(p.key))", columns, StringComparison.Ordinal);

        // every change is the project_groups action; its answer replaces the groups of the state
        Assert.Contains("postAction({ action: \"project_groups\", ...body }, null)", groups, StringComparison.Ordinal);
        Assert.Contains("S.last.project_groups = r.project_groups", groups, StringComparison.Ordinal);
        foreach (var op in new[] { "join", "leave", "rename", "collapse" })
        {
            Assert.Contains($"op: \"{op}\"", groups, StringComparison.Ordinal);
        }

        // the drop target is a full ring, never a one-sided stripe
        Assert.Contains(".prow.drop, .pgroup.drop { background: var(--live-bg); box-shadow: inset 0 0 0 1.5px var(--link); }", shell, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"inset -?[1-9][\d.]*px 0", shell);
        var from = shell.IndexOf("/* группы проектов", StringComparison.Ordinal);
        var to = shell.IndexOf(".steps {", from, StringComparison.Ordinal);
        Assert.True(from > 0 && to > from);
        Assert.DoesNotContain("border-left", shell[from..to], StringComparison.Ordinal);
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
            // the server serves no service worker: its CSP has no worker rule (test_the_server_csp_has_no_worker_rule)
            Assert.DoesNotContain("worker-src", csp, StringComparison.Ordinal);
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
    [InlineData("/fonts/mona-sans-vf.woff2", false)]
    [InlineData("/js/main.js", false)]
    [InlineData("/css/base.css", false)]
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
    public async Task Every_plugin_font_file_is_served_anonymously_with_its_type_and_a_long_cache()
    {
        var files = Directory.GetFiles(PluginFile("web/fonts"));
        Assert.Contains(files, f => Path.GetFileName(f) == "mona-sans-vf.woff2");
        Assert.Contains(files, f => Path.GetFileName(f) == "inter-variable.woff2");
        Assert.Contains(files, f => Path.GetExtension(f) == ".txt");

        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var response = await _host.Client.GetAsync("/fonts/" + name);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var expectedType = Path.GetExtension(name) == ".woff2" ? "font/woff2" : "text/plain; charset=utf-8";
            Assert.Equal(expectedType, response.Content.Headers.ContentType!.ToString());
            Assert.Contains("public", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            Assert.Contains("max-age=2592000", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            Assert.Equal(await File.ReadAllBytesAsync(file), await response.Content.ReadAsByteArrayAsync());
        }
    }

    [Theory]
    [InlineData("/fonts/nope.woff2")]
    [InlineData("/fonts/..%2Fui.html")]
    [InlineData("/fonts/%2e%2e%2fui.html")]
    [InlineData("/fonts/..%5Cui.html")]
    [InlineData("/fonts/MONA-SANS-VF.WOFF2")]
    [InlineData("/fonts/")]
    public async Task Unknown_font_names_and_traversal_attempts_return_404(string path)
    {
        var response = await _host.Client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Every_vendor_file_is_served_anonymously_with_its_type()
    {
        var files = Directory.GetFiles(PluginFile("web/vendor"));
        Assert.Equal(["LICENSE-addon-fit.txt", "LICENSE-addon-webgl.txt", "LICENSE-xterm.txt", "addon-fit.js", "addon-webgl.js", "xterm.css", "xterm.js"],
            files.Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
        Assert.Contains("Permission is hereby granted, free of charge", File.ReadAllText(PluginFile("web/vendor/LICENSE-xterm.txt")), StringComparison.Ordinal);

        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            // raw control characters are written as \xNN escapes: the review refuses a diff that holds them
            Assert.DoesNotContain(await File.ReadAllBytesAsync(file), b => b is < 0x20 and not (0x09 or 0x0A or 0x0D) or 0x7F);
            var response = await _host.Client.GetAsync("/vendor/" + name);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var expectedType = Path.GetExtension(name) switch
            {
                ".js" => "text/javascript; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                _ => "text/plain; charset=utf-8",
            };
            Assert.Equal(expectedType, response.Content.Headers.ContentType!.ToString());
            Assert.Contains("max-age=86400", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            Assert.Equal(await File.ReadAllBytesAsync(file), await response.Content.ReadAsByteArrayAsync());
        }

        Assert.Equal(HttpStatusCode.NotFound, (await _host.Client.GetAsync("/vendor/nope.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _host.Client.GetAsync("/vendor/..%2Fui.html")).StatusCode);
    }

    [Fact]
    public async Task Every_style_and_module_is_served_anonymously_with_no_cache_and_an_etag()
    {
        await PanelFiles.AssertServedAsync(_host.Client, "/");
    }

    [Theory]
    [InlineData("/js/nope.js")]
    [InlineData("/css/nope.css")]
    [InlineData("/js/..%2Fui.html")]
    [InlineData("/js/%2e%2e%2fui.html")]
    [InlineData("/css/..%5Cui.html")]
    [InlineData("/js/..%2Fvendor%2Fxterm.js")]
    [InlineData("/js/MAIN.JS")]
    [InlineData("/css/main.js")]
    [InlineData("/js/base.css")]
    [InlineData("/js/")]
    [InlineData("/css/")]
    public async Task Unknown_style_and_module_names_and_traversal_attempts_return_404(string path)
    {
        var response = await _host.Client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public void Page_is_a_shell_that_links_its_styles_in_order_and_one_module_entry()
    {
        var page = PanelFiles.Read("ui.html");

        // the markup only: no inline style block and no inline script any more
        Assert.DoesNotContain("<style", page, StringComparison.Ordinal);
        Assert.Matches("<script type=\"module\" nonce=\"__AIFLOW_NONCE__\" src=\"js/main.js\"></script>\\s*</body>", page);
        foreach (Match script in ScriptTag().Matches(page))
        {
            Assert.Contains(" src=\"", script.Value, StringComparison.Ordinal);
        }

        // every style is linked once, in the order of the blocks of the old style element (the cascade), and no file is
        // larger than ~40 KB
        var links = Regex.Matches(page, "<link rel=\"stylesheet\" href=\"(css/[^\"]+)\">").Select(m => m.Groups[1].Value).ToList();
        string[] cascade = ["base", "controls", "shell", "console", "chat", "stats", "board", "bricks", "goals", "menus", "usage", "settings", "dialogs", "psettings", "window"];
        Assert.Equal(cascade.Select(n => $"css/{n}.css"), links);
        Assert.Equal(PanelFiles.Names().Where(n => n.StartsWith("css/", StringComparison.Ordinal)).Order(StringComparer.Ordinal),
            links.Order(StringComparer.Ordinal));
        foreach (var name in PanelFiles.Names().Append("ui.html"))
        {
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(PanelFiles.Read(name)) <= 40 * 1024, name);
        }
    }

    [Fact]
    public void Plugin_page_loads_xterm_and_the_terminal_font_from_its_own_folders()
    {
        var page = PanelFiles.Read("ui.html");
        var css = PanelFiles.Read("css/base.css");

        Assert.Contains("<link rel=\"stylesheet\" href=\"vendor/xterm.css\">", page, StringComparison.Ordinal);
        Assert.Contains("<script nonce=\"__AIFLOW_NONCE__\" src=\"vendor/xterm.js\"></script>", page, StringComparison.Ordinal);
        Assert.Contains("<script nonce=\"__AIFLOW_NONCE__\" src=\"vendor/addon-fit.js\"></script>", page, StringComparison.Ordinal);
        Assert.Contains("<script nonce=\"__AIFLOW_NONCE__\" src=\"vendor/addon-webgl.js\"></script>", page, StringComparison.Ordinal);
        // the style is served from css/: the fonts folder is its sibling
        Assert.Contains("url(\"../fonts/jetbrains-mono-latin-wght-normal.woff2\")", css, StringComparison.Ordinal);
        Assert.True(File.Exists(PluginFile("web/fonts/jetbrains-mono-latin-wght-normal.woff2")));
        Assert.True(File.Exists(PluginFile("web/fonts/OFL-JetBrainsMono.txt")));
    }

    [Fact]
    public async Task Hub_has_no_terminal_routes()
    {
        using var user = await _host.UserAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/api/terminals")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/api/terminal/abc/ws")).StatusCode);
        // the torn-off console window is a page of the local panel only
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/terminal/abc")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/terminal/vendor/xterm.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/terminal/js/main.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/terminal/css/base.css")).StatusCode);
    }

    [Fact]
    public void Coordinator_button_opens_the_home_chat_and_is_hidden_in_the_hub()
    {
        var page = PanelFiles.Read("ui.html");
        var core = PanelFiles.Read("js/core.js");
        var console = PanelFiles.Read("js/console.js");
        var consolePanel = PanelFiles.Read("js/console-panel.js");

        Assert.Contains("id=\"coordbtn\"", page, StringComparison.Ordinal);
        Assert.Contains("$(\"coordbtn\"), document.querySelector('.tabs [data-tab=\"stats\"]')]) el.hidden = true;", core,
            StringComparison.Ordinal);
        // the tab of the coordinator asks for the chat of the home folder, with no project
        Assert.Contains("postAction({ action: \"open_orchestrator\", home: true, target: \"panel\" })", console, StringComparison.Ordinal);
        Assert.Contains("project === CON_HOME ? \"h\"", console, StringComparison.Ordinal);
        // untrusted home: the trust step with its hint, polling of home_trusted and one automatic retry
        Assert.Contains("action: \"home_trusted\"", console, StringComparison.Ordinal);
        Assert.Contains("Claude Code ещё не доверяет папке aiflow", consolePanel, StringComparison.Ordinal);
        Assert.Contains("Claude Code does not trust the aiflow folder yet", consolePanel, StringComparison.Ordinal);
        Assert.Contains("if (d.trust)", console, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_page_has_five_sections_and_saves_the_machine_settings()
    {
        var page = PanelFiles.Read("ui.html");
        var settings = PanelFiles.Read("js/settings.js");

        // the nav: one button per card, the current one marked with aria-current
        foreach (var id in new[] { "st-gen", "st-ver", "st-tools", "st-def", "st-node", "st-con", "st-lim" })
        {
            Assert.Contains($"data-stsec=\"{id}\"", page, StringComparison.Ordinal);
            Assert.Contains($"<section class=\"st-card\" id=\"{id}\"", page, StringComparison.Ordinal);
        }

        Assert.Contains("b.setAttribute(\"aria-current\", b.dataset.stsec === id ? \"true\" : \"false\")", settings, StringComparison.Ordinal);
        // the machine settings need no project: read with get_machine_settings, saved each with its own action
        Assert.Contains("postAction({ action: \"get_machine_settings\" })", settings, StringComparison.Ordinal);
        foreach (var action in new[] { "set_session_open", "set_console_keep_tabs", "set_limits_warn_percent", "set_limits_pace_notify", "set_limits_on_exhausted", "set_tick_seconds", "set_claude_usage_poll", "set_update_channel" })
        {
            Assert.Contains($"saveMachine(\"{action}\"", settings, StringComparison.Ordinal);
        }

        // JSON types: a number for the threshold, booleans from the checkboxes
        Assert.Contains("\"limits_warn_percent\", Number(e.target.value)", settings, StringComparison.Ordinal);
        Assert.Contains("\"console_keep_tabs\", e.target.checked", settings, StringComparison.Ordinal);
        // the opencode key: a password field, sent once, never stored by the page
        Assert.Contains("id=\"stockeyin\" class=\"st-in\" type=\"password\"", page, StringComparison.Ordinal);
        Assert.Contains("postAction({ action: \"set_opencode_key\", value })", settings, StringComparison.Ordinal);
        var start = settings.IndexOf("function ocKeyForm(open)", StringComparison.Ordinal);
        var end = settings.IndexOf("finally { btn.disabled = false; }", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "the opencode key form code was not found");
        var keyCode = settings[start..end];
        Assert.Contains("$(\"stockeyin\").value = \"\";", keyCode, StringComparison.Ordinal);
        foreach (var leak in new[] { "localStorage", "sessionStorage", "console.", "innerHTML", "textContent = value" })
        {
            Assert.DoesNotContain(leak, keyCode, StringComparison.Ordinal);
        }
        // the server shows only the version: the machine cards and their nav items are hidden there
        Assert.Contains("for (const el of [$(\"st-gen\"), $(\"stnav-gen\"), $(\"st-tools\"), $(\"stnav-tools\"), $(\"st-def\"), $(\"stnav-def\"), $(\"st-node\"), $(\"stnav-node\"), $(\"st-con\"), $(\"stnav-con\"), $(\"st-lim\"), $(\"stnav-lim\")]) el.hidden = true;",
            PanelFiles.Read("js/core.js"), StringComparison.Ordinal);
    }

    [Fact]
    public void Coordinator_and_help_buttons_sit_on_top_of_the_project_list_not_in_the_header()
    {
        var page = PanelFiles.Read("ui.html");

        var plist = page.IndexOf("<aside class=\"plist\"", StringComparison.Ordinal);
        var plistEnd = page.IndexOf("</aside>", plist, StringComparison.Ordinal);
        var tools = page.IndexOf("<div class=\"tools\">", StringComparison.Ordinal);
        var toolsEnd = page.IndexOf("</header>", tools, StringComparison.Ordinal);
        Assert.True(plist > 0 && tools > 0);

        var left = page[plist..plistEnd];
        Assert.Contains("id=\"coordbtn\"", left, StringComparison.Ordinal);
        Assert.Contains("id=\"helpbtn\"", left, StringComparison.Ordinal);
        var header = page[tools..toolsEnd];
        Assert.DoesNotContain("id=\"coordbtn\"", header, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"helpbtn\"", header, StringComparison.Ordinal);
    }

    [Fact]
    public void Right_column_collapses_to_a_strip_that_is_remembered_and_keeps_the_consoles()
    {
        var page = PanelFiles.Read("ui.html");
        var columns = PanelFiles.Read("js/columns.js");
        var consoleCss = PanelFiles.Read("css/console.css");
        var shellCss = PanelFiles.Read("css/shell.css");

        // the collapse button ends the tab row; the strip has expand, steps with the waiting count and one button per console
        Assert.Contains("id=\"stepsrail\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"railbar\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"railexp\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"railsteps\"", page, StringComparison.Ordinal);
        Assert.Contains("data-railcon=", columns, StringComparison.Ordinal);
        // 44px strip at the wide layout; the column stays in the DOM, so the terminals keep running
        Assert.Contains("grid-template-columns: 312px minmax(0, 1fr) 44px;", consoleCss, StringComparison.Ordinal);
        // the shell follows the mockup: projects column 312px, header inset 24px, tab count and "+" drawn as in the mockup
        Assert.Contains(".split { display: grid; grid-template-columns: 312px minmax(0, 1fr) var(--steps-w, 384px);", shellCss, StringComparison.Ordinal);
        Assert.Contains("padding: 0 24px; }", shellCss, StringComparison.Ordinal);
        Assert.Contains("<svg class=\"pl\" viewBox=\"0 0 16 16\"", columns, StringComparison.Ordinal);
        // the tab strip colour is a theme token (it has a dark counterpart), and the 1366 drawer covers the header like the mockup
        Assert.Contains("background: var(--tabs-bg);", shellCss, StringComparison.Ordinal);
        Assert.Contains(".steps { position: fixed; top: 0; right: 0; bottom: 0;", shellCss, StringComparison.Ordinal);
        Assert.Contains(".split.rail .steps { display: none; }", consoleCss, StringComparison.Ordinal);
        // the column width follows whether consoles are open, not the active tab: console <-> current steps keeps the width
        Assert.Contains(".split.cons { grid-template-columns: 312px minmax(0, 1fr) var(--con-w, 760px); }", consoleCss, StringComparison.Ordinal);
        Assert.DoesNotContain(".split.con {", consoleCss, StringComparison.Ordinal);
        Assert.Contains("split.classList.toggle(\"cons\", CON.tabs.length > 0 || shown);", PanelFiles.Read("js/console-panel.js"), StringComparison.Ordinal);
        Assert.Contains("classList.contains(\"cons\") ? \"con\" : \"steps\"", PanelFiles.Read("js/boot.js"), StringComparison.Ordinal);
        // the state is remembered; storage failures are swallowed
        Assert.Contains("aiflow.stepsRail", columns, StringComparison.Ordinal);
        Assert.Matches(@"try\s*\{[^}]*localStorage\.getItem\(RAIL_KEY\)[^}]*\}\s*catch", columns);
        Assert.Matches(@"try\s*\{[^}]*localStorage\.setItem\(RAIL_KEY[^}]*\}\s*catch", columns);
        // opening a session from the board expands the column
        Assert.Matches(@"railSet\(false\);\s*return conOpen\(action", PanelFiles.Read("js/actions.js"));
        // the strip is not part of the torn-off console window
        Assert.Contains("html.conwin .railbar", PanelFiles.Read("css/window.css"), StringComparison.Ordinal);
        // the steps/tabs switch sits on its own row above the tab strip; the strip shrinks tabs to a minimum width, then scrolls
        var ui = PanelFiles.Read("ui.html");
        Assert.Matches(@"id=""stepstab""[\s\S]*id=""ctabsmode""[\s\S]*id=""ctabs""", ui);
        Assert.Matches(@"\.steps \.ctabs \{[^}]*overflow-x: auto;", consoleCss);
        Assert.Matches(@"\.steps \.ctab \{[^}]*min-width: \d+px; max-width: \d+px;", consoleCss);
    }

    [Fact]
    public void Closing_the_last_console_tab_keeps_the_tabs_mode_and_the_tab_menu_exists()
    {
        var con = PanelFiles.Read("js/console.js");
        var panel = PanelFiles.Read("js/console-panel.js");
        var boot = PanelFiles.Read("js/boot.js");

        // the mode is remembered and only "Current steps" (conShow(null)) leaves it; removing the last tab does not reset the width
        Assert.Contains("mode: CON.mode", con, StringComparison.Ordinal);
        Assert.Contains("CON.mode = CON.active ? \"tabs\" : \"steps\";", con, StringComparison.Ordinal);
        Assert.Contains("if (CON.mode !== \"tabs\" && !CON.active) CON.wide = false;", con, StringComparison.Ordinal);
        Assert.Contains("(CON.active || CON.mode === \"tabs\") && conShow(null)", boot, StringComparison.Ordinal);
        // empty state in the tabs mode instead of the steps view
        Assert.Contains("No open sessions", panel, StringComparison.Ordinal);
        Assert.Contains("$(\"stepsbody\").hidden = shown;", panel, StringComparison.Ordinal);
        Assert.Contains("id=\"cempty\"", PanelFiles.Read("ui.html"), StringComparison.Ordinal);
        // the tab menu: close the other (not pinned) tabs, pin and unpin; a pinned tab is saved with the tabs
        var menu = PanelFiles.Read("js/console-menu.js");
        Assert.Contains("\"contextmenu\"", menu, StringComparison.Ordinal);
        Assert.Contains("data-cmenu=\"others\"", menu, StringComparison.Ordinal);
        Assert.Contains("pinned: !!c.pinned", con, StringComparison.Ordinal);
        Assert.Contains("c.key !== key && !c.pinned", menu, StringComparison.Ordinal);
    }

    [Fact]
    public void Step_card_opens_the_session_and_the_task_row_shows_one_brick()
    {
        var columns = PanelFiles.Read("js/columns.js");
        var bricks = PanelFiles.Read("js/bricks.js");
        var whole = PanelFiles.Whole();

        // the step name of the card is a button that opens the session chat (not in the hub)
        Assert.Contains("<button type=\"button\" class=\"sname slink\" data-act=\"open_session\"", columns, StringComparison.Ordinal);
        Assert.Contains("const chat = !SERVER && t.session && t.session.id;", columns, StringComparison.Ordinal);
        // the row has one brick, the current step (the last one of a closed task): no folds of passed or upcoming steps
        // (STATIONS is set at start, so it lives in the shared state object S)
        Assert.Contains("const rowStep = (t) => Math.max(0, Math.min(t.stage ?? 0, S.STATIONS.length - 1));", bricks, StringComparison.Ordinal);
        Assert.Contains("const stage = rowStep(t);", bricks, StringComparison.Ordinal);
        Assert.DoesNotContain("brick fold", whole, StringComparison.Ordinal);
        Assert.DoesNotContain("brick refold", whole, StringComparison.Ordinal);
        Assert.DoesNotContain("data-unfold", whole, StringComparison.Ordinal);
        Assert.DoesNotContain("unfoldedNext", whole, StringComparison.Ordinal);
        Assert.DoesNotContain("пройденные шаги сложены", whole, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_row_names_the_goal_round_and_the_narrow_steps_panel_closes_on_an_outside_click()
    {
        var columns = PanelFiles.Read("js/columns.js");

        // the goal row is not a task of the count, but a goal that needs you counts as waiting; the goal round replaces only the plain "tasks: N"
        Assert.Contains("if (t.kind === \"goal\") { if (goalNeedsYou(t)) c.needs++; continue; }", columns, StringComparison.Ordinal);
        Assert.Contains("T(\"цель ждёт вас\", \"the goal is waiting for you\")", columns, StringComparison.Ordinal);
        Assert.Contains("T(`цель: круг ${goal.goal_info.round}/${goal.goal_info.max} · задач: ${c.live}`", columns, StringComparison.Ordinal);
        var sub = columns.IndexOf("function projSub(", StringComparison.Ordinal);
        var asks = columns.IndexOf("if (goal && goalNeedsYou(goal)) return [\"wait\"", sub, StringComparison.Ordinal);
        var waits = columns.IndexOf("if (c.needs) return [\"wait\"", sub, StringComparison.Ordinal);
        var goal = columns.IndexOf("if (goal) return [\"goal\"", sub, StringComparison.Ordinal);
        var plain = columns.IndexOf("if (c.live) return [\"\", T(`задач: ${c.live}`", sub, StringComparison.Ordinal);
        // as in BoardSplit: the goal's own question first («цель ждёт вас»), then «ждут вас: N из M»
        Assert.True(sub < asks && asks < waits && waits < goal && goal < plain);
        Assert.Contains(".prow .psub.goal { color: var(--goal-text); }", PanelFiles.Read("css/shell.css"), StringComparison.Ordinal);
        // narrow screen: a click on the board, the project list or the header closes the slide-out steps panel
        // (stepsOpen is shared by several modules, so it lives in the state object S)
        Assert.Contains("if (S.stepsOpen && matchMedia(\"(max-width: 1439px)\").matches && !e.target.closest(\"#steps\") && e.target.closest(\".board, .plist, header.top\")", columns, StringComparison.Ordinal);
    }

    [Fact]
    public void Goal_is_a_board_group_with_a_round_log_a_steps_group_and_a_form_type()
    {
        var board = PanelFiles.Read("js/board.js");
        var goals = PanelFiles.Read("js/goals.js");
        var settings = PanelFiles.Read("js/settings.js");

        // board: a goal renders as a group; its round tasks are inside it, not again as plain rows
        Assert.Contains("const any = (t) => t.goal_info ? goalGroup(t) : row(t);", board, StringComparison.Ordinal);
        Assert.Contains("const isKid = t => !!t.goal && goalRows.has(t.goal)", board, StringComparison.Ordinal);
        // the group lists only its own rows: an open task of an ended goal stays a plain active row, never twice
        Assert.Contains("const mine = p.tasks.filter(c => isKid(c) && c.goal === t.id", board, StringComparison.Ordinal);
        Assert.Contains("одобряет очередь", board, StringComparison.Ordinal);
        // round log popover with the "решение" button that opens the goal session
        Assert.Contains("data-glog=", goals, StringComparison.Ordinal);
        Assert.Contains("T(\"Журнал кругов\", \"Round log\")", goals, StringComparison.Ordinal);
        Assert.Contains("T(\"решение\", \"decision\")", goals, StringComparison.Ordinal);
        // right panel: a "Цели" group first; human and out goals carry their actions
        Assert.Contains("const STEP_GROUPS = [[\"goal\", [\"Цели\", \"Goals\"]]", PanelFiles.Read("js/columns.js"), StringComparison.Ordinal);
        Assert.Contains("T(\"Ещё круги…\", \"More rounds…\")", goals, StringComparison.Ordinal);
        Assert.Contains("data-goal-rounds=\"${id}\" data-n=\"5\"", goals, StringComparison.Ordinal);
        Assert.Contains("T(\"Снять цель\", \"Cancel the goal\")", goals, StringComparison.Ordinal);
        Assert.Contains("await postAction({ action: \"goal_rounds\", project: key, id, value: n });", goals, StringComparison.Ordinal);
        // the task form: type selector; a goal posts kind and the round limit
        Assert.Contains("role=\"radiogroup\" aria-labelledby=\"ftypel\"", settings, StringComparison.Ordinal);
        Assert.Contains("T(\"Кругов не больше\", \"Rounds at most\")", settings, StringComparison.Ordinal);
        Assert.Contains("kind: \"goal\", goal_rounds: got.rounds", settings, StringComparison.Ordinal);
        // goal colours are tokens
        Assert.Contains("--goal-strong: #4B3A86;", PanelFiles.Read("css/base.css"), StringComparison.Ordinal);
        Assert.Contains(".brick.g-deciding { background: var(--goal-strong); color: var(--on-goal); }", PanelFiles.Read("css/goals.css"), StringComparison.Ordinal);
    }

    [Fact]
    public void Cancel_dialog_lists_the_dependents_and_sends_the_confirmed_ones()
    {
        var dialogs = PanelFiles.Read("js/dialogs.js");
        var actions = PanelFiles.Read("js/actions.js");

        // the preview is asked first; OK waits for it and the dialog names every task that goes with this one
        Assert.Contains("postAction({ action: \"cancel_preview\", project: key, id })", dialogs, StringComparison.Ordinal);
        Assert.Contains("okDisabled: true", dialogs, StringComparison.Ordinal);
        Assert.Contains("T(`Снять задачу ${id} и зависимые?`, `Cancel task ${id} and its dependents?`)", dialogs, StringComparison.Ordinal);
        Assert.Contains("T(`Снять все (${list.length + 1})`, `Cancel all (${list.length + 1})`)", dialogs, StringComparison.Ordinal);
        Assert.Contains("with_dependents: true, confirmed:", dialogs, StringComparison.Ordinal);
        // a queued cancel and a cancel of several tasks get their own toasts; the dependents are busy too
        Assert.Contains("Снятие применится после текущего прохода очереди", actions, StringComparison.Ordinal);
        Assert.Contains("Снято задач: ", actions, StringComparison.Ordinal);
        Assert.Contains("busy.set(busyKey(key, dep)", actions, StringComparison.Ordinal);
    }

    [Fact]
    public void Task_row_head_opens_the_console_and_all_steps_window_lists_every_step()
    {
        var board = PanelFiles.Read("js/board.js");
        var bricks = PanelFiles.Read("js/bricks.js");
        var bricksCss = PanelFiles.Read("css/bricks.css");
        var version = PanelFiles.Read("js/version.js");
        var console = PanelFiles.Read("js/console.js");

        // id and title are one button that opens the current session in the console
        Assert.Contains("const head = target ? `<button type=\"button\" class=\"${headCls}\" ${ssAttrs(p, t, target.key)}", board, StringComparison.Ordinal);
        Assert.Contains("const headCls = `thead${opened ? \" con\" : \"\"}`;", board, StringComparison.Ordinal);
        // hovering the head outlines the brick it would open; the session open in the console has a solid outline
        Assert.Contains(".trow:has(button.thead:hover, button.thead:focus-visible) .brick.pv", bricksCss, StringComparison.Ordinal);
        Assert.Contains(".brick.opened", bricksCss, StringComparison.Ordinal);
        // the head opens the latest session of the current step, else the latest of the task; the dashed outline is on the current brick
        Assert.Contains("return ssLast(ssOfStep(t, rowStep(t))) || ssLast(ssItems(t));", bricks, StringComparison.Ordinal);
        Assert.Contains("const ring = opened && own.some(s => s.key === opened) ? \" opened\" : pv ? \" pv\" : \"\";", bricks, StringComparison.Ordinal);
        // the brick name, the round halves and the window links open sessions through the same conItem path
        Assert.Contains("class=\"bh go\" ${ssAttrs(p, t, target.key)}", bricks, StringComparison.Ordinal);
        Assert.Contains("class=\"rh ${s}${ring}\" ${ssAttrs(p, t, key)}", bricks, StringComparison.Ordinal);
        Assert.Contains("${can ? \" \" + ssAttrs(p, t, key) : \" disabled\"}", bricks, StringComparison.Ordinal);
        Assert.Contains("const ssAttrs = (p, t, key) => `data-sstep=", bricks, StringComparison.Ordinal);
        Assert.Contains("if (ss) return conItem(ss.dataset.project, ss.dataset.id, ss.dataset.sstep);", version, StringComparison.Ordinal);
        // the "All steps" button and its window
        Assert.Contains("data-steps=\"${esc(me)}\" aria-haspopup=\"dialog\" aria-expanded=\"${open}\"", bricks, StringComparison.Ordinal);
        Assert.Contains("T(\"Все шаги\", \"All steps\")", bricks, StringComparison.Ordinal);
        Assert.Contains("T(\"Шаги задачи\", \"Task steps\")", bricks, StringComparison.Ordinal);
        Assert.Contains(".steppop { position: absolute;", bricksCss, StringComparison.Ordinal);
        // a session of another step in the console: a dot on the button, a tooltip, a label on the link
        Assert.Contains("T(\"В консоли открыта сессия другого шага. \"", bricks, StringComparison.Ordinal);
        Assert.Contains("T(\" · в консоли\", \" · in the console\")", bricks, StringComparison.Ordinal);
        // the window closes on Esc, on the cross and after a session is picked (openSteps lives in the state object S)
        Assert.Contains("if (e.key === \"Escape\" && S.openSteps", PanelFiles.Read("js/render.js"), StringComparison.Ordinal);
        Assert.Contains("if (inPop && !e.target.closest(\"[data-sstep], [data-steps-close]\")) return;", version, StringComparison.Ordinal);
        // a click outside closes it before the CI chip and other early handlers run
        Assert.Matches(@"document\.addEventListener\(""click"", \(e\) => \{\s*const sb = e\.target\.closest\(""\[data-steps\]""\);[\s\S]*?stepsDrop\(\);[\s\S]*?const cr = e\.target\.closest\(""\[data-ci-rerun\]""\);", version);
        // the external terminal stays in the menu, local mode only
        Assert.Contains("T(\"Во внешнем терминале\", \"In an external terminal\")", board, StringComparison.Ordinal);
        Assert.Contains("const ext = SERVER ? \"\" : extSid(t);", board, StringComparison.Ordinal);
        Assert.Contains("act(\"open_session\", ext.dataset.project, ext.dataset.id, undefined, undefined, ext.dataset.ext, true)", version, StringComparison.Ordinal);
        // the board follows the console at once, not on the next poll
        Assert.Matches(@"function conShow\(key\) \{[\s\S]*?boardRepaint\(\);[\s\S]*?\n\}", console);
        Assert.Matches(@"async function conClose\(key\) \{[^}]*conRemove\(c\);\s*boardRepaint\(\);", console);
        Assert.Contains("else { conSave(); conPaint(); boardRepaint(); }", console, StringComparison.Ordinal);
    }

    [Fact]
    public void Idle_and_continued_step_sessions_open_in_the_console()
    {
        var consolePanel = PanelFiles.Read("js/console-panel.js");
        var bricks = PanelFiles.Read("js/bricks.js");

        // an idle session (its turn is over, it lives on) opens in the terminal like a working one
        Assert.Contains("s.state === \"waiting\" || s.state === \"idle\");", consolePanel, StringComparison.Ordinal);
        Assert.Contains("idle: T(\"ждёт хода\", \"idle\")", bricks, StringComparison.Ordinal);
        Assert.Contains("сессия шага ждёт хода", PanelFiles.Read("ui.html"), StringComparison.Ordinal);
        // a stopped session with a continuation opens the continuation: open_session with the old sid answers moved
        Assert.Contains("const next = s.kind === \"claude\" && !live ? ssContinuation(items, s.sid) : null;", consolePanel, StringComparison.Ordinal);
        Assert.Contains("x.continues === at", bricks, StringComparison.Ordinal);
        // a console tab follows the continuation of its session once, and only when there is one
        Assert.Contains("} else conFollow(c, t);", consolePanel, StringComparison.Ordinal);
        Assert.DoesNotContain("!CON_WIN) conFollow", consolePanel, StringComparison.Ordinal);
        Assert.Contains("if (!items.some(x => x.kind === \"claude\" && x.continues === old)) {", consolePanel, StringComparison.Ordinal);
        Assert.Contains("c.followed = old;", consolePanel, StringComparison.Ordinal);
        // without a continuation the terminal keeps the last screen: "exited" with "Continue", no transcript
        Assert.Contains("why: \"no continuation\"", consolePanel, StringComparison.Ordinal);
        // a stopped session without a continuation opens the terminal in the exited state for its sid
        Assert.Contains("Object.assign(tab, { kind: \"attach\", sid: s.sid, state: \"exited\", exitCode: null, conn: \"\" });", consolePanel, StringComparison.Ordinal);
    }

    [Fact]
    public void Old_saved_and_docked_text_tabs_come_back_as_exited_terminals()
    {
        var consolePanel = PanelFiles.Read("js/console-panel.js");
        var console = PanelFiles.Read("js/console.js");

        // restore never reads the old view / sel fields; a saved tab without a live terminal is "exited"
        foreach (var field in new[] { "s.view", "s.sel" })
        {
            Assert.DoesNotContain(field, consolePanel, StringComparison.Ordinal);
        }

        Assert.Contains("c.state = s.kind === \"none\" && !c.terminal ? \"none\" : \"exited\";", consolePanel, StringComparison.Ordinal);
        // the save and the dock message no longer carry view / sel
        Assert.DoesNotContain("view:", console, StringComparison.Ordinal);
        Assert.DoesNotContain("sel:", console, StringComparison.Ordinal);
        // an old docked message with view "text" opens the same session as an exited terminal tab
        Assert.Matches(@"m\.view === ""text"" && c\.task\) \{[\s\S]*?Object\.assign\(c, \{ sid: m\.sid \|\| c\.sid, state: ""exited"" \}\);", console);
    }

    [Fact]
    public void The_panel_shows_no_session_as_a_feed()
    {
        var whole = string.Concat(PanelFiles.Names().Where(n => n.StartsWith("js/", StringComparison.Ordinal)).Select(PanelFiles.Read));

        foreach (var gone in new[] { "/api/transcript", "class=\"msg", "sub-btn", "data-sub", "view = \"text\"", "loadTranscript", "msgsHtml", "ctext", "data-sessions" })
        {
            Assert.DoesNotContain(gone, whole, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void An_attach_tab_keeps_the_last_session_screen_when_claude_attach_leaves_the_alternate_screen()
    {
        var console = PanelFiles.Read("js/console.js");

        // every complete chunk goes through the alternate-screen filter
        Assert.Contains("if (cut) conAltWrite(c, term, all.subarray(0, cut));", console, StringComparison.Ordinal);
        // only an attach tab holds the leave of the alternate screen and what follows ("Session … has exited")
        Assert.Contains("if (c.kind !== \"attach\") return term.write(bytes);", console, StringComparison.Ordinal);
        Assert.Contains(@"CON_ALT_OFF = /\x1b\[\?(?:1049|1047|47)l/", console, StringComparison.Ordinal);
        Assert.Contains("c.held = [bytes.subarray(from + off)];", console, StringComparison.Ordinal);
        // the alternate screen came back: the held output is written as it came
        Assert.Contains("for (const h of c.held) term.write(h);", console, StringComparison.Ordinal);
        // a new connection forgets the held output: the service sends the whole scrollback again
        Assert.Contains("hideT: null, defer: false, held: null });", console, StringComparison.Ordinal);
    }

    [Theory]
    // the console of a session exits: its last screen stays, the leave of the alternate screen and the resume hint are not written
    [InlineData("attach", "\u001b[?1049hchat|| more\u001b[?1049l\r\nSession x has exited.||\r\nResume", "\u001b[?1049hchat more")]
    // attach leaves the alternate screen and comes back: everything is written as it came
    [InlineData("attach", "\u001b[?1049hchat\u001b[?1049l||editor||\u001b[?1049hback", "\u001b[?1049hchat\u001b[?1049leditor\u001b[?1049hback")]
    // the leave and the return in one chunk, then the exit
    [InlineData("attach", "a\u001b[?1049l||b\u001b[?1049hc\u001b[?47ld", "a\u001b[?1049lb\u001b[?1049hc")]
    // a resume console and plain output are not filtered
    [InlineData("resume", "\u001b[?1049hchat\u001b[?1049lbye", "\u001b[?1049hchat\u001b[?1049lbye")]
    [InlineData("attach", "plain text only", "plain text only")]
    public void The_alternate_screen_filter_writes_what_an_attach_tab_must_show(string kind, string chunks, string expected)
    {
        var console = PanelFiles.Read("js/console.js");
        var start = console.IndexOf("const CON_ALT_OFF", StringComparison.Ordinal);
        var fn = console.IndexOf("function conAltWrite", StringComparison.Ordinal);
        Assert.True(start >= 0 && fn > start, "conAltWrite and its constants are in console.js");
        var end = console.IndexOf("\n}\n", fn, StringComparison.Ordinal) + 3;

        var output = Node(console[start..end] + """

            const enc = new TextEncoder(), dec = new TextDecoder();
            const [kind, chunks] = input;
            let out = "";
            const c = { kind, held: null }, term = { write: (u) => { out += dec.decode(u); } };
            for (const ch of chunks.split("||")) conAltWrite(c, term, enc.encode(ch));
            process.stdout.write(JSON.stringify(out));
            """, new JsonArray(kind, chunks));
        Assert.Equal(expected, output.GetValue<string>());
    }

    // runs a piece of the panel's code in node: the script reads `input` and writes JSON to stdout
    private static JsonNode Node(string code, JsonNode input)
    {
        var dir = Directory.CreateTempSubdirectory("aiflow-js-");
        try
        {
            var script = Path.Combine(dir.FullName, "script.cjs");
            File.WriteAllText(script, "const input = JSON.parse(require(\"fs\").readFileSync(process.argv[2], \"utf8\"));\n" + code);
            var data = Path.Combine(dir.FullName, "in.json");
            File.WriteAllText(data, input.ToJsonString());
            var psi = new System.Diagnostics.ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add(script);
            psi.ArgumentList.Add(data);
            using var node = System.Diagnostics.Process.Start(psi)!;
            var stdout = node.StandardOutput.ReadToEnd();
            var stderr = node.StandardError.ReadToEnd();
            node.WaitForExit();
            Assert.True(node.ExitCode == 0, stderr);
            return JsonNode.Parse(stdout)!;
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Theory]
    // a rewritten usage keeps its old place in the feed: the newest one by seq gives the context and the window
    [InlineData("""[["a",{"seq":9,"context":50000,"window":400000}],["b",{"seq":5,"context":30000,"window":200000}]]""", 50000, 400000)]
    // the newest usage without a window: the window of the newest one that has it
    [InlineData("""[["a",{"seq":7,"context":40000,"window":400000}],["b",{"seq":5,"context":30000,"window":200000}],["c",{"seq":9,"context":60000}]]""", 60000, 400000)]
    public void The_context_window_takes_the_newest_usage(string events, int used, int window)
    {
        var context = PanelFiles.Read("js/chat-context.js").ReplaceLineEndings("\n");
        var start = context.IndexOf("export function contextInfo", StringComparison.Ordinal);
        Assert.True(start >= 0, "contextInfo is in chat-context.js");
        var end = context.IndexOf("\n}\n", start, StringComparison.Ordinal) + 3;

        var info = Node(context[start..end].Replace("export ", string.Empty, StringComparison.Ordinal) + """
            const events = new Map(input.map(([id, e]) => [id, { kind: "usage", ...e }]));
            process.stdout.write(JSON.stringify(contextInfo({ events, status: { compact: true, window: 200000 }, ctx: {} })));
            """, JsonNode.Parse(events)!);

        Assert.Equal((used, window), (info["used"]!.GetValue<int>(), info["window"]!.GetValue<int>()));
    }

    [Fact]
    public void An_idle_session_tab_reattaches_only_after_its_attach_ended()
    {
        var consolePanel = PanelFiles.Read("js/console-panel.js");
        var console = PanelFiles.Read("js/console.js");
        var conlog = PanelFiles.Read("js/conlog.js");

        // idle: keep the terminal while its program runs; reattach once when it ended by itself
        Assert.Contains("why: \"idle, attach ended: reattach\"", consolePanel, StringComparison.Ordinal);
        Assert.Contains("const idle = me.state === \"idle\";", consolePanel, StringComparison.Ordinal);
        Assert.Contains("if (c.terminal && c.state === \"running\") return skip(", consolePanel, StringComparison.Ordinal);
        Assert.Contains("if (c.state !== \"exited\") return skip(", consolePanel, StringComparison.Ordinal);
        // every event of the acceptance criteria is logged
        foreach (var ev in new[] { "follow", "pick_ended", "detach", "restore" })
        {
            Assert.Contains($"conLog(\"{ev}\"", consolePanel, StringComparison.Ordinal);
        }

        foreach (var ev in new[] { "bind", "ws_open", "ws_close", "exit", "check", "tab_close" })
        {
            Assert.Contains($"conLog(\"{ev}\"", console, StringComparison.Ordinal);
        }

        // the logger never shows an error: a direct fetch with the token, errors swallowed, nothing in server mode
        Assert.Contains("fetch(\"/api/panel-log\"", conlog, StringComparison.Ordinal);
        Assert.Contains("\"X-Aiflow-Token\": TOKEN", conlog, StringComparison.Ordinal);
        Assert.Contains(".catch(() => {})", conlog, StringComparison.Ordinal);
        Assert.Contains("if (SERVER) return;", conlog, StringComparison.Ordinal);
        Assert.Contains("setTimeout(() => flush(false)", conlog, StringComparison.Ordinal);
        Assert.Contains("addEventListener(\"pagehide\", () => flush(true))", conlog, StringComparison.Ordinal);
        Assert.Contains("keepalive: keepalive === true", conlog, StringComparison.Ordinal);
        foreach (var banned in new[] { "api(", "toast", "staleToken" })
        {
            Assert.DoesNotContain(banned, conlog, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Console_header_has_the_session_picker_modes_and_the_wide_toggle()
    {
        var page = PanelFiles.Read("js/console-panel.js");
        var boot = PanelFiles.Read("js/boot.js");
        var board = PanelFiles.Read("js/board.js");
        var dialogs = PanelFiles.Read("js/dialogs.js");
        var whole = PanelFiles.Whole();

        // the strip of session chips is replaced by the header picker; a picked row goes through conItem
        Assert.DoesNotContain("conStrip", whole, StringComparison.Ordinal);
        Assert.DoesNotContain("cstrip", whole, StringComparison.Ordinal);
        Assert.Contains("T(\"Все сессии задачи по шагам\", \"All the task's sessions by step\")", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Сессии задачи\", \"The task's sessions\")", page, StringComparison.Ordinal);
        Assert.Contains("if (items.length < 2) return roleText", page, StringComparison.Ordinal);
        Assert.Matches(@"const pk = e\.target\.closest\(""\[data-cpick\]""\);[\s\S]*?conItem\(pc\.project, pc\.task, pk\.dataset\.cpick\)", boot);
        Assert.Contains(".cpick { position: absolute; top: 46px; left: 12px; z-index: 20; width: 340px;", PanelFiles.Read("css/console.css"), StringComparison.Ordinal);
        // a reviewer session always opens through open_reviewer, also for a closed task: nothing is read as text
        Assert.Matches(@"if \(s\.kind === ""reviewer""\) \{[\s\S]*?conOpen\(""open_reviewer"", project, task, s\.sid\)", page);
        // review rounds and goal rounds group the list
        Assert.Contains("T(`Ревью, раунд ${s.round}`", page, StringComparison.Ordinal);
        Assert.Contains("T(`Круг ${k} · решение`", page, StringComparison.Ordinal);
        Assert.Contains("T(\"сессия цели\", \"goal session\")", page, StringComparison.Ordinal);
        Assert.Contains("T(\"ждёт вас\", \"waits for you\")", page, StringComparison.Ordinal);
        // the terminal has its own input line: the panel draws no input bar under it; «Прервать» only while the session works,
        // and never for a chat tab (the chat has «Остановить ход» in its input card)
        var terminal = PanelFiles.Read("js/console.js") + page;
        Assert.DoesNotContain("cfoot", whole, StringComparison.Ordinal);
        Assert.DoesNotContain("Сообщение в сессию", terminal, StringComparison.Ordinal);
        Assert.Contains("if (mode === \"live\" && c.kind !== \"chat\") acts.push(`<button type=\"button\" class=\"cbtn\" data-cact=\"esc\"", page, StringComparison.Ordinal);
        Assert.Contains("T(\" · ещё не начат\", \" · not started yet\")", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Не начнётся, пока не готова: \"", page, StringComparison.Ordinal);
        Assert.Contains("T(\"общий чат aiflow · все проекты\"", page, StringComparison.Ordinal);
        // the wide toggle; the external terminal of a task console lives in the row menu, a project chat keeps the header button
        Assert.Contains("T(\"Вернуть доску\", \"Bring the board back\")", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Развернуть консоль на место доски\", \"Expand the console over the board\")", page, StringComparison.Ordinal);
        Assert.Contains("if (e.target.closest(\"#stepsrail\")) { CON.wide = false;", boot, StringComparison.Ordinal);
        Assert.Contains("if (!c.task && c.project !== CON_HOME && c.state !== \"none\") {", page, StringComparison.Ordinal);
        Assert.Contains("else if (a === \"external\") act(conAction(c)", boot, StringComparison.Ordinal);
        // an open task without a session opens the none console from its row head; a finished one does not
        Assert.Contains("const noneYet = !SERVER && !(t.session && t.session.id) && !isClosed(t) && t.state !== \"answered\";", board, StringComparison.Ordinal);
        Assert.Contains("!SERVER && (t.session && t.session.id || noneYet) ? `<button type=\"button\" class=\"${headCls}\" data-act=\"open_session\"", board, StringComparison.Ordinal);
        // closing a tab never stops the session
        Assert.Contains("T(\"Закрыть консоль (сессия продолжит работать)\"", page, StringComparison.Ordinal);
        // the viewer dialog stays only for the CI logs: no transcript loading, no subagent chip
        Assert.DoesNotContain("Сабагент: показать", dialogs, StringComparison.Ordinal);
        Assert.Contains("$(\"vclose\").addEventListener(\"click\", closeViewer);", dialogs, StringComparison.Ordinal);
    }

    [Fact]
    public void A_holder_session_opens_as_a_chat_with_its_states_ask_wizard_and_input()
    {
        var chat = PanelFiles.Read("js/chat.js");
        var console = PanelFiles.Read("js/console.js");
        var page = PanelFiles.Read("js/console-panel.js");

        // the service decides: kind "chat" mounts the chat, no terminal; a picked holder session opens through open_session
        Assert.Contains("if (c.kind === \"chat\") { conDropWs(c); chatBindTab(c, sid);", console, StringComparison.Ordinal);
        Assert.Contains("if (s.kind === \"chat\") chatBindTab(c, c.sid);", page, StringComparison.Ordinal);
        Assert.Matches(@"if \(s\.chat\) \{[\s\S]*?conOpen\(""open_session"", project, task, s\.sid\)", page);
        // history once, then the stream after the last seq; a known id replaces its line
        Assert.Contains("/history`", chat, StringComparison.Ordinal);
        Assert.Contains("/events?after=${ch.seq}&token=", chat, StringComparison.Ordinal);
        Assert.Contains("const key = e.id ? \"i\" + e.kind + \":\" + e.id : \"s\" + e.seq;", chat, StringComparison.Ordinal);
        // the states and the strings of the design
        foreach (var s in new[]
        {
            "T(\"Сессия спрашивает\"", "T(\"Свой ответ на вопрос сессии…\"", "T(\"Сообщение в сессию…\"", "T(\"Сессия завершена\"",
            "T(\"Продолжить сессию\"", "T(\"Сессии ещё нет — писать можно, когда она начнётся\"", "T(\"Enter — отправить · Shift+Enter — новая строка\"",
            "T(\"Приложить файл\"", "T(\"Остановить ход\"", "T(\"без вывода\"", "T(\"Ход остановлен\"", "T(\"Думаю\"", "T(\"Команда\"",
            "T(\"Разрешить один раз\"", "T(\"Разрешать всегда\"", "T(\"Отклонить\"",
        })
        {
            Assert.Contains(s, chat, StringComparison.Ordinal);
        }

        // ended is stopped or failed only; idle keeps the input open
        Assert.Contains("const ENDED = new Set([\"stopped\", \"failed\"]);", chat, StringComparison.Ordinal);
        // a turn in progress is the holder status "running" (HostedSessions.Running), not the terminal state "working"
        Assert.Contains("const RUNNING = \"running\";", chat, StringComparison.Ordinal);
        Assert.Contains("status(c.chat) === RUNNING", chat, StringComparison.Ordinal);
        Assert.DoesNotContain("\"working\"", chat, StringComparison.Ordinal);
        // the colours are the theme tokens: the avatar by a role class, no inline style, no fixed colour in the sheet
        var css = PanelFiles.Read("css/chat.css");
        Assert.DoesNotContain("style=", chat, StringComparison.Ordinal);
        foreach (var role in new[] { "planner", "worker", "reviewer", "coordinator" })
        {
            Assert.Contains($".chav.{role} {{", css, StringComparison.Ordinal);
        }

        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,6}\b|rgba?\(", css);
        // the question wizard: a step counter, «Назад», and one session_answer with a reply per question in order
        Assert.Contains("T(`${i + 1} из ${qs.length}`", chat, StringComparison.Ordinal);
        Assert.Contains("T(\"Назад\", \"Back\")", chat, StringComparison.Ordinal);
        Assert.Contains("reply: qs.map((q, i) => (w.own[i] || \"\").trim() || (w.answers[i] || []).join(\", \"))", chat, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(chat, "\"session_answer\""));
        // the four session actions; Markdown is escaped first
        foreach (var a in new[] { "\"session_send\"", "\"session_interrupt\"", "\"session_continue\"" })
        {
            Assert.Contains(a, chat, StringComparison.Ordinal);
        }

        Assert.Contains("const inline = (s) => esc(s)", chat, StringComparison.Ordinal);
        Assert.Contains("coordinator: () => T(\"Координатор\", \"Coordinator\")", PanelFiles.Read("js/dialogs.js"), StringComparison.Ordinal);
    }

    // a module without its imports and exports: the script around it gives the fakes of what it imports
    private static string Module(string name) => System.Text.RegularExpressions.Regex.Replace(
        System.Text.RegularExpressions.Regex.Replace(PanelFiles.Read(name).ReplaceLineEndings("\n"), @"(?m)^import .*$", string.Empty),
        "(?m)^export ", string.Empty);

    // chat.js with a fake service: `asked` holds the history requests to answer, `live()` counts the open streams
    private static JsonNode Chat(string script) => Node("""
        const T = (ru, en) => en, TOKEN = "t", closeContext = () => {}, contextState = () => ({}), staleToken = () => {};
        const node = () => ({ dataset: {}, append() {}, remove() {}, addEventListener() {}, querySelector: node });
        const document = { createElement: node }, $ = node, requestAnimationFrame = () => 0;
        const asked = [], streams = [], live = () => streams.filter(s => s.open).length;
        const api = (method, path) => new Promise((ok, fail) => asked.push({ path, ok: (events, status) => ok({ data: { events, status } }), fail }));
        class EventSource {
          constructor(url) { Object.assign(this, { url, open: true, on: {} }); streams.push(this); }
          addEventListener(name, f) { this.on[name] = f; }
          send(name, data) { if (this.open) this.on[name]({ data: JSON.stringify(data) }); }
          close() { this.open = false; }
        }
        const settle = () => new Promise(r => setImmediate(r));
        const tab = (sid) => ({ sid, kind: "chat" });
        const idle = { status: "idle" };

        """ + Module("js/chat.js") + """

        chatPaint = () => {};
        (async () => {
        """ + script + """

        })().then(out => { process.stdout.write(JSON.stringify(out)); process.exit(0); });
        """, new JsonArray());

    [Theory]
    [InlineData("GET", false, 1)]
    [InlineData("POST", false, 1)]
    [InlineData("GET", true, 0)] // the hub: 403 there is an answer about rights, not an old page
    public void A_refused_token_makes_the_local_page_stale_once_on_reads_too(string method, bool server, int stale)
    {
        var result = Node($$"""
            let stale = 0;
            const S = { LANG: "en" }, staleToken = () => { stale++; };
            const fetch = async () => ({ status: 403, ok: false, statusText: "", json: async () => ({ error: "forbidden" }) });

            """ + Module("js/core.js") + $$"""

            SERVER = {{(server ? "true" : "false")}};
            api("{{method}}", "/api/state").then(() => null, (e) => e.status).then((status) => {
              process.stdout.write(JSON.stringify({ stale, status }));
              process.exit(0);
            });
            """, new JsonArray());

        Assert.Equal((stale, 403), (result["stale"]!.GetValue<int>(), result["status"]!.GetValue<int>()));
    }

    [Fact]
    public void A_refused_history_of_a_chat_is_not_asked_again_with_the_same_token()
    {
        var result = Chat("""
            const refused = tab("a"), failed = tab("b");
            chatStart(refused);
            chatStart(failed);
            asked[0].fail({ status: 403 });
            asked[1].fail({ status: 500 });
            await settle();
            return { phase: refused.chat.phase, again: !!refused.chat.retry, failedAgain: !!failed.chat.retry };
            """);

        Assert.Equal(("error", false, true),
            (result["phase"]!.GetValue<string>(), result["again"]!.GetValue<bool>(), result["failedAgain"]!.GetValue<bool>()));
    }

    [Fact]
    public void Only_the_chat_tab_on_screen_holds_an_event_stream()
    {
        var result = Chat("""
            const tabs = Array.from({ length: 8 }, (_, i) => tab("s" + i));
            for (const c of tabs) chatStart(c);
            chatShow(tabs[0], true);
            for (const a of asked) a.ok([{ seq: 5, kind: "text" }], idle);
            await settle();
            const restored = live();
            chatShow(tabs[0], false);
            const hidden = live();
            chatShow(tabs[1], true);
            return { restored, hidden, switched: live(), url: streams.at(-1).url, histories: asked.length };
            """);

        Assert.Equal((1, 0, 1), (result["restored"]!.GetValue<int>(), result["hidden"]!.GetValue<int>(), result["switched"]!.GetValue<int>()));
        // the tab shown again goes on from its last event, without the history
        Assert.StartsWith("/api/session/s1/events?after=5&", result["url"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(8, result["histories"]!.GetValue<int>());
        // the page paints which tab is on screen, and refreshes the others with each state
        var page = PanelFiles.Read("js/console-panel.js");
        Assert.Contains("chatShow(x, on);", page, StringComparison.Ordinal);
        Assert.Contains("for (const c of CON.tabs) chatPeek(c, conPaint);", page, StringComparison.Ordinal);
    }

    [Fact]
    public void A_background_chat_tab_learns_its_status_and_lets_the_stream_go()
    {
        var result = Chat("""
            const c = tab("s");
            let changed = 0;
            const peek = () => chatPeek(c, () => changed++);
            chatStart(c);
            asked[0].ok([], idle);
            await settle();
            peek();
            peek();
            const opened = live();
            streams[0].send("event", { seq: 1, kind: "ask", id: "a" });
            streams[0].send("session", { status: "waiting" });
            const after = live();
            peek();
            streams[1].send("session", { status: "waiting" });
            chatShow(c, true);
            peek();
            return { opened, after, changed, status: c.chat.status.status, events: c.chat.events.size, streams: streams.length, shown: live() };
            """);

        Assert.Equal((1, 0), (result["opened"]!.GetValue<int>(), result["after"]!.GetValue<int>()));
        Assert.Equal(("waiting", 1, 1), (result["status"]!.GetValue<string>(), result["events"]!.GetValue<int>(), result["changed"]!.GetValue<int>()));
        Assert.Equal((3, 1), (result["streams"]!.GetValue<int>(), result["shown"]!.GetValue<int>()));
    }

    [Theory]
    // the same session again after a stop, and a tab closed and opened: the first history answers late
    [InlineData("chatStop(c); chatStart(c);")]
    [InlineData("chatStop(c, true); chatStart(c); chatShow(c, true);")]
    // another session and back
    [InlineData("c.sid = 'b'; chatStart(c); c.sid = 'a'; chatStart(c);")]
    public void A_late_history_opens_no_second_stream(string again)
    {
        var result = Chat($$"""
            const c = tab("a");
            chatStart(c);
            chatShow(c, true);
            {{again}}
            for (const a of asked) a.ok([], idle);
            await settle();
            const open = live();
            chatStop(c);
            return { asked: asked.length, open, left: live() };
            """);

        Assert.True(result["asked"]!.GetValue<int>() > 1);
        Assert.Equal((1, 0), (result["open"]!.GetValue<int>(), result["left"]!.GetValue<int>()));
    }

    [Theory]
    // requests 1, 2, 3 in the order of their answers ("!" fails, "~" comes while text is selected; the selection ends after
    // the last answer): what is drawn, and whether the page is offline at the end
    [InlineData("1 2 3", "1 2 3", false)]
    [InlineData("2 1 3", "2 3", false)]
    [InlineData("3 1! 2", "3", false)]
    [InlineData("3! 1 2", "", true)]
    // a state put off by a selection is drawn when the selection ends, unless a newer one is drawn before that
    [InlineData("1 2~", "1 2", false)]
    [InlineData("1~ 2", "2", false)]
    public void An_old_state_never_replaces_a_newer_one(string answers, string drawn, bool offline)
    {
        // the end of a selection as render.js handles it
        var render = PanelFiles.Read("js/render.js");
        var start = render.IndexOf("if (S.pendingState && !selecting())", StringComparison.Ordinal);
        Assert.True(start >= 0, "render.js draws the state put off by a selection");
        var selectionEnd = render[start..render.IndexOf('\n', start)];

        var result = Node("""
            const S = { last: null, pendingState: null }, requests = [], drawn = [];
            let off = false, selected = false;
            const api = () => new Promise((ok, fail) => requests.push({ ok, fail }));
            const selecting = () => selected, psFoldersState = () => {}, syncPulse = () => {}, checkPendingOpen = () => {};
            const render = (s) => { S.last = s; drawn.push(s.n); };

            """ + Module("js/load.js") + """

            hideOffline = () => { off = false; };
            showOffline = () => { off = true; };
            bootFailed = () => {};
            (async () => {
              load(); load(); load();
              for (const a of input[0].split(" ")) {
                const n = parseInt(a, 10);
                selected = a.endsWith("~");
                if (a.endsWith("!")) requests[n - 1].fail(new Error("down")); else requests[n - 1].ok({ data: { n, projects: [] } });
                await new Promise(r => setImmediate(r));
              }
              selected = false;

            """ + selectionEnd + """

              process.stdout.write(JSON.stringify({ drawn: drawn.join(" "), off }));
            })();
            """, new JsonArray(answers));

        Assert.Equal((drawn, offline), (result["drawn"]!.GetValue<string>(), result["off"]!.GetValue<bool>()));
    }

    [Fact]
    public void The_chat_footer_opens_the_context_window_with_the_compaction_threshold()
    {
        var chat = PanelFiles.Read("js/chat.js");
        var context = PanelFiles.Read("js/chat-context.js");

        // the button and the window; the percentage is counted against the threshold, yellow from 80%
        Assert.Contains("const context = contextButton(ch);", chat, StringComparison.Ordinal);
        Assert.Contains("T(\"Сжимаю контекст\", \"Compacting the context\")", chat, StringComparison.Ordinal);
        Assert.Contains("aria-haspopup=\"dialog\"", context, StringComparison.Ordinal);
        Assert.Contains("const WARN = 80;", context, StringComparison.Ordinal);
        foreach (var s in new[]
        {
            "T(\"Сжимать контекст на\"", "T(\"Порог сжатия задаёт сам CLI\"", "T(\"Запас до сжатия\"", "T(\"Свободно\"", "T(\"Занято \"",
            "T(\"Инструменты MCP\"", "T(\"Файлы памяти\"", "T(\"Отложенные инструменты MCP\"", "T(\"Системный промпт\"",
        })
        {
            Assert.Contains(s, context, StringComparison.Ordinal);
        }

        // the base options of the design, for opencode its own
        Assert.Contains("const OPTIONS = [200000, 300000, 500000];", context, StringComparison.Ordinal);
        Assert.Contains("const OPENCODE_OPTIONS = [100000, 150000, 200000];", context, StringComparison.Ordinal);
        Assert.Contains("action: \"session_window\", value: { tokens }", chat, StringComparison.Ordinal);
        // closes by Esc and a click outside; a closed chat leaves no listeners behind
        Assert.Contains("ev.key === \"Escape\"", context, StringComparison.Ordinal);
        Assert.Contains("document.addEventListener(\"pointerdown\", down, true)", context, StringComparison.Ordinal);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(chat, @"closeContext\((ch|c\.chat)\);"));
    }

    [Fact]
    public void Board_states_loading_offline_no_tasks_no_projects()
    {
        var page = PanelFiles.Read("ui.html");
        var load = PanelFiles.Read("js/load.js");
        var version = PanelFiles.Read("js/version.js");
        var render = PanelFiles.Read("js/render.js");
        var dialogsCss = PanelFiles.Read("css/dialogs.css");

        // loading: one placeholder (dot, heading, line) stands in the board and the project list until the first answer
        // replaces it; no empty board that looks usable
        Assert.Matches(@"<div id=""projects""><section class=""boot"" id=""boot"" aria-busy=""true"" role=""status"">\s*<span class=""bootdot""></span>\s*<h2 class=""boottl"" data-boot-ttl data-en=""Loading projects…"">Загружаем проекты…</h2>\s*<p class=""boottx"" data-boot-tx", page);
        Assert.Matches(@"<div id=""plistrows"">\s*<div class=""boot sm""[^>]*><span class=""bootdot""></span><span class=""boottl"" data-boot-ttl data-en=""Loading projects…"">Загружаем проекты…</span>", page);
        Assert.DoesNotContain("class=\"project skel\"", page, StringComparison.Ordinal);
        Assert.Matches(@"<div id=""steplist""><div class=""sskel""", page);
        // its styles are in board.css (no <style> in the page); the dot pulses as a running step, still without motion
        var boardCss = PanelFiles.Read("css/board.css");
        Assert.Contains(".boot .bootdot {", boardCss, StringComparison.Ordinal);
        Assert.Contains("animation: aiflow-pulse 1.6s", boardCss[boardCss.IndexOf(".boot .bootdot {", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Contains("@media (prefers-reduced-motion: reduce) { .boot .bootdot { animation: none;", boardCss, StringComparison.Ordinal);
        // the first load fails: the placeholder says the service does not answer, until a state replaces it
        Assert.Contains("if (!S.last) bootFailed();", load, StringComparison.Ordinal);
        Assert.Contains("T(\"Служба aiflow не отвечает\", \"The aiflow service does not answer\")", load, StringComparison.Ordinal);
        // the service does not answer: the banner sits in the board column, the header says so, the retry button is there
        Assert.Matches(@"<div class=""board"">\s*<div class=""banner"" id=""offline"" hidden>", page);
        Assert.Contains("служба не отвечает", load, StringComparison.Ordinal);
        Assert.Contains("следующая попытка через ${left} с.", load, StringComparison.Ordinal);
        Assert.Contains("<code>aiflow status</code>", load, StringComparison.Ordinal);
        Assert.Contains("if (e.target.closest(\"#offretry\")) return loadStamped();", version, StringComparison.Ordinal);
        // the way back needs no reload: an answer hides the banner, then the board is painted from it
        Assert.Matches(@"const s = \(await api\(""GET"", ""/api/state""\)\)\.data;\s*if \(late\(\)\) return;\s*hideOffline\(\);", load);
        Assert.Contains("showOffline(e.status ? e.message : \"\", !e.status);", load, StringComparison.Ordinal);
        // data already shown: the board is not reset, the banner carries the time of the last data and a countdown; the
        // board, the right column, the rail and (as the task asks) the project list are dimmed, the banner is not
        Assert.Contains(".is-off .plist { opacity: .6; }", PanelFiles.Read("css/window.css"), StringComparison.Ordinal);
        Assert.Contains("Ниже — данные на ${tm};", load, StringComparison.Ordinal);
        Assert.Contains("следующая попытка через ${left} с.", load, StringComparison.Ordinal);
        Assert.Contains(".is-off .tabpanel { opacity: .55; }", dialogsCss, StringComparison.Ordinal);
        Assert.Contains("html:not(.conwin) .is-off .steps, .is-off .railbar { opacity: .6; }", dialogsCss, StringComparison.Ordinal);
        var show = load[load.IndexOf("function showOffline", StringComparison.Ordinal)..load.IndexOf("function tickOffline", StringComparison.Ordinal)];
        Assert.DoesNotContain("innerHTML", show, StringComparison.Ordinal);
        Assert.Contains("document.body.classList.remove(\"is-off\");", load, StringComparison.Ordinal);
        // projects without tasks: a header only, the toast says what emptied the board
        Assert.Contains("const open = !bare && !projClosed.has(p.key);", render, StringComparison.Ordinal);
        Assert.Contains("Проектов нет — задач тоже.", PanelFiles.Read("js/columns.js"), StringComparison.Ordinal);
        Assert.Contains("Задача ${merged} смержена", load, StringComparison.Ordinal);
        // no projects: the invitation opens the dialog of the "+" button
        Assert.Contains("Служба работает, но не знает ни одного проекта.", render, StringComparison.Ordinal);
        Assert.Contains("if (e.target.closest(\"#addproj, [data-addproj]\")) return addProject();", version, StringComparison.Ordinal);
    }

    [Fact]
    public void Plugin_page_loads_fonts_from_the_served_folder()
    {
        // the styles are served from css/, the fonts from its sibling fonts/: every font address of a style goes up one level
        Assert.Contains("url(\"../fonts/", PanelFiles.Read("css/base.css"), StringComparison.Ordinal);
        foreach (var css in PanelFiles.Names().Where(n => n.StartsWith("css/", StringComparison.Ordinal)))
        {
            Assert.DoesNotMatch("url\\(\"?fonts/", PanelFiles.Read(css));
        }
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

    [Theory]
    [InlineData("__AIFLOW_MODE__")]
    [InlineData("__AIFLOW_TOKEN__")]
    [InlineData("__AIFLOW_LANG__")]
    [InlineData("__AIFLOW_NONCE__")]
    [InlineData("__AIFLOW_TERMINAL__")]
    public void Assets_reject_a_template_without_a_placeholder(string missing)
    {
        var template = File.ReadAllText(PluginFile("ui.html")).Replace(missing, "x", StringComparison.Ordinal);

        var error = Assert.Throws<InvalidOperationException>(() => PanelAssets.Create(template, [], [], []));

        Assert.Contains(missing, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Board_centre_keeps_the_values_fitted_to_the_mockup()
    {
        var goals = PanelFiles.Read("css/goals.css");

        // project header: the base line is a flex row with a 5 px gap between its parts
        Assert.Contains(".phead .base { height: 34px; font-size: 13px; line-height: 1; color: var(--muted); display: flex; align-items: center; gap: 5px;", PanelFiles.Read("css/board.css"), StringComparison.Ordinal);
        // goal rounds: collapsible rows, no one-sided accent stripes
        Assert.Contains(".gr-head { display: flex; align-items: center; gap: 8px;", goals, StringComparison.Ordinal);
        Assert.Contains(".gr.future .gr-mark { border: 1.5px dashed var(--faint); }", goals, StringComparison.Ordinal);
        Assert.DoesNotContain("inset 3px 0 0", goals, StringComparison.Ordinal);
        Assert.DoesNotContain("border-left: 2px", goals, StringComparison.Ordinal);
        Assert.Contains(".gnone { font-size: 12.5px; color: var(--faint); padding: 2px 0 4px; }", goals, StringComparison.Ordinal);
        Assert.Contains(".goal-group > .tl1 .tid { font-weight: 650; }", goals, StringComparison.Ordinal);
        Assert.Contains(".gsum { font-size: 12.5px; line-height: 1.4;", goals, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"gkid\"", PanelFiles.Whole(), StringComparison.Ordinal);
        // round log: the footer note and the centred "решение" button
        Assert.Contains(".gfoot { padding: 8px; font-size: 12px; line-height: 1.4;", goals, StringComparison.Ordinal);
        Assert.Contains(".gdec { flex: none; align-self: center; height: 24px;", goals, StringComparison.Ordinal);
        Assert.Contains("font-size: 11.5px; font-weight: 400; white-space: nowrap;", goals, StringComparison.Ordinal);
    }

    [Fact]
    public void Overlays_keep_the_values_fitted_to_the_mockup()
    {
        var page = PanelFiles.Read("css/dialogs.css");
        var menus = PanelFiles.Read("css/menus.css");

        // dialogs (Dialog, StatesOverlays): the window stands 240 px from the top, the close button is 24×24
        Assert.Contains("padding: min(240px, 22vh) 16px 16px;", page, StringComparison.Ordinal);
        Assert.Contains(".dialog .dh .icon-btn { padding: 4px; margin: 0; }", page, StringComparison.Ordinal);
        Assert.Contains(".dialog p.lead { line-height: 1.55; }", page, StringComparison.Ordinal);
        Assert.Contains(".dialog .note code { font-size: 12px; }", page, StringComparison.Ordinal);
        Assert.Contains(".dialog .checks.after b { font-weight: 600; }", page, StringComparison.Ordinal);
        Assert.Contains(".dialog .checks.paths code { font-size: 12.5px; line-height: normal; }", page, StringComparison.Ordinal);
        Assert.Contains("<textarea name=\"text\" rows=\"4\"></textarea>", PanelFiles.Read("js/dialogs.js"), StringComparison.Ordinal);
        // add project in its bad state (BoardSplitAddProjectBad)
        Assert.Contains(".scrim.addp-scrim { padding-top: min(170px, 16vh); }", page, StringComparison.Ordinal);
        Assert.Contains(".addp-dlg .pchecks.bad { background: var(--fail-soft); color: var(--fail-text);", page, StringComparison.Ordinal);
        Assert.Contains(".addp-dlg .pchecks .l { display: flex; gap: 8px; }", page, StringComparison.Ordinal);
        Assert.Contains(".addp-dlg p.foot { font-size: 12.5px; color: var(--muted); line-height: 1.45; }", page, StringComparison.Ordinal);
        // «⋯» menu (Menu), «?» legend (Legend), toast (Toast)
        Assert.Contains("box-shadow: var(--sh-menu); font-size: 13.5px; }", menus, StringComparison.Ordinal);
        Assert.Contains(".dialog.tlegend .dh .icon-btn { padding: 6px; margin: -4px -6px 0 0; }", page, StringComparison.Ordinal);
        Assert.Contains(".tlegend p.foot code { font-size: 12.5px; }", menus, StringComparison.Ordinal);
        Assert.Contains("min-height: 0; padding: 6px 8px; border-radius: 6px; line-height: 18px; }", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Buttons_and_chips_keep_the_values_fitted_to_the_mockup()
    {
        var page = PanelFiles.Read("css/controls.css");

        // Button: base look, every variant, hover, the 3 px focus ring (no outline), disabled
        Assert.Contains("border: 1px solid var(--line-strong); border-radius: 8px; min-height: 34px; padding: 0 14px; cursor: pointer;", page, StringComparison.Ordinal);
        Assert.Contains("button.primary:hover { background: var(--btn-hover); border-color: var(--btn-hover); }", page, StringComparison.Ordinal);
        Assert.Contains("button.danger:hover { background: var(--fail-fill); border-color: var(--fail-ring); }", page, StringComparison.Ordinal);
        Assert.Contains("button.ghost:hover { background: var(--ghost-hover); border-color: currentColor; }", page, StringComparison.Ordinal);
        Assert.Contains("button.quiet:hover { background: var(--step); border-color: transparent; }", page, StringComparison.Ordinal);
        Assert.Contains(":focus-visible { outline: none; outline-offset: 0; box-shadow: var(--ring); }", page, StringComparison.Ordinal);
        Assert.Contains("--ring: 0 0 0 3px rgba(31, 79, 168, .35);", PanelFiles.Read("css/base.css"), StringComparison.Ordinal);
        Assert.Contains("button:disabled, button:disabled:hover { opacity: .45; cursor: not-allowed; }", page, StringComparison.Ordinal);
        // Chip: line height 1.35, PR 30 px high, pills, queue chips, counter
        Assert.Contains("white-space: nowrap; border: 0; line-height: 1.35; text-decoration: none;", page, StringComparison.Ordinal);
        Assert.Contains(".chip.pr { padding: 5px 12px; min-height: 30px; border-radius: 6px; font-size: 13.5px; font-weight: 600;", page, StringComparison.Ordinal);
        Assert.Contains(".chip.pill { border-radius: 9px; padding: 1px 8px; font-size: 11.5px; font-weight: 400; }", page, StringComparison.Ordinal);
        Assert.Contains(".chip.q-on { border-radius: 10px; padding: 3px 9px; font-size: 12.5px; font-weight: 400;", page, StringComparison.Ordinal);
        Assert.Contains(".chip.on { outline: 2px solid var(--ink); outline-offset: 1px; }", page, StringComparison.Ordinal);
        Assert.Contains("font-size: 12px; font-weight: 600; line-height: 1.35;", page, StringComparison.Ordinal);
        // «⋯» menu items: the focused item has the blue inset ring and no outline offset
        Assert.Contains(".task-menu .menu-item:focus-visible { outline: none; outline-offset: 0; background: var(--menu-focus); box-shadow: inset 0 0 0 2px rgba(31, 79, 168, .35); }", PanelFiles.Read("css/menus.css"), StringComparison.Ordinal);
    }

    [Fact]
    public void Steps_window_and_task_rows_keep_the_values_fitted_to_the_mockup()
    {
        var bricks = PanelFiles.Read("js/bricks.js");
        var page = PanelFiles.Read("css/bricks.css");
        var board = PanelFiles.Read("css/board.css");

        // the brick of a closed task names its end and the date (StatesRows: «Смержена» / «Снята на реализации»)
        Assert.Contains("T(\"Смержена\", \"Merged\")", bricks, StringComparison.Ordinal);
        Assert.Contains("T(\"Снята на \" + AT_RU[stage]", bricks, StringComparison.Ordinal);
        // the «⋯» button of a row is regular weight (TaskRow)
        Assert.Contains("font-size: 18px; font-weight: 400; color: var(--muted)", PanelFiles.Read("css/menus.css"), StringComparison.Ordinal);
        // «Все шаги» button and window (TaskRow, BoardSplitConsolePast): the width of the brick row, 6 px padding, 18 px marks, 24 px links
        Assert.Contains("padding: 0 12px; min-height: 46px; border-radius: 8px;", page, StringComparison.Ordinal);
        Assert.DoesNotContain("width: 400px", page, StringComparison.Ordinal);  // the window spans the brick row: left 20 px, right 0
        Assert.Contains("z-index: 12; right: 0; max-height: 460px;", page, StringComparison.Ordinal);
        Assert.Contains(".steppop .sph { display: flex; align-items: center; gap: 8px; padding: 6px 8px 8px; }", page, StringComparison.Ordinal);
        Assert.Contains(".sprow { display: flex; align-items: flex-start; gap: 10px; padding: 8px; border-radius: 8px;", page, StringComparison.Ordinal);
        // no one-sided accent stripes; the pulse of a running step is one shared keyframe set
        Assert.DoesNotContain("inset 3px 0 0", PanelFiles.Read("css/bricks.css"), StringComparison.Ordinal);
        Assert.Contains(".tdot.moving.live { animation: aiflow-pulse 1.6s ease-out infinite; }", board, StringComparison.Ordinal);
        Assert.Contains(".sprow.cur.k-run .spmark { animation: aiflow-pulse 1.6s ease-out infinite; }", page, StringComparison.Ordinal);
        Assert.Contains(".spmark { flex: none; width: 18px; height: 18px; margin-top: 1px;", page, StringComparison.Ordinal);
        Assert.Contains(".splink { height: 24px; min-height: 0; padding: 0 8px; border-radius: 6px; font-size: 11.5px; font-weight: 500;", page, StringComparison.Ordinal);
        // task row: the dot of a row that waits for the user has the word colour, the time of a brick has the normal line height
        Assert.Contains(".tdot.waiting { background: var(--w-wait); }", board, StringComparison.Ordinal);
        Assert.Contains(".brick .bt { font-size: 11.5px; line-height: normal; opacity: .85; }", page, StringComparison.Ordinal);
        // goal: «достигнута» has the --ok-text colour (#1F5E33), the time of the goal-session brick is not dimmed
        Assert.Contains(".tword.ok { color: var(--ok-text); }", board, StringComparison.Ordinal);
        Assert.Contains("reached: [[\"достигнута\", \"reached\"], \"ok\"]", PanelFiles.Read("js/goals.js"), StringComparison.Ordinal);
        Assert.Contains(".gbwrap .brick .bt { opacity: 1; }", page, StringComparison.Ordinal);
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
    public void Stats_tab_has_the_mockup_header_with_a_period_radiogroup_and_no_old_selects()
    {
        var page = PanelFiles.Read("ui.html");
        var css = PanelFiles.Read("css/stats.css");
        var shell = PanelFiles.Read("css/shell.css");

        Assert.DoesNotContain("id=\"dperiod\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"dproj\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"stats\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"statsbody\"", page, StringComparison.Ordinal);
        // three periods, the week first and checked; «Все проекты» clears the project chosen on the left
        var group = page[page.IndexOf("id=\"dperiods\"", StringComparison.Ordinal)..];
        group = group[..group.IndexOf("</span>", StringComparison.Ordinal)];
        Assert.Contains("role=\"radiogroup\"", page[page.IndexOf("class=\"seg dper\"", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Equal(3, group.Split("role=\"radio\"").Length - 1);
        Assert.Contains("data-dperiod=\"7\" aria-checked=\"true\"", group, StringComparison.Ordinal);
        Assert.Contains("data-stats-all", page, StringComparison.Ordinal);
        Assert.Contains("[data-usage-all], [data-stats-all]", PanelFiles.Read("js/version.js"), StringComparison.Ordinal);
        // the page is centered like «Расход» and draws no one-sided accent stripes
        Assert.Contains("max-width: 1400px; width: 100%; margin: 0 auto 36px;", css, StringComparison.Ordinal);
        Assert.Contains("[data-panel=\"stats\"]", shell, StringComparison.Ordinal);
        Assert.DoesNotContain("border-left", css, StringComparison.Ordinal);
        Assert.DoesNotContain("inset 3px", css, StringComparison.Ordinal);
        Assert.DoesNotContain("renderStats", PanelFiles.Read("js/usage.js"), StringComparison.Ordinal);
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
    public void Red_base_alert_has_the_short_tail_only_for_a_red_integration_branch()
    {
        var page = PanelFiles.Read("js/render.js");

        // integration_red without a title and not a rerun: the mockup tail; the other cases keep hold.lifts
        Assert.Contains("const redTail = hold && !hold.title && !hold.rerun && (hold.reasons || []).includes(\"integration_red\")", page, StringComparison.Ordinal);
        Assert.Contains("? T(\"ревью и мерж — после зелёной сборки\", \"review and merge — after a green build\") : esc(hold && hold.lifts);", page, StringComparison.Ordinal);
        Assert.Contains("${T(\": задачи планируются и пишутся как обычно, \", \": tasks are planned and written as usual, \")}${redTail}.</span>", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Failed_build_link_in_the_hold_chip_is_not_underlined()
    {
        Assert.Contains(".chip.q-paused a { text-decoration: none; }", PanelFiles.Read("css/board.css"), StringComparison.Ordinal);
        // the goal header row does not wrap: only the title shrinks
        Assert.Contains(".goal-group > .tl1 .glead { display: flex; align-items: center; gap: 10px; flex: 0 1 auto; min-width: 0; }", PanelFiles.Read("css/goals.css"), StringComparison.Ordinal);
    }

    [Fact]
    public void Plugin_template_has_all_placeholders()
    {
        PanelAssets.Create(PanelFiles.Read("ui.html"), [], [], []);
    }

    private static Dictionary<string, byte[]> Files(string kind) =>
        PanelFiles.Names()
            .Where(n => n.StartsWith(kind + "/", StringComparison.Ordinal))
            .ToDictionary(n => n[(kind.Length + 1)..], n => System.Text.Encoding.UTF8.GetBytes(PanelFiles.Read(n)), StringComparer.Ordinal);

    [Fact]
    public void Assets_accept_the_page_with_every_style_and_module_it_references()
    {
        var assets = PanelAssets.Create(PanelFiles.Read("ui.html"), [], [], [], css: Files("css"), js: Files("js"));

        Assert.Equal(Files("js").Keys.Order(StringComparer.Ordinal), assets.Js.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Files("css").Keys.Order(StringComparer.Ordinal), assets.Css.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("js", "main.js", "js/main.js (ui.html)")]
    [InlineData("js", "state.js", "js/state.js (js/")]
    [InlineData("js", "core.js", "js/core.js (js/")]
    [InlineData("css", "base.css", "css/base.css (ui.html)")]
    [InlineData("css", "window.css", "css/window.css (ui.html)")]
    public void Start_fails_when_a_referenced_style_or_module_is_not_embedded(string kind, string missing, string named)
    {
        var css = Files("css");
        var js = Files("js");
        (kind == "css" ? css : js).Remove(missing);

        var error = Assert.Throws<InvalidOperationException>(
            () => PanelAssets.Create(PanelFiles.Read("ui.html"), [], [], [], css: css, js: js));

        Assert.Contains(named, error.Message, StringComparison.Ordinal);
    }
}
