using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Server.Modes;
using Aiflow.Server.Tests.Nodes;
using Aiflow.Server.Tests.Panel;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Local;

/// <summary>The sign-in of the local panel: the one-time link, the cookie, the sign-in page and which routes need them.</summary>
[Collection(LocalCollection.Name)]
public sealed partial class PanelSignInTests() : LocalCase("en")
{
    private const string Token = LocalHost.Token;

    /// <summary>A clock whose wall time and monotonic time go together, and whose wall time can also be set alone.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;

        public DateTimeOffset Now { get; set; } = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => Now;

        public override long GetTimestamp() => _ticks;

        public void Pass(TimeSpan time)
        {
            Now += time;
            _ticks += time.Ticks;
        }
    }

    [GeneratedRegex("nonce-([^']+)'")]
    private static partial Regex CspNonce();

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex RouteParameter();

    private static Task<LocalHost> StartAsync(string token = Token) => LocalHost.StartAsync(s =>
    {
        s.AddSingleton<IProjectSource>(new FakeSource("secret-project"));
        s.AddSingleton<IActionTarget>(new FakeTarget());
        s.AddSingleton<ISessionFeed>(new OneSession());
    }, token: token);

    private sealed class OneSession : ISessionFeed
    {
        public IReadOnlyList<JsonObject>? Events(string sid, long after) => sid == "s1" ? [] : null;

        public JsonObject? Status(string sid) => sid == "s1" ? new JsonObject { ["status"] = "waiting" } : null;
    }

    // the path and the query of a sign-in link of this panel
    private static string LinkOf(LocalHost host, string token = Token) =>
        new Uri(new PanelSignIn(token).Link(host.Addresses[0] + "/")).PathAndQuery;

    // name=value of the cookie that an answer sets, or null
    private static string? CookieOf(Reply reply) =>
        reply.Response.Headers.TryGetValues("Set-Cookie", out var set) ? set.Single().Split(';')[0] : null;

    private static async Task<string> SignInAsync(LocalHost host)
    {
        var reply = await host.BrowseAsync(LinkOf(host));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        return CookieOf(reply)!;
    }

    [Fact]
    public void A_code_works_once_for_its_port_and_its_token_until_it_expires()
    {
        var clock = new ManualClock();
        var used = new UsedCodes(clock);
        clock.Pass(TimeSpan.FromSeconds(1));
        var signIn = new PanelSignIn(Token, clock, used);
        var code = signIn.Code(8765);
        var late = signIn.Code(8765);

        Assert.False(signIn.TryUse(code, 9000));
        Assert.False(new PanelSignIn("another-token", clock, used).TryUse(code, 8765));
        Assert.True(signIn.TryUse(code, 8765));
        Assert.False(signIn.TryUse(code, 8765));
        Assert.False(new PanelSignIn(Token, clock, used).TryUse(code, 8765)); // the next panel of the process on this port

        clock.Pass(PanelSignIn.Lifetime - TimeSpan.FromSeconds(1));
        Assert.True(signIn.TryUse(signIn.Code(8765), 8765));
        clock.Pass(TimeSpan.FromSeconds(2));
        Assert.False(signIn.TryUse(late, 8765));
    }

    [Fact]
    public void The_panels_of_a_process_share_the_used_codes_by_default()
    {
        PanelSignIn first = new(Token), second = new(Token);
        var code = first.Code(8765);

        Assert.True(first.TryUse(code, 8765));
        Assert.False(second.TryUse(code, 8765));
        Assert.True(second.TryUse(first.Code(8765), 8765));
    }

    [Fact]
    public void An_altered_code_does_not_work()
    {
        var clock = new ManualClock();
        var signIn = new PanelSignIn(Token, clock, new UsedCodes(clock));
        clock.Pass(TimeSpan.FromSeconds(1));
        var parts = signIn.Code(8765).Split('.');
        var later = (long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture) + 60_000).ToString(System.Globalization.CultureInfo.InvariantCulture);

        foreach (var code in new[]
                 {
                     string.Empty, ".", "..", "a.b.c", $"{later}.{parts[1]}.{parts[2]}", $"{parts[0]}.x{parts[1]}.{parts[2]}", $"{parts[0]}.{parts[1]}.",
                     $"{parts[0]}.{parts[1]}", $"{string.Join('.', parts)}.x", $" {string.Join('.', parts)}",
                 })
        {
            Assert.False(signIn.TryUse(code, 8765), code);
        }

        Assert.True(signIn.TryUse(string.Join('.', parts), 8765)); // the attempts did not use it
    }

    [Fact]
    public void A_code_made_before_the_start_of_the_process_does_not_work()
    {
        var clock = new ManualClock();
        var code = new PanelSignIn(Token, clock, new UsedCodes(clock)).Code(8765);
        clock.Pass(TimeSpan.FromSeconds(10));

        var restarted = new PanelSignIn(Token, clock, new UsedCodes(clock)); // a new process: it knows no used codes
        clock.Pass(TimeSpan.FromSeconds(1));

        Assert.False(restarted.TryUse(code, 8765));
        Assert.True(restarted.TryUse(restarted.Code(8765), 8765));
    }

    [Fact]
    public void A_clock_set_back_does_not_make_a_used_or_an_older_code_work_again()
    {
        var clock = new ManualClock();
        var signIn = new PanelSignIn(Token, clock, new UsedCodes(clock));
        clock.Pass(TimeSpan.FromMinutes(1));
        var code = signIn.Code(8765);
        Assert.True(signIn.TryUse(code, 8765));

        clock.Now -= TimeSpan.FromMinutes(30);

        Assert.False(signIn.TryUse(code, 8765));
        Assert.True(signIn.TryUse(signIn.Code(8765), 8765));
        clock.Pass(TimeSpan.FromMinutes(31)); // the wall time comes to the time of the used code again
        Assert.False(signIn.TryUse(code, 8765));
    }

    [Theory]
    [InlineData("http://127.0.0.1:8765/", "")]
    [InlineData("http://127.0.0.1:8765", "")]
    [InlineData("http://localhost:8765/", "")]
    [InlineData("http://127.0.0.1:8765/#open=p/t", "#open=p/t")]
    public void The_link_of_a_panel_page_keeps_its_fragment(string url, string hash)
    {
        var link = new PanelSignIn(Token).Link(url);

        Assert.StartsWith("http://127.0.0.1:8765/signin?code=", link, StringComparison.Ordinal);
        Assert.Equal(hash, new Uri(link).Fragment);
        Assert.DoesNotContain(Token, link, StringComparison.Ordinal);
        Assert.True(PanelSignIn.IsLink(link));
        Assert.Equal(link, new PanelSignIn(Token).Link(link));
    }

    [Theory]
    [InlineData("https://hub.example/")]
    [InlineData("http://hub.example:8765/")]
    [InlineData("https://127.0.0.1:8765/")]
    [InlineData("http://u@127.0.0.1:8765/")]
    [InlineData("http://127.0.0.1:8765/terminal/abc")]
    [InlineData("http://127.0.0.1:8765/?demo=x")]
    [InlineData("not an address")]
    public void Any_other_address_has_no_link(string url) => Assert.Equal(url, new PanelSignIn(Token).Link(url));

    [Fact]
    public async Task A_link_signs_the_browser_in_with_a_cookie_that_is_not_the_token()
    {
        await using var host = await StartAsync();

        var reply = await host.BrowseAsync(LinkOf(host));

        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/", reply.Response.Headers.Location!.ToString());
        Assert.True(reply.Response.Headers.CacheControl!.NoStore);
        var set = Assert.Single(reply.Response.Headers.GetValues("Set-Cookie"));
        var parts = set.Split("; ");
        Assert.Matches("^aiflow_panel_[0-9a-f]{8}=[A-Za-z0-9_-]{43}$", parts[0]);
        Assert.Equal(["httponly", "max-age=34560000", "path=/", "samesite=strict"], parts[1..].Select(p => p.ToLowerInvariant()).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Token, set, StringComparison.Ordinal);

        var page = await host.BrowseAsync("/", CookieOf(reply));
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains($"name=\"aiflow-token\" content=\"{Token}\"", page.Body, StringComparison.Ordinal);
        Assert.Equal(CookieOf(reply), CookieOf(page)); // renewed for a browser that is used
        Assert.Equal(HttpStatusCode.OK, (await host.BrowseAsync("/api/state", CookieOf(reply))).Status);
        Assert.Equal(HttpStatusCode.OK, (await host.BrowseAsync("/terminal/abc", CookieOf(reply))).Status);
    }

    [Fact]
    public async Task A_used_or_wrong_link_shows_the_sign_in_page_and_sets_no_cookie()
    {
        await using var host = await StartAsync();
        var link = LinkOf(host);
        var cookie = CookieOf(await host.BrowseAsync(link));

        foreach (var path in new[] { link, LinkOf(host, "another-token"), LinkOf(host) + "x", "/signin?code=" })
        {
            var reply = await host.BrowseAsync(path);

            Assert.Equal(HttpStatusCode.Unauthorized, reply.Status);
            Assert.Null(CookieOf(reply));
            Assert.Equal(!path.EndsWith("code=", StringComparison.Ordinal),
                reply.Body.Contains("This link was used already or is out of date.", StringComparison.Ordinal));
        }

        // a browser that is signed in goes to the panel with any link
        Assert.Equal(HttpStatusCode.SeeOther, (await host.BrowseAsync(link, cookie)).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await host.BrowseAsync("/signin", cookie)).Status);
    }

    [Fact]
    public async Task A_sign_in_works_on_every_panel_of_the_token_and_a_used_link_on_none()
    {
        await using var first = await StartAsync();
        await using var second = await StartAsync();
        await using var other = await StartAsync("another-token");
        var cookie = await SignInAsync(first);

        // a new port of the panel, or its next start
        Assert.Equal(HttpStatusCode.OK, (await second.BrowseAsync("/", cookie)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.BrowseAsync("/", cookie)).Status);
        var name = new PanelSignIn("another-token").CookieName;
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.BrowseAsync("/", $"{name}={cookie.Split('=')[1]}")).Status);

        var link = LinkOf(first);
        Assert.Equal(HttpStatusCode.SeeOther, (await first.BrowseAsync(link)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.BrowseAsync(link)).Status);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/terminal/abc")]
    [InlineData("/preview?project=p&task=t")]
    [InlineData("/signin")]
    public async Task The_sign_in_page_holds_no_token_and_no_project_and_runs_under_its_own_csp(string path)
    {
        await using var host = await StartAsync();

        var reply = await host.BrowseAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, reply.Status);
        Assert.Equal("text/html; charset=utf-8", reply.Response.Content.Headers.ContentType!.ToString());
        Assert.True(reply.Response.Headers.CacheControl!.NoStore);
        Assert.Contains("<html lang=\"en\">", reply.Body, StringComparison.Ordinal);
        Assert.Contains("<main lang=\"ru\" hidden>", reply.Body, StringComparison.Ordinal);
        Assert.Contains("<code>aiflow ui</code>", reply.Body, StringComparison.Ordinal);
        foreach (var bad in new[] { Token, "secret-project", "__", "aiflow-token", "\r" })
        {
            Assert.DoesNotContain(bad, reply.Body, StringComparison.Ordinal);
        }

        var nonce = CspNonce().Match(reply.Response.Headers.GetValues("Content-Security-Policy").Single()).Groups[1].Value;
        Assert.NotEmpty(nonce);
        var script = Assert.Single(Regex.Matches(reply.Body, "<script[^>]*>"));
        Assert.Equal($"<script nonce=\"{nonce}\">", WebUtility.HtmlDecode(script.Value));
    }

    [Fact]
    public async Task The_sign_in_page_of_a_preview_window_returns_to_its_address_with_the_query()
    {
        await using var host = await StartAsync();

        var page = (await host.BrowseAsync("/preview?project=p&task=t&path=%2Fcart")).Body;

        // The query is in the script only as `location.search`: the page of a signed-in browser opens it again.
        Assert.Contains("location.pathname === \"/preview\"", page, StringComparison.Ordinal);
        Assert.Contains("location.pathname + location.search", page, StringComparison.Ordinal);
        Assert.DoesNotContain("cart", page, StringComparison.Ordinal);
    }

    // what a browser may read before the sign-in, as the routes are mapped
    private static readonly HashSet<string> PublicRoutes = new(StringComparer.Ordinal)
    {
        "/signin", "/sw.js", "/offline.html", "/manifest.webmanifest", "/icon-192.png", "/icon-512.png", "/icon-maskable-512.png",
        "/assets/{file}", "/licenses/{file}",
    };

    // these ask for the token of the page itself, the cookie is not enough
    private static readonly HashSet<string> TokenRoutes = new(StringComparer.Ordinal)
    {
        "/api/terminals", "/api/terminal/{id}/ws", "/api/session/{sid}/history", "/api/session/{sid}/events", "/api/script_log",
    };

    [Fact]
    public async Task Every_read_route_needs_the_sign_in_except_the_public_ones()
    {
        await using var host = await StartAsync();
        var cookie = await SignInAsync(host);
        var routes = ((IEndpointRouteBuilder)host.App).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>() is not { HttpMethods.Count: > 0 } m || m.HttpMethods.Contains("GET"))
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/')).Distinct(StringComparer.Ordinal).ToList();
        Assert.Contains("/api/state", routes);
        Assert.Contains("/terminal/{id}", routes);
        Assert.Contains("/preview", routes);

        foreach (var route in routes)
        {
            var path = RouteParameter().Replace(route, "abc");
            var anonymous = await host.BrowseAsync(path);
            if (PublicRoutes.Contains(route))
            {
                Assert.True(anonymous.Status is not HttpStatusCode.Forbidden && (route == "/signin" || anonymous.Status != HttpStatusCode.Unauthorized), route);
                continue;
            }

            if (route is "/" or "/terminal/{id}" or "/preview")
            {
                Assert.Equal((route, HttpStatusCode.Unauthorized), (route, anonymous.Status));
            }
            else
            {
                Assert.Equal((route, HttpStatusCode.Forbidden), (route, anonymous.Status));
                Assert.Equal(route.StartsWith("/api/", StringComparison.Ordinal) ? "{\"error\":\"forbidden\"}" : "forbidden", anonymous.Body);
            }

            if (!TokenRoutes.Contains(route))
            {
                var browser = await host.BrowseAsync(path, cookie);
                Assert.False(browser.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, route);
            }

            if (route != "/api/terminal/{id}/ws") // it takes the token in its address only
            {
                var page = await host.GetAsync(path);
                Assert.False(page.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, route);
            }
        }
    }

    [Theory]
    [InlineData("/SW.JS")]
    [InlineData("/assets/")]
    [InlineData("/Assets/a.js")]
    [InlineData("/assets/a/b.js")]
    [InlineData("/terminal/assets/a.js")]
    [InlineData("/preview/x")]
    [InlineData("/Preview")]
    [InlineData("/icon-a/b.png")]
    [InlineData("/nothing")]
    [InlineData("/API/state")]
    public async Task Another_spelling_of_a_path_needs_the_sign_in(string path)
    {
        await using var host = await StartAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await host.BrowseAsync(path)).Status);
    }

    [Theory]
    [MemberData(nameof(PanelFiles.OldPaths), MemberType = typeof(PanelFiles))]
    public async Task Paths_of_the_old_page_are_not_public(string path)
    {
        await using var host = await StartAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await host.BrowseAsync(path)).Status);
    }

    [Fact]
    public async Task The_token_in_the_address_counts_only_for_the_session_stream_and_the_terminal_socket()
    {
        await using var host = await StartAsync();

        using (var stream = await host.Client.GetAsync($"/api/session/s1/events?token={Token}", HttpCompletionOption.ResponseHeadersRead))
        {
            Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
        }

        foreach (var path in new[] { "/api/state", "/api/session/s1/history", "/api/terminals", "/api/wait", "/app-data" })
        {
            Assert.Equal((path, HttpStatusCode.Forbidden), (path, (await host.BrowseAsync($"{path}?token={Token}")).Status));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.BrowseAsync($"/?token={Token}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.BrowseAsync("/api/session/s1/events?token=wrong")).Status);
    }

    [Fact]
    public async Task The_cookie_alone_changes_nothing()
    {
        await using var host = await StartAsync();
        var cookie = await SignInAsync(host);

        LocalAssert.Error(await host.SendAsync(HttpMethod.Post, "/api/action", "{}", token: null, cookie: cookie), HttpStatusCode.Forbidden, "forbidden");
        LocalAssert.Error(await host.SendAsync(HttpMethod.Delete, "/api/terminal/abc", token: null, cookie: cookie), HttpStatusCode.Forbidden, "forbidden");
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, "/api/action", "{}", cookie: cookie)).Status);
    }
}
