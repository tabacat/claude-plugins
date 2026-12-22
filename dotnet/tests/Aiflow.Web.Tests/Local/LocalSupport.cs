using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Server.Tests.Nodes;
using Aiflow.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aiflow.Server.Tests.Local;

/// <summary>Tests that set the language and the aiflow home of the process: not run in parallel with each other.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LocalCollection
{
    public const string Name = "Local mode";
}

/// <summary>The language of the process and a temporary aiflow home; both come back on dispose.</summary>
public abstract class LocalCase : IDisposable
{
    private readonly string? _lang = Environment.GetEnvironmentVariable("AIFLOW_LANG");

    protected LocalCase(string lang = "en")
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", lang);
        Lang.Forget();
        Env = new TempEnv();
    }

    protected TempEnv Env { get; }

    public void Dispose()
    {
        Env.Dispose();
        Environment.SetEnvironmentVariable("AIFLOW_LANG", _lang);
        Lang.Forget();
        GC.SuppressFinalize(this);
    }
}

/// <summary>No aiflow service runs: the panel has no address and <c>aiflow://</c> is not registered.</summary>
public sealed class NoPanel : IPanelLinks
{
    public static readonly NoPanel Instance = new();

    public string PanelUrl() => string.Empty;

    public bool ProtocolRegistered() => false;
}

/// <summary>A source with fixed projects.</summary>
public sealed class FakeSource(params string[] keys) : IProjectSource
{
    public Task<IReadOnlyList<JsonObject>> ProjectsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<JsonObject>>([.. keys.Select(k => new JsonObject { ["key"] = k, ["name"] = k })]);
}

/// <summary>A target that keeps the bodies it got and answers <c>{"ok": true}</c>.</summary>
public sealed class FakeTarget : IActionTarget
{
    public List<string> Bodies { get; } = [];

    public List<(string? Project, bool Refresh)> Settings { get; } = [];

    public Task<IResult> RunAsync(HttpContext context, JsonElement body, CancellationToken ct)
    {
        Bodies.Add(body.GetRawText());
        return Task.FromResult(Results.Json(new { ok = true }));
    }

    public Task<IResult> SettingsAsync(HttpContext context, string? project, bool refresh, CancellationToken ct)
    {
        Settings.Add((project, refresh));
        return Task.FromResult(Results.Json(new { ok = true }));
    }
}

/// <summary>The web server in local mode on a real Kestrel at <c>127.0.0.1</c> and a free port.</summary>
public sealed class LocalHost : IAsyncDisposable
{
    public const string Token = "local-test-token";

    private LocalHost(WebApplication app, IReadOnlyList<string> addresses)
    {
        App = app;
        Addresses = addresses;
        // no cookies of its own and no redirects: a test says what a request carries and sees each answer
        Client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = new Uri(addresses[0]) };
    }

    public WebApplication App { get; }

    /// <summary>The addresses Kestrel listens on.</summary>
    public IReadOnlyList<string> Addresses { get; }

    public HttpClient Client { get; }

    /// <summary>Starts the server with the services of <paramref name="services"/> (the source and the target).</summary>
    public static async Task<LocalHost> StartAsync(Action<IServiceCollection> services, bool service = true, string token = Token)
    {
        var builder = WebHost.CreateBuilder([]);
        builder.Logging.ClearProviders();
        services(builder.Services);
        var app = WebHost.Build(builder, AuthMode.Local(token, 0, service));
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!
            .Addresses.ToList();
        return new LocalHost(app, addresses);
    }

    /// <summary>A server with <paramref name="source"/> and <paramref name="target"/>.</summary>
    public static Task<LocalHost> StartAsync(IProjectSource source, IActionTarget target) => StartAsync(s =>
    {
        s.AddSingleton(source);
        s.AddSingleton(target);
    });

    public async Task<Reply> SendAsync(HttpMethod method, string path, string? body = null, string? token = Token, string? host = null,
        string? cookie = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        if (token is not null)
        {
            request.Headers.Add(LocalAuth.TokenHeader, token);
        }

        if (host is not null)
        {
            request.Headers.Host = host;
        }

        var response = await Client.SendAsync(request);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response);
    }

    /// <summary>A read with the panel token, as the panel page sends it.</summary>
    public Task<Reply> GetAsync(string path, string? host = null) => SendAsync(HttpMethod.Get, path, host: host);

    /// <summary>A read without the token: a browser that is not signed in, or signed in with <paramref name="cookie"/>.</summary>
    public Task<Reply> BrowseAsync(string path, string? cookie = null) => SendAsync(HttpMethod.Get, path, token: null, cookie: cookie);

    public Task<Reply> ActionAsync(string body, string? token = Token) => SendAsync(HttpMethod.Post, "/api/action", body, token);

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
    }
}

/// <summary>HTTP status helpers.</summary>
public static class LocalAssert
{
    public static void Error(Reply reply, HttpStatusCode status, string error)
    {
        Assert.Equal(status, reply.Status);
        Assert.Equal(error, reply.Error);
    }
}
