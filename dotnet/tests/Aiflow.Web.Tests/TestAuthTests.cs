using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aiflow.Server.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Aiflow.Server.Tests;

public sealed class TestAuthTests
{
    private static readonly Dictionary<string, string> NoOidc = new()
    {
        ["Oidc:Authority"] = "",
        ["Oidc:ClientId"] = "",
        ["Oidc:ClientSecretFile"] = "",
    };

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Flag_outside_e2e_environment_stops_the_start(string environment)
    {
        using var factory = new AiflowFactory(new Dictionary<string, string> { ["Aiflow:TestAuth"] = "true" });
        using var host = factory.WithWebHostBuilder(b => b.UseEnvironment(environment));

        var error = Assert.ThrowsAny<Exception>(() => host.CreateClient());

        Assert.Contains("Aiflow:TestAuth", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Flag_in_e2e_environment_signs_in_through_the_real_cookie_path()
    {
        using var factory = new AiflowFactory(new Dictionary<string, string>(NoOidc) { ["Aiflow:TestAuth"] = "true" });
        using var host = factory.WithWebHostBuilder(b => b.UseEnvironment(TestAuth.EnvironmentName));
        var client = HttpsClient(host);

        // Without a session a page answers 401 and never redirects to an identity provider.
        var page = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Unauthorized, page.StatusCode);
        Assert.Null(page.Headers.Location);

        var login = await client.PostAsJsonAsync(TestAuth.LoginPath, new { user = "e2e", groups = new[] { "aiflow" } });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        Assert.Equal("e2e", session.GetProperty("user").GetString());
        var token = session.GetProperty("token").GetString();

        // A POST without the antiforgery header is still refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/nodes/none/approve", null)).StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/nodes/none/approve");
        request.Headers.Add(AuthSetup.AntiforgeryHeader, token);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(request)).StatusCode);

        var audit = await client.GetFromJsonAsync<JsonElement>("/api/audit");
        Assert.Contains(
            audit.GetProperty("entries").EnumerateArray(),
            e => e.GetProperty("action").GetString() == "login" && e.GetProperty("actor").GetString() == "e2e");
    }

    [Fact]
    public async Task Test_login_without_allowed_group_gets_403()
    {
        using var factory = new AiflowFactory(new Dictionary<string, string>(NoOidc) { ["Aiflow:TestAuth"] = "true" });
        using var host = factory.WithWebHostBuilder(b => b.UseEnvironment(TestAuth.EnvironmentName));
        var client = HttpsClient(host);

        var login = await client.PostAsJsonAsync(TestAuth.LoginPath, new { user = "bob", groups = new[] { "staff" } });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/session")).StatusCode);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData(TestAuth.EnvironmentName)]
    public async Task Without_flag_the_login_path_does_not_exist(string environment)
    {
        using var factory = new AiflowFactory();
        using var host = factory.WithWebHostBuilder(b => b.UseEnvironment(environment));
        var client = HttpsClient(host);

        var login = await client.PostAsJsonAsync(TestAuth.LoginPath, new { user = "e2e", groups = new[] { "aiflow" } });

        Assert.Equal(HttpStatusCode.NotFound, login.StatusCode);
    }

    [Fact]
    public void Without_flag_oidc_settings_stay_required_in_e2e_environment()
    {
        using var factory = new AiflowFactory(NoOidc);
        using var host = factory.WithWebHostBuilder(b => b.UseEnvironment(TestAuth.EnvironmentName));

        var error = Assert.ThrowsAny<Exception>(() => host.CreateClient());

        Assert.Contains("Oidc:Authority", error.ToString(), StringComparison.Ordinal);
    }

    private static HttpClient HttpsClient(WebApplicationFactory<HubEntry> host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
        });
}
