using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Aiflow.Server.Tests;

public sealed class AuthTests : IDisposable
{
    private readonly AiflowFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Theory]
    [InlineData("/api/session")]
    [InlineData("/api/audit")]
    [InlineData("/api/does-not-exist")]
    public async Task Api_without_session_returns_401_json_without_redirect(string path)
    {
        var response = await _factory.CreateHttpsClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("unauthorized", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Page_without_session_redirects_to_identity_provider_with_pkce()
    {
        var response = await _factory.CreateHttpsClient().GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.ToString();
        Assert.StartsWith(AiflowFactory.AuthorizationEndpoint + "?", location, StringComparison.Ordinal);
        Assert.Contains("code_challenge=", location, StringComparison.Ordinal);
        Assert.Contains("code_challenge_method=S256", location, StringComparison.Ordinal);
        Assert.Contains("response_type=code", location, StringComparison.Ordinal);
    }

    [Fact]
    public async Task User_without_allowed_group_gets_403()
    {
        var noGroups = await _factory.SignInAsync("bob");
        var otherGroup = await _factory.SignInAsync("carol", "admins");

        foreach (var client in new[] { noGroups, otherGroup })
        {
            var api = await client.GetAsync("/api/session");
            Assert.Equal(HttpStatusCode.Forbidden, api.StatusCode);
            Assert.Null(api.Headers.Location);
            var body = await api.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("forbidden", body.GetProperty("error").GetString());

            var page = await client.GetAsync("/");
            Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
            Assert.Null(page.Headers.Location);
        }
    }

    [Fact]
    public async Task User_with_allowed_group_gets_session_and_page()
    {
        var client = await _factory.SignInAsync("alice", "staff", "aiflow");

        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        Assert.Equal("alice", session.GetProperty("user").GetString());
        Assert.Equal("ALICE", session.GetProperty("name").GetString());
        Assert.False(string.IsNullOrEmpty(session.GetProperty("token").GetString()));

        var page = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
    }

    [Fact]
    public async Task Allowed_groups_setting_is_used()
    {
        using var factory = new AiflowFactory(new Dictionary<string, string> { ["Oidc:AllowedGroups"] = "ops, admins" });

        var admin = await factory.SignInAsync("carol", "admins");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/session")).StatusCode);

        var aiflow = await factory.SignInAsync("alice", "aiflow");
        Assert.Equal(HttpStatusCode.Forbidden, (await aiflow.GetAsync("/api/session")).StatusCode);
    }

    [Fact]
    public async Task Logout_requires_antiforgery_token()
    {
        var client = await _factory.SignInAsync("alice", "aiflow");

        var withoutSessionCall = await client.PostAsync("/api/logout", null);
        Assert.Equal(HttpStatusCode.BadRequest, withoutSessionCall.StatusCode);

        var token = (await client.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("token").GetString();

        var withoutHeader = await client.PostAsync("/api/logout", null);
        Assert.Equal(HttpStatusCode.BadRequest, withoutHeader.StatusCode);
        var error = await withoutHeader.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("antiforgery", error.GetProperty("error").GetString());

        using var wrong = new HttpRequestMessage(HttpMethod.Post, "/api/logout");
        wrong.Headers.Add("X-Aiflow-Token", "not-a-token");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(wrong)).StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/logout");
        request.Headers.Add("X-Aiflow-Token", token);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{}", await response.Content.ReadAsStringAsync());

        // The cookie is gone: the session is over.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/session")).StatusCode);
    }

    [Fact]
    public async Task Antiforgery_token_of_another_user_is_rejected()
    {
        var alice = await _factory.SignInAsync("alice", "aiflow");
        var aliceToken = (await alice.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("token").GetString();

        var bob = await _factory.SignInAsync("bob", "aiflow");
        _ = await bob.GetAsync("/api/session");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/logout");
        request.Headers.Add("X-Aiflow-Token", aliceToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await bob.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Node_paths_do_not_see_the_user_cookie()
    {
        var client = await _factory.SignInAsync("alice", "aiflow");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/session")).StatusCode);

        client.DefaultRequestHeaders.Add("X-Aiflow-Protocol", "1");
        var probe = await client.GetStringAsync("/node/v1/test-probe");

        Assert.Equal("anonymous", probe);
    }

    [Fact]
    public async Task Healthz_stays_anonymous()
    {
        var response = await _factory.CreateHttpsClient().GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Session_cookie_is_secure_httponly_and_lax()
    {
        var client = _factory.CreateHttpsClient();

        var response = await client.GetAsync("/test/signin?user=alice&groups=aiflow");

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("__Host-aiflow=", StringComparison.Ordinal));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", cookie, StringComparison.OrdinalIgnoreCase);
    }
}
