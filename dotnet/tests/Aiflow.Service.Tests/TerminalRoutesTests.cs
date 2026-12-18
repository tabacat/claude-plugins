using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Aiflow.Server.Modes;
using Aiflow.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Service.Tests;

/// <summary>
/// The terminal routes of the local panel (<c>/api/terminals</c>, the WebSocket of a terminal, its DELETE) on the real
/// panel host: the token and the Origin, and the protocol of the WebSocket.
/// </summary>
public sealed class TerminalRoutesTests : PanelCase
{
    private async Task<(WebApplication App, HttpClient Client, Uri Address, string Terminal)> StartAsync()
    {
        var app = PanelHost.Build("tok", 0, service: true, () => [Root], TimeProvider.System, new ServiceHost(Seams));
        await app.StartAsync();
        var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
        var terminal = app.Services.GetRequiredService<ITerminalHost>()
            .Open(new TerminalRequest("attach", Key, "a", "s1", AppContext.BaseDirectory, [FakeServer.Exe, "--pty"])).Id;
        return (app, new HttpClient { BaseAddress = address }, address, terminal);
    }

    private static Uri Socket(Uri address, string terminal, string? token) =>
        new($"ws://{address.Authority}/api/terminal/{terminal}/ws" + (token is null ? string.Empty : "?token=" + token));

    private static async Task<(ClientWebSocket Socket, HttpStatusCode Status)> ConnectAsync(Uri uri, string? origin)
    {
        var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        if (origin is not null)
        {
            socket.Options.SetRequestHeader("Origin", origin);
        }

        try
        {
            await socket.ConnectAsync(uri, CancellationToken.None);
        }
        catch (WebSocketException)
        {
            // the refused handshake: its status is in HttpStatusCode
        }

        return (socket, socket.HttpStatusCode);
    }

    private static async Task<HttpStatusCode> SendAsync(HttpClient client, HttpMethod method, string path, string? token)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.Add(LocalAuth.TokenHeader, token);
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    // the output of the socket until it contains the text
    private static async Task ReadUntilAsync(ClientWebSocket socket, string text)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var received = new List<byte>();
        var buffer = new byte[4096];
        while (!Encoding.UTF8.GetString([.. received]).Contains(text, StringComparison.Ordinal))
        {
            var r = await socket.ReceiveAsync(buffer, timeout.Token);
            Assert.NotEqual(WebSocketMessageType.Close, r.MessageType);
            if (r.MessageType == WebSocketMessageType.Binary)
            {
                received.AddRange(buffer.AsSpan(0, r.Count).ToArray());
            }
        }
    }

    [Fact]
    public async Task Socket_needs_the_token_and_the_origin_of_the_panel()
    {
        var (app, client, address, terminal) = await StartAsync();
        await using var _ = app;
        using var __ = client;
        var origin = $"http://{address.Authority}";

        foreach (var (token, from) in new[] { ((string?)null, origin), ("wrong", origin), ("tok", "http://evil.example"), ("tok", null) })
        {
            var (refused, status) = await ConnectAsync(Socket(address, terminal, token), from);
            using (refused)
            {
                Assert.Equal((HttpStatusCode.Forbidden, WebSocketState.Closed), (status, refused.State));
            }
        }

        var (socket, ok) = await ConnectAsync(Socket(address, terminal, "tok"), origin);
        using (socket)
        {
            Assert.Equal((HttpStatusCode.SwitchingProtocols, WebSocketState.Open), (ok, socket.State));
            await ReadUntilAsync(socket, "ready");
            await socket.SendAsync("""{"type":"resize","cols":90,"rows":20}"""u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
            await socket.SendAsync("size\r"u8.ToArray(), WebSocketMessageType.Binary, true, CancellationToken.None);
            await ReadUntilAsync(socket, "size 90x20");
        }

        var (unknown, missing) = await ConnectAsync(Socket(address, "nope", "tok"), origin);
        using (unknown)
        {
            Assert.Equal(HttpStatusCode.NotFound, missing);
        }
    }

    [Fact]
    public async Task Socket_sends_the_size_as_text_and_stays_open()
    {
        var (app, client, address, terminal) = await StartAsync();
        await using var _ = app;
        using var __ = client;
        var (socket, _) = await ConnectAsync(Socket(address, terminal, "tok"), $"http://{address.Authority}");
        using var ___ = socket;
        await ReadUntilAsync(socket, "ready");

        await socket.SendAsync("""{"type":"resize","cols":90,"rows":20}"""u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var buffer = new byte[4096];
        WebSocketReceiveResult r;
        do
        {
            r = await socket.ReceiveAsync(buffer, timeout.Token);
        }
        while (r.MessageType == WebSocketMessageType.Binary);

        Assert.Equal(WebSocketMessageType.Text, r.MessageType);
        var size = JsonDocument.Parse(buffer.AsMemory(0, r.Count)).RootElement;
        Assert.Equal(("size", 90, 20, true),
            (size.GetProperty("type").GetString(), size.GetProperty("cols").GetInt32(), size.GetProperty("rows").GetInt32(), size.GetProperty("owner").GetBoolean()));

        await socket.SendAsync("size\r"u8.ToArray(), WebSocketMessageType.Binary, true, CancellationToken.None);
        await ReadUntilAsync(socket, "size 90x20"); // the socket is still open
    }

    [Fact]
    public async Task Socket_tells_the_end_of_the_program_and_closes()
    {
        var (app, client, address, terminal) = await StartAsync();
        await using var _ = app;
        using var __ = client;
        var (socket, _) = await ConnectAsync(Socket(address, terminal, "tok"), $"http://{address.Authority}");
        using var ___ = socket;
        await ReadUntilAsync(socket, "ready");

        await socket.SendAsync("exit 4\r"u8.ToArray(), WebSocketMessageType.Binary, true, CancellationToken.None);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var buffer = new byte[4096];
        WebSocketReceiveResult r;
        do
        {
            r = await socket.ReceiveAsync(buffer, timeout.Token);
        }
        while (r.MessageType == WebSocketMessageType.Binary);

        Assert.Equal(WebSocketMessageType.Text, r.MessageType);
        var end = JsonDocument.Parse(buffer.AsMemory(0, r.Count)).RootElement;
        Assert.Equal(("exit", 4), (end.GetProperty("type").GetString(), end.GetProperty("code").GetInt32()));
        Assert.Equal(WebSocketMessageType.Close, (await socket.ReceiveAsync(buffer, timeout.Token)).MessageType);
    }

    [Fact]
    public async Task List_and_delete_need_the_token_header()
    {
        var (app, client, _, terminal) = await StartAsync();
        await using var __ = app;
        using var ___ = client;

        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, HttpMethod.Get, "/api/terminals", null));
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/terminals"))
        {
            request.Headers.Add(LocalAuth.TokenHeader, "tok");
            using var response = await client.SendAsync(request);
            var list = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("terminals");
            var only = Assert.Single(list.EnumerateArray());
            Assert.Equal((terminal, "attach", "a", Key, "s1", "running"),
                (only.GetProperty("id").GetString(), only.GetProperty("kind").GetString(), only.GetProperty("task").GetString(),
                    only.GetProperty("project").GetString(), only.GetProperty("sid").GetString(), only.GetProperty("state").GetString()));
        }

        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, HttpMethod.Delete, $"/api/terminal/{terminal}", null));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, HttpMethod.Delete, $"/api/terminal/{terminal}", "wrong"));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(client, HttpMethod.Delete, $"/api/terminal/{terminal}", "tok"));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(client, HttpMethod.Delete, $"/api/terminal/{terminal}", "tok"));
        Assert.Empty(app.Services.GetRequiredService<ITerminalHost>().List());
    }
}
