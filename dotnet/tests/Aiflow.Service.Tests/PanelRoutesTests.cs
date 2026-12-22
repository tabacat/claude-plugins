using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Service.Tests;

/// <summary>
/// The routes of the local panel with the real tools of the service: the
/// version (<c>test_version_update.py</c>), the chat interface and the webhook of a source (<c>test_events.py</c>).
/// </summary>
public sealed class PanelRoutesTests : PanelCase
{
    private async Task<(WebApplication App, HttpClient Client)> StartAsync(Func<IEnumerable<string>>? roots = null, ServiceHost? host = null)
    {
        var app = PanelHost.Build("tok", 0, service: true, roots ?? (() => [Root]), TimeProvider.System, host ?? new ServiceHost(Seams));
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(address) });
    }

    private static async Task<(HttpStatusCode Status, JsonElement Json)> GetAsync(HttpClient client, string path, string? token = "tok")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
        {
            request.Headers.Add(LocalAuth.TokenHeader, token);
        }

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonDocument.Parse(text.Length > 0 ? text : "{}").RootElement.Clone());
    }

    [Fact]
    public async Task Api_transcript_is_gone()
    {
        Add("a");
        var (app, client) = await StartAsync();
        await using var _ = app;
        using var __ = client;

        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(client, $"/api/transcript?project={Key}&id=a&sid=p1")).Status);
    }

    [Fact]
    public async Task Api_version_answers_with_no_projects()
    {
        Seams = Seams with
        {
            VersionInfo = () => Json("""{"build": "1.0.5", "release_url": null, "can_update": true, "reason": ""}"""),
        };
        var (app, client) = await StartAsync(roots: () => []);
        await using var _ = app;
        using var __ = client;

        var (code, data) = await GetAsync(client, "/api/version");

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal("1.0.5", data.GetProperty("version").GetProperty("build").GetString());
        Assert.True(data.GetProperty("version").GetProperty("can_update").GetBoolean());
    }

    [Fact]
    public async Task Chat_interface_comes_from_the_mcp_server_of_the_service()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        using var __ = client;

        using var anonymous = await client.GetAsync("/app-preview?view=tasks");
        Assert.Equal(HttpStatusCode.Forbidden, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/app-data?view=tasks")).StatusCode);

        client.DefaultRequestHeaders.Add(LocalAuth.TokenHeader, "tok");
        var page = await client.GetStringAsync("/app-preview?view=tasks");
        var (code, data) = await GetAsync(client, "/app-data?view=tasks", token: null);

        Assert.Contains("f.srcdoc = \"", page, StringComparison.Ordinal);
        Assert.Contains("aiflow · просмотр интерфейса для чата", page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, code);
        // no service runs in the test: the tool answers with an error result, not with a failure of the route
        Assert.Equal(JsonValueKind.Array, data.GetProperty("content").ValueKind);
    }

    [Fact]
    public async Task Webhook_of_a_source_with_the_token_in_the_address()
    {
        new ServiceClient(clock: Clock).Register(Root);
        Add("live", Json("""{"kind": "session"}"""));
        // the agentation server of the MCP settings does not answer: the event is the toolbar's annotation
        int closed;
        using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            closed = ((IPEndPoint)socket.LocalEndPoint!).Port;
        }

        AiflowJson.Write(Path.Combine(Env.ClaudeDir, ".claude.json"), Json($$$$"""
            {"mcpServers": {"agentation": {"command": "npx", "args": ["agentation-mcp", "server", "--http-url", "http://127.0.0.1:{{{{closed}}}}"]}}}
            """));
        var host = new ServiceHost(Seams);
        var (app, client) = await StartAsync(host: host);
        await using var _ = app;
        using var __ = client;
        var ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var body = $$$"""
            {"event": "annotation.add", "url": "http://localhost:5175/", "timestamp": {{{ms}}},
             "annotation": {"id": "A9", "comment": "шрифт крупнее", "timestamp": {{{ms + 1000}}}}}
            """;

        using var response = await client.PostAsync($"/api/notify?source=agentation&token={host.NotifyToken()}",
            new StringContent(body, Encoding.UTF8, "application/json"));
        var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("live", data.GetProperty("results")[0].GetProperty("task").GetString());
    }
}
