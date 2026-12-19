using System.Net;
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

        Assert.Contains("id=\"pset\"", html, StringComparison.Ordinal);
        // the gear stands in the project heading right after the folder icon, not among the queue buttons
        Assert.Contains("folderBtn(k)}${psBtn}</h2>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"pacts\">${qbtn}${forget}</div>", html, StringComparison.Ordinal);
        Assert.Contains("data-psettings=\"${k}\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"rmproj\"", html, StringComparison.Ordinal);
        // the per-project forms live inside the modal, after its opening tag
        var modal = html.IndexOf("id=\"pset\"", StringComparison.Ordinal);
        foreach (var id in new[] { "rmform", "descform", "testform", "coordset", "explorer" })
        {
            Assert.True(html.IndexOf($"id=\"{id}\"", StringComparison.Ordinal) > modal, id);
        }
    }

    [Fact]
    public async Task Page_adds_and_removes_projects_through_dialogs_and_shows_ci_on_project_rows()
    {
        using var user = await _host.UserAsync();

        var html = await user.GetStringAsync("/");

        // «+» at the heading of the list: hidden until the state says the panel is the service one
        Assert.Contains("<button type=\"button\" class=\"addp\" id=\"addproj\" hidden aria-label=\"Добавить проект\"", html, StringComparison.Ordinal);
        Assert.Contains("$(\"addproj\").hidden = !(s.service && !SERVER)", html, StringComparison.Ordinal);
        foreach (var id in new[] { "addp-dir", "addp-checks", "addp-name", "addp-base", "addp-par", "addp-pick" })
        {
            Assert.Contains($"id=\"{id}\"", html, StringComparison.Ordinal);
        }

        Assert.Contains("action: \"probe_project\"", html, StringComparison.Ordinal);
        Assert.Contains("action: \"add_project\"", html, StringComparison.Ordinal);
        Assert.Contains("origin не задан — PR и CI не будут видны", html, StringComparison.Ordinal);
        Assert.Contains("проект уже есть в службе", html, StringComparison.Ordinal);
        // remove confirm: the sentence about working sessions only when there are some
        Assert.Contains("Убрать проект ${p.name} из службы?", html, StringComparison.Ordinal);
        Assert.Contains("const now = n ? \" \" + T(`Сейчас в работе ${n} ${plRu(n, \"сессия\", \"сессии\", \"сессий\")}", html, StringComparison.Ordinal);
        // the base CI chip in the project row of the left list, the PR CI chip in the first line of a step card
        // and the CD chip of the last merge right after it
        Assert.Contains("${rowCiChip(p)}${rowCdChip(p)}</span>${projBar(c)}", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"sci\">${ciChip(me, t)}</span>", html, StringComparison.Ordinal);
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
    public void Plugin_page_loads_xterm_and_the_terminal_font_from_its_own_folders()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        Assert.Contains("<link rel=\"stylesheet\" href=\"vendor/xterm.css\">", page, StringComparison.Ordinal);
        Assert.Contains("<script nonce=\"__AIFLOW_NONCE__\" src=\"vendor/xterm.js\"></script>", page, StringComparison.Ordinal);
        Assert.Contains("<script nonce=\"__AIFLOW_NONCE__\" src=\"vendor/addon-fit.js\"></script>", page, StringComparison.Ordinal);
        Assert.Contains("<script nonce=\"__AIFLOW_NONCE__\" src=\"vendor/addon-webgl.js\"></script>", page, StringComparison.Ordinal);
        Assert.Contains("url(\"fonts/jetbrains-mono-latin-wght-normal.woff2\")", page, StringComparison.Ordinal);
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
    }

    [Fact]
    public void Coordinator_button_opens_the_home_chat_and_is_hidden_in_the_hub()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        Assert.Contains("id=\"coordbtn\"", page, StringComparison.Ordinal);
        Assert.Contains("$(\"coordbtn\"), document.querySelector('.tabs [data-tab=\"stats\"]')]) el.hidden = true;", page,
            StringComparison.Ordinal);
        // the tab of the coordinator asks for the chat of the home folder, with no project
        Assert.Contains("postAction({ action: \"open_orchestrator\", home: true, target: \"panel\" })", page, StringComparison.Ordinal);
        Assert.Contains("project === CON_HOME ? \"h\"", page, StringComparison.Ordinal);
        // untrusted home: the trust step with its hint, polling of home_trusted and one automatic retry
        Assert.Contains("action: \"home_trusted\"", page, StringComparison.Ordinal);
        Assert.Contains("Claude Code ещё не доверяет папке aiflow", page, StringComparison.Ordinal);
        Assert.Contains("Claude Code does not trust the aiflow folder yet", page, StringComparison.Ordinal);
        Assert.Contains("if (d.trust)", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_page_has_five_sections_and_saves_the_machine_settings()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // the nav: one button per card, the current one marked with aria-current
        foreach (var id in new[] { "st-gen", "st-ver", "st-node", "st-con", "st-lim" })
        {
            Assert.Contains($"data-stsec=\"{id}\"", page, StringComparison.Ordinal);
            Assert.Contains($"<section class=\"st-card\" id=\"{id}\"", page, StringComparison.Ordinal);
        }

        Assert.Contains("b.setAttribute(\"aria-current\", b.dataset.stsec === id ? \"true\" : \"false\")", page, StringComparison.Ordinal);
        // the machine settings need no project: read with get_machine_settings, saved each with its own action
        Assert.Contains("postAction({ action: \"get_machine_settings\" })", page, StringComparison.Ordinal);
        foreach (var action in new[] { "set_session_open", "set_console_keep_tabs", "set_limits_warn_percent", "set_limits_pace_notify", "set_limits_on_exhausted" })
        {
            Assert.Contains($"saveMachine(\"{action}\"", page, StringComparison.Ordinal);
        }

        // JSON types: a number for the threshold, booleans from the checkboxes
        Assert.Contains("\"limits_warn_percent\", Number(e.target.value)", page, StringComparison.Ordinal);
        Assert.Contains("\"console_keep_tabs\", e.target.checked", page, StringComparison.Ordinal);
        // the opencode key: a password field, sent once, never stored by the page
        Assert.Contains("id=\"stockeyin\" class=\"st-in\" type=\"password\"", page, StringComparison.Ordinal);
        Assert.Contains("postAction({ action: \"set_opencode_key\", value })", page, StringComparison.Ordinal);
        var start = page.IndexOf("function ocKeyForm(open)", StringComparison.Ordinal);
        var end = page.IndexOf("finally { btn.disabled = false; }", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "the opencode key form code was not found");
        var keyCode = page[start..end];
        Assert.Contains("$(\"stockeyin\").value = \"\";", keyCode, StringComparison.Ordinal);
        foreach (var leak in new[] { "localStorage", "sessionStorage", "console.", "innerHTML", "textContent = value" })
        {
            Assert.DoesNotContain(leak, keyCode, StringComparison.Ordinal);
        }
        // the server shows only the version: the machine cards and their nav items are hidden there
        Assert.Contains("for (const el of [$(\"st-gen\"), $(\"stnav-gen\"), $(\"st-node\"), $(\"stnav-node\"), $(\"st-con\"), $(\"stnav-con\"), $(\"st-lim\"), $(\"stnav-lim\")]) el.hidden = true;",
            page, StringComparison.Ordinal);
    }

    [Fact]
    public void Coordinator_and_help_buttons_sit_on_top_of_the_project_list_not_in_the_header()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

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
        var page = File.ReadAllText(PluginFile("ui.html"));

        // the collapse button ends the tab row; the strip has expand, steps with the waiting count and one button per console
        Assert.Contains("id=\"stepsrail\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"railbar\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"railexp\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"railsteps\"", page, StringComparison.Ordinal);
        Assert.Contains("data-railcon=", page, StringComparison.Ordinal);
        // 44px strip at the wide layout; the column stays in the DOM, so the terminals keep running
        Assert.Contains("grid-template-columns: 312px minmax(0, 1fr) 44px;", page, StringComparison.Ordinal);
        // the shell follows the mockup: projects column 312px, header inset 24px, tab count and "+" drawn as in the mockup
        Assert.Contains(".split { display: grid; grid-template-columns: 312px minmax(0, 1fr) var(--steps-w, 384px);", page, StringComparison.Ordinal);
        Assert.Contains("padding: 0 24px; }", page, StringComparison.Ordinal);
        Assert.Contains("<svg class=\"pl\" viewBox=\"0 0 16 16\"", page, StringComparison.Ordinal);
        // the tab strip colour is a theme token (it has a dark counterpart), and the 1366 drawer covers the header like the mockup
        Assert.Contains("background: var(--tabs-bg);", page, StringComparison.Ordinal);
        Assert.Contains(".steps { position: fixed; top: 0; right: 0; bottom: 0;", page, StringComparison.Ordinal);
        Assert.Contains(".split.rail .steps { display: none; }", page, StringComparison.Ordinal);
        // the state is remembered; storage failures are swallowed
        Assert.Contains("aiflow.stepsRail", page, StringComparison.Ordinal);
        Assert.Matches(@"try\s*\{[^}]*localStorage\.getItem\(RAIL_KEY\)[^}]*\}\s*catch", page);
        Assert.Matches(@"try\s*\{[^}]*localStorage\.setItem\(RAIL_KEY[^}]*\}\s*catch", page);
        // opening a session from the board expands the column
        Assert.Matches(@"railSet\(false\);\s*return conOpen\(action", page);
        // the strip is not part of the torn-off console window
        Assert.Contains("html.conwin .railbar", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Step_card_opens_the_session_and_the_task_row_shows_one_brick()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // the step name of the card is a button that opens the session chat (not in the hub)
        Assert.Contains("<button type=\"button\" class=\"sname slink\" data-act=\"open_session\"", page, StringComparison.Ordinal);
        Assert.Contains("const chat = !SERVER && t.session && t.session.id;", page, StringComparison.Ordinal);
        // the row has one brick, the current step (the last one of a closed task): no folds of passed or upcoming steps
        Assert.Contains("const rowStep = (t) => Math.max(0, Math.min(t.stage ?? 0, STATIONS.length - 1));", page, StringComparison.Ordinal);
        Assert.Contains("const stage = rowStep(t);", page, StringComparison.Ordinal);
        Assert.DoesNotContain("brick fold", page, StringComparison.Ordinal);
        Assert.DoesNotContain("brick refold", page, StringComparison.Ordinal);
        Assert.DoesNotContain("data-unfold", page, StringComparison.Ordinal);
        Assert.DoesNotContain("unfoldedNext", page, StringComparison.Ordinal);
        Assert.DoesNotContain("пройденные шаги сложены", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_row_names_the_goal_round_and_the_narrow_steps_panel_closes_on_an_outside_click()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // the goal row is not a task of the count, but a goal that needs you counts as waiting; the goal round replaces only the plain "tasks: N"
        Assert.Contains("if (t.kind === \"goal\") { if (goalNeedsYou(t)) c.needs++; continue; }", page, StringComparison.Ordinal);
        Assert.Contains("T(\"цель ждёт вас\", \"the goal is waiting for you\")", page, StringComparison.Ordinal);
        Assert.Contains("T(`цель: круг ${goal.goal_info.round}/${goal.goal_info.max} · задач: ${c.live}`", page, StringComparison.Ordinal);
        var sub = page.IndexOf("function projSub(", StringComparison.Ordinal);
        var asks = page.IndexOf("if (goal && goalNeedsYou(goal)) return [\"wait\"", sub, StringComparison.Ordinal);
        var waits = page.IndexOf("if (c.needs) return [\"wait\"", sub, StringComparison.Ordinal);
        var goal = page.IndexOf("if (goal) return [\"goal\"", sub, StringComparison.Ordinal);
        var plain = page.IndexOf("if (c.live) return [\"\", T(`задач: ${c.live}`", sub, StringComparison.Ordinal);
        // as in BoardSplit: the goal's own question first («цель ждёт вас»), then «ждут вас: N из M»
        Assert.True(sub < asks && asks < waits && waits < goal && goal < plain);
        Assert.Contains(".prow .psub.goal { color: var(--goal-text); }", page, StringComparison.Ordinal);
        // narrow screen: a click on the board, the project list or the header closes the slide-out steps panel
        Assert.Contains("if (stepsOpen && matchMedia(\"(max-width: 1439px)\").matches && !e.target.closest(\"#steps\") && e.target.closest(\".board, .plist, header.top\")", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Goal_is_a_board_group_with_a_round_log_a_steps_group_and_a_form_type()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // board: a goal renders as a group; its round tasks are inside it, not again as plain rows
        Assert.Contains("const any = (t) => t.goal_info ? goalGroup(t) : row(t);", page, StringComparison.Ordinal);
        Assert.Contains("const isKid = t => !!t.goal && goalRows.has(t.goal)", page, StringComparison.Ordinal);
        // the group lists only its own rows: an open task of an ended goal stays a plain active row, never twice
        Assert.Contains("const mine = p.tasks.filter(c => isKid(c) && c.goal === t.id", page, StringComparison.Ordinal);
        Assert.Contains("одобряет очередь", page, StringComparison.Ordinal);
        // round log popover with the "решение" button that opens the goal session
        Assert.Contains("data-glog=", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Журнал кругов\", \"Round log\")", page, StringComparison.Ordinal);
        Assert.Contains("T(\"решение\", \"decision\")", page, StringComparison.Ordinal);
        // right panel: a "Цели" group first; human and out goals carry their actions
        Assert.Contains("const STEP_GROUPS = [[\"goal\", [\"Цели\", \"Goals\"]]", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Ещё круги…\", \"More rounds…\")", page, StringComparison.Ordinal);
        Assert.Contains("data-goal-rounds=\"${id}\" data-n=\"5\"", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Снять цель\", \"Cancel the goal\")", page, StringComparison.Ordinal);
        Assert.Contains("await postAction({ action: \"goal_rounds\", project: key, id, value: n });", page, StringComparison.Ordinal);
        // the task form: type selector; a goal posts kind and the round limit
        Assert.Contains("role=\"radiogroup\" aria-labelledby=\"ftypel\"", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Кругов не больше\", \"Rounds at most\")", page, StringComparison.Ordinal);
        Assert.Contains("kind: \"goal\", goal_rounds: got.rounds", page, StringComparison.Ordinal);
        // goal colours are tokens
        Assert.Contains("--goal-strong: #4B3A86;", page, StringComparison.Ordinal);
        Assert.Contains(".brick.g-deciding { background: var(--goal-strong); color: var(--on-goal); }", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Task_row_head_opens_the_console_and_all_steps_window_lists_every_step()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // id and title are one button that opens the current session in the console
        Assert.Contains("const head = target ? `<button type=\"button\" class=\"${headCls}\" ${ssAttrs(p, t, target.key)}", page, StringComparison.Ordinal);
        Assert.Contains("const headCls = `thead${opened ? \" con\" : \"\"}`;", page, StringComparison.Ordinal);
        // hovering the head outlines the brick it would open; the session open in the console has a solid outline
        Assert.Contains(".trow:has(button.thead:hover, button.thead:focus-visible) .brick.pv", page, StringComparison.Ordinal);
        Assert.Contains(".brick.opened", page, StringComparison.Ordinal);
        // the head opens the latest session of the current step, else the latest of the task; the dashed outline is on the current brick
        Assert.Contains("return ssLast(ssOfStep(t, rowStep(t))) || ssLast(ssItems(t));", page, StringComparison.Ordinal);
        Assert.Contains("const ring = opened && own.some(s => s.key === opened) ? \" opened\" : pv ? \" pv\" : \"\";", page, StringComparison.Ordinal);
        // the brick name, the round halves and the window links open sessions through the same conItem path
        Assert.Contains("class=\"bh go\" ${ssAttrs(p, t, target.key)}", page, StringComparison.Ordinal);
        Assert.Contains("class=\"rh ${s}${ring}\" ${ssAttrs(p, t, key)}", page, StringComparison.Ordinal);
        Assert.Contains("${can ? \" \" + ssAttrs(p, t, key) : \" disabled\"}", page, StringComparison.Ordinal);
        Assert.Contains("const ssAttrs = (p, t, key) => `data-sstep=", page, StringComparison.Ordinal);
        Assert.Contains("if (ss) return conItem(ss.dataset.project, ss.dataset.id, ss.dataset.sstep);", page, StringComparison.Ordinal);
        // the "All steps" button and its window
        Assert.Contains("data-steps=\"${esc(me)}\" aria-haspopup=\"dialog\" aria-expanded=\"${open}\"", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Все шаги\", \"All steps\")", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Шаги задачи\", \"Task steps\")", page, StringComparison.Ordinal);
        Assert.Contains(".steppop { position: absolute;", page, StringComparison.Ordinal);
        // a session of another step in the console: a dot on the button, a tooltip, a label on the link
        Assert.Contains("T(\"В консоли открыта сессия другого шага. \"", page, StringComparison.Ordinal);
        Assert.Contains("T(\" · в консоли\", \" · in the console\")", page, StringComparison.Ordinal);
        // the window closes on Esc, on the cross and after a session is picked
        Assert.Contains("if (e.key === \"Escape\" && openSteps", page, StringComparison.Ordinal);
        Assert.Contains("if (inPop && !e.target.closest(\"[data-sstep], [data-steps-close]\")) return;", page, StringComparison.Ordinal);
        // a click outside closes it before the CI chip and other early handlers run
        Assert.Matches(@"document\.addEventListener\(""click"", \(e\) => \{\s*const sb = e\.target\.closest\(""\[data-steps\]""\);[\s\S]*?stepsDrop\(\);[\s\S]*?const cr = e\.target\.closest\(""\[data-ci-rerun\]""\);", page);
        // the external terminal stays in the menu, local mode only
        Assert.Contains("T(\"Во внешнем терминале\", \"In an external terminal\")", page, StringComparison.Ordinal);
        Assert.Contains("const ext = SERVER ? \"\" : extSid(t);", page, StringComparison.Ordinal);
        Assert.Contains("act(\"open_session\", ext.dataset.project, ext.dataset.id, undefined, undefined, ext.dataset.ext, true)", page, StringComparison.Ordinal);
        // the board follows the console at once, not on the next poll
        Assert.Matches(@"function conShow\(key\) \{[\s\S]*?boardRepaint\(\);[\s\S]*?\n\}", page);
        Assert.Matches(@"async function conClose\(key\) \{[^}]*conRemove\(c\);\s*boardRepaint\(\);", page);
        Assert.Contains("else { conSave(); conPaint(); boardRepaint(); }", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Idle_and_continued_step_sessions_open_in_the_console()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // an idle session (its turn is over, it lives on) opens in the terminal like a working one
        Assert.Contains("s.state === \"waiting\" || s.state === \"idle\");", page, StringComparison.Ordinal);
        Assert.Contains("idle: T(\"ждёт хода\", \"idle\")", page, StringComparison.Ordinal);
        Assert.Contains("сессия шага ждёт хода", page, StringComparison.Ordinal);
        // a stopped session with a continuation opens the continuation: open_session with the old sid answers moved
        Assert.Contains("const next = s.kind === \"claude\" && !live ? ssContinuation(items, s.sid) : null;", page, StringComparison.Ordinal);
        Assert.Contains("x.continues === at", page, StringComparison.Ordinal);
        // a console tab follows the continuation of its session once, and only when there is one
        Assert.Contains("} else if (!CON_WIN) conFollow(c, t);", page, StringComparison.Ordinal);
        Assert.Contains("if (!items.some(x => x.kind === \"claude\" && x.continues === c.sid)) return;", page, StringComparison.Ordinal);
        Assert.Contains("c.followed = old;", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Console_header_has_the_session_picker_modes_and_the_wide_toggle()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // the strip of session chips is replaced by the header picker; a picked row goes through conItem
        Assert.DoesNotContain("conStrip", page, StringComparison.Ordinal);
        Assert.DoesNotContain("cstrip", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Все сессии задачи по шагам\", \"All the task's sessions by step\")", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Сессии задачи\", \"The task's sessions\")", page, StringComparison.Ordinal);
        Assert.Contains("if (items.length < 2) return roleText", page, StringComparison.Ordinal);
        Assert.Matches(@"const pk = e\.target\.closest\(""\[data-cpick\]""\);[\s\S]*?conItem\(pc\.project, pc\.task, pk\.dataset\.cpick\)", page);
        Assert.Contains(".cpick { position: absolute; top: 46px; left: 12px; z-index: 20; width: 340px;", page, StringComparison.Ordinal);
        // review rounds and goal rounds group the list
        Assert.Contains("T(`Ревью, раунд ${s.round}`", page, StringComparison.Ordinal);
        Assert.Contains("T(`Круг ${k} · решение`", page, StringComparison.Ordinal);
        Assert.Contains("T(\"сессия цели\", \"goal session\")", page, StringComparison.Ordinal);
        Assert.Contains("T(\"ждёт вас\", \"waits for you\")", page, StringComparison.Ordinal);
        // each mode has its own input hint; «Прервать» only while the session works
        foreach (var hint in new[]
        {
            "Сообщение в сессию · Enter — отправить, Shift+Enter — новая строка",
            "Ответ выбирается стрелками выше",
            "Только просмотр",
            "Сессия завершена — продолжить можно из меню задачи",
            "Сессия начнётся, когда до задачи дойдёт очередь",
        })
        {
            Assert.Contains(hint, page, StringComparison.Ordinal);
        }
        Assert.Contains("if (mode === \"live\") acts.push(`<button type=\"button\" class=\"cbtn\" data-cact=\"esc\"", page, StringComparison.Ordinal);
        Assert.Contains("T(\" · ещё не начат\", \" · not started yet\")", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Не начнётся, пока не готова: \"", page, StringComparison.Ordinal);
        Assert.Contains("T(\"общий чат aiflow · все проекты\"", page, StringComparison.Ordinal);
        // the wide toggle; the external terminal of a task console lives in the row menu, a project chat keeps the header button
        Assert.Contains("T(\"Вернуть доску\", \"Bring the board back\")", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Развернуть консоль на место доски\", \"Expand the console over the board\")", page, StringComparison.Ordinal);
        Assert.Contains("if (e.target.closest(\"#stepsrail\")) { CON.wide = false;", page, StringComparison.Ordinal);
        Assert.Contains("if (!c.task && c.project !== CON_HOME && c.state !== \"none\" && !readOnly) {", page, StringComparison.Ordinal);
        Assert.Contains("else if (a === \"external\") act(conAction(c)", page, StringComparison.Ordinal);
        // an open task without a session opens the none console from its row head; a finished one does not
        Assert.Contains("const noneYet = !SERVER && !(t.session && t.session.id) && !isClosed(t) && t.state !== \"answered\";", page, StringComparison.Ordinal);
        Assert.Contains("!SERVER && (t.session && t.session.id || noneYet) ? `<button type=\"button\" class=\"${headCls}\" data-act=\"open_session\"", page, StringComparison.Ordinal);
        // closing a tab never stops the session
        Assert.Contains("T(\"Закрыть консоль (сессия продолжит работать)\"", page, StringComparison.Ordinal);
        // the viewer: HH:MM stamps and a subagent chip
        Assert.Contains("<span class=\"when\">${esc(hhmm(m.at))}</span>", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Сабагент: показать\", \"Subagent: show\")", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Board_states_loading_offline_no_tasks_no_projects()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // loading: the skeleton stands in all three columns until the first answer replaces it
        Assert.Matches(@"<div id=""plistrows"">\s*<div class=""prow""><button[^>]*disabled[^>]*>.*?подключение к службе…", page);
        Assert.Matches(@"<div id=""steplist""><div class=""sskel""", page);
        // the service does not answer: the banner sits in the board column, the header says so, the retry button is there
        Assert.Matches(@"<div class=""board"">\s*<div class=""banner"" id=""offline"" hidden>", page);
        Assert.Contains("служба не отвечает", page, StringComparison.Ordinal);
        Assert.Contains("следующая попытка через ${left} с.", page, StringComparison.Ordinal);
        Assert.Contains("<code>aiflow status</code>", page, StringComparison.Ordinal);
        Assert.Contains("if (e.target.closest(\"#offretry\")) return loadStamped();", page, StringComparison.Ordinal);
        // the way back needs no reload: an answer hides the banner, then the board is painted from it
        Assert.Matches(@"const s = \(await api\(""GET"", ""/api/state""\)\)\.data;\s*hideOffline\(\);", page);
        Assert.Contains("showOffline(e.status ? e.message : \"\", !e.status);", page, StringComparison.Ordinal);
        // data already shown: the board is not reset, the banner carries the time of the last data and a countdown; the
        // board, the right column, the rail and (as the task asks) the project list are dimmed, the banner is not
        Assert.Contains(".is-off .plist { opacity: .6; }", page, StringComparison.Ordinal);
        Assert.Contains("Ниже — данные на ${tm};", page, StringComparison.Ordinal);
        Assert.Contains("следующая попытка через ${left} с.", page, StringComparison.Ordinal);
        Assert.Contains(".is-off .tabpanel { opacity: .55; }", page, StringComparison.Ordinal);
        Assert.Contains("html:not(.conwin) .is-off .steps, .is-off .railbar { opacity: .6; }", page, StringComparison.Ordinal);
        var show = page[page.IndexOf("function showOffline", StringComparison.Ordinal)..page.IndexOf("function tickOffline", StringComparison.Ordinal)];
        Assert.DoesNotContain("innerHTML", show, StringComparison.Ordinal);
        Assert.Contains("document.body.classList.remove(\"is-off\");", page, StringComparison.Ordinal);
        // projects without tasks: a header only, the toast says what emptied the board
        Assert.Contains("const open = !bare && !projClosed.has(p.key);", page, StringComparison.Ordinal);
        Assert.Contains("Проектов нет — задач тоже.", page, StringComparison.Ordinal);
        Assert.Contains("Задача ${merged} смержена", page, StringComparison.Ordinal);
        // no projects: the invitation opens the dialog of the "+" button
        Assert.Contains("Служба работает, но не знает ни одного проекта.", page, StringComparison.Ordinal);
        Assert.Contains("if (e.target.closest(\"#addproj, [data-addproj]\")) return addProject();", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Plugin_page_loads_fonts_from_the_served_folder()
    {
        Assert.Contains("fonts/", File.ReadAllText(PluginFile("ui.html")), StringComparison.Ordinal);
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
        var page = File.ReadAllText(PluginFile("ui.html"));

        // project header: the base line is a flex row with a 5 px gap between its parts
        Assert.Contains(".phead .base { height: 34px; font-size: 13px; line-height: 1; color: var(--muted); display: flex; align-items: center; gap: 5px;", page, StringComparison.Ordinal);
        Assert.Contains(".gpast { display: flex; align-items: center; gap: 8px; padding: 2px 0;", page, StringComparison.Ordinal);
        Assert.Contains(".gcur { font-size: 11.5px; font-weight: 600; color: var(--goal-text); padding-top: 2px; }", page, StringComparison.Ordinal);
        Assert.Contains(".gnone { font-size: 12.5px; color: var(--faint); padding: 2px 0 4px; }", page, StringComparison.Ordinal);
        Assert.Contains(".goal-group > .tl1 .tid { font-weight: 650; }", page, StringComparison.Ordinal);
        Assert.Contains(".gsum { font-size: 12.5px; line-height: 1.4;", page, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"gkid\"", page, StringComparison.Ordinal);
        // round log: the footer note and the centred "решение" button
        Assert.Contains(".gfoot { padding: 8px; font-size: 12px; line-height: 1.4;", page, StringComparison.Ordinal);
        Assert.Contains(".gdec { flex: none; align-self: center; height: 24px;", page, StringComparison.Ordinal);
        Assert.Contains("font-size: 11.5px; font-weight: 400; white-space: nowrap;", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Overlays_keep_the_values_fitted_to_the_mockup()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // dialogs (Dialog, StatesOverlays): the window stands 240 px from the top, the close button is 24×24
        Assert.Contains("padding: min(240px, 22vh) 16px 16px;", page, StringComparison.Ordinal);
        Assert.Contains(".dialog .dh .icon-btn { padding: 4px; margin: 0; }", page, StringComparison.Ordinal);
        Assert.Contains(".dialog p.lead { line-height: 1.55; }", page, StringComparison.Ordinal);
        Assert.Contains(".dialog .note code { font-size: 12px; }", page, StringComparison.Ordinal);
        Assert.Contains(".dialog .checks.after b { font-weight: 600; }", page, StringComparison.Ordinal);
        Assert.Contains(".dialog .checks.paths code { font-size: 12.5px; line-height: normal; }", page, StringComparison.Ordinal);
        Assert.Contains("<textarea name=\"text\" rows=\"4\"></textarea>", page, StringComparison.Ordinal);
        // add project in its bad state (BoardSplitAddProjectBad)
        Assert.Contains(".scrim.addp-scrim { padding-top: min(170px, 16vh); }", page, StringComparison.Ordinal);
        Assert.Contains(".addp-dlg .pchecks.bad { background: var(--fail-soft); color: var(--fail-text);", page, StringComparison.Ordinal);
        Assert.Contains(".addp-dlg .pchecks .l { display: flex; gap: 8px; }", page, StringComparison.Ordinal);
        Assert.Contains(".addp-dlg p.foot { font-size: 12.5px; color: var(--muted); line-height: 1.45; }", page, StringComparison.Ordinal);
        // «⋯» menu (Menu), «?» legend (Legend), toast (Toast)
        Assert.Contains("box-shadow: var(--sh-menu); font-size: 13.5px; }", page, StringComparison.Ordinal);
        Assert.Contains(".dialog.tlegend .dh .icon-btn { padding: 6px; margin: -4px -6px 0 0; }", page, StringComparison.Ordinal);
        Assert.Contains(".tlegend p.foot code { font-size: 12.5px; }", page, StringComparison.Ordinal);
        Assert.Contains("min-height: 0; padding: 6px 8px; border-radius: 6px; line-height: 18px; }", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Buttons_and_chips_keep_the_values_fitted_to_the_mockup()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // Button: base look, every variant, hover, the 3 px focus ring (no outline), disabled
        Assert.Contains("border: 1px solid var(--line-strong); border-radius: 8px; min-height: 34px; padding: 0 14px; cursor: pointer;", page, StringComparison.Ordinal);
        Assert.Contains("button.primary:hover { background: var(--btn-hover); border-color: var(--btn-hover); }", page, StringComparison.Ordinal);
        Assert.Contains("button.danger:hover { background: var(--fail-fill); border-color: var(--fail-ring); }", page, StringComparison.Ordinal);
        Assert.Contains("button.ghost:hover { background: var(--ghost-hover); border-color: currentColor; }", page, StringComparison.Ordinal);
        Assert.Contains("button.quiet:hover { background: var(--step); border-color: transparent; }", page, StringComparison.Ordinal);
        Assert.Contains(":focus-visible { outline: none; outline-offset: 0; box-shadow: var(--ring); }", page, StringComparison.Ordinal);
        Assert.Contains("--ring: 0 0 0 3px rgba(31, 79, 168, .35);", page, StringComparison.Ordinal);
        Assert.Contains("button:disabled, button:disabled:hover { opacity: .45; cursor: not-allowed; }", page, StringComparison.Ordinal);
        // Chip: line height 1.35, PR 30 px high, pills, queue chips, counter
        Assert.Contains("white-space: nowrap; border: 0; line-height: 1.35; text-decoration: none;", page, StringComparison.Ordinal);
        Assert.Contains(".chip.pr { padding: 5px 12px; min-height: 30px; border-radius: 6px; font-size: 13.5px; font-weight: 600;", page, StringComparison.Ordinal);
        Assert.Contains(".chip.pill { border-radius: 9px; padding: 1px 8px; font-size: 11.5px; font-weight: 400; }", page, StringComparison.Ordinal);
        Assert.Contains(".chip.q-on { border-radius: 10px; padding: 3px 9px; font-size: 12.5px; font-weight: 400;", page, StringComparison.Ordinal);
        Assert.Contains(".chip.on { outline: 2px solid var(--ink); outline-offset: 1px; }", page, StringComparison.Ordinal);
        Assert.Contains("font-size: 12px; font-weight: 600; line-height: 1.35;", page, StringComparison.Ordinal);
        // «⋯» menu items: the focused item has the blue inset ring and no outline offset
        Assert.Contains(".task-menu .menu-item:focus-visible { outline: none; outline-offset: 0; background: var(--menu-focus); box-shadow: inset 0 0 0 2px rgba(31, 79, 168, .35); }", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Steps_window_and_task_rows_keep_the_values_fitted_to_the_mockup()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // the brick of a closed task names its end and the date (StatesRows: «Смержена» / «Снята на реализации»)
        Assert.Contains("T(\"Смержена\", \"Merged\")", page, StringComparison.Ordinal);
        Assert.Contains("T(\"Снята на \" + AT_RU[stage]", page, StringComparison.Ordinal);
        // the «⋯» button of a row is regular weight (TaskRow)
        Assert.Contains("font-size: 18px; font-weight: 400; color: var(--muted)", page, StringComparison.Ordinal);
        // «Все шаги» button and window (TaskRow, BoardSplitConsolePast): 400 px, 6 px padding, 18 px marks, 24 px links
        Assert.Contains("padding: 0 12px; min-height: 46px; border-radius: 8px;", page, StringComparison.Ordinal);
        Assert.Contains("width: 400px; max-width: calc(100vw - 32px); max-height: 460px;", page, StringComparison.Ordinal);
        Assert.Contains(".steppop .sph { display: flex; align-items: center; gap: 8px; padding: 6px 8px 8px; }", page, StringComparison.Ordinal);
        Assert.Contains(".sprow { display: flex; align-items: flex-start; gap: 10px; padding: 8px; border-radius: 8px;", page, StringComparison.Ordinal);
        Assert.Contains(".sprow.opened { box-shadow: inset 3px 0 0 var(--run); }", page, StringComparison.Ordinal);
        Assert.Contains(".spmark { flex: none; width: 18px; height: 18px; margin-top: 1px;", page, StringComparison.Ordinal);
        Assert.Contains(".splink { height: 24px; min-height: 0; padding: 0 8px; border-radius: 6px; font-size: 11.5px; font-weight: 500;", page, StringComparison.Ordinal);
        // task row: the dot of a row that waits for the user has the word colour, the time of a brick has the normal line height
        Assert.Contains(".tdot.waiting { background: var(--w-wait); }", page, StringComparison.Ordinal);
        Assert.Contains(".brick .bt { font-size: 11.5px; line-height: normal; opacity: .85; }", page, StringComparison.Ordinal);
        // goal: «достигнута» has the --ok-text colour (#1F5E33), the time of the goal-session brick is not dimmed
        Assert.Contains(".tword.ok { color: var(--ok-text); }", page, StringComparison.Ordinal);
        Assert.Contains("reached: [[\"достигнута\", \"reached\"], \"ok\"]", page, StringComparison.Ordinal);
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
    public void Red_base_alert_has_the_short_tail_only_for_a_red_integration_branch()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        // integration_red without a title and not a rerun: the mockup tail; the other cases keep hold.lifts
        Assert.Contains("const redTail = hold && !hold.title && !hold.rerun && (hold.reasons || []).includes(\"integration_red\")", page, StringComparison.Ordinal);
        Assert.Contains("? T(\"ревью и мерж — после зелёной сборки\", \"review and merge — after a green build\") : esc(hold && hold.lifts);", page, StringComparison.Ordinal);
        Assert.Contains("${T(\": задачи планируются и пишутся как обычно, \", \": tasks are planned and written as usual, \")}${redTail}.</span>", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Failed_build_link_in_the_hold_chip_is_not_underlined()
    {
        var page = File.ReadAllText(PluginFile("ui.html"));

        Assert.Contains(".chip.q-paused a { text-decoration: none; }", page, StringComparison.Ordinal);
        // the goal header row does not wrap: only the title shrinks
        Assert.Contains(".goal-group > .tl1 .glead { display: flex; align-items: center; gap: 10px; flex: 0 1 auto; min-width: 0; }", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Plugin_template_has_all_placeholders()
    {
        PanelAssets.Create(File.ReadAllText(PluginFile("ui.html")), [], [], []);
    }
}
