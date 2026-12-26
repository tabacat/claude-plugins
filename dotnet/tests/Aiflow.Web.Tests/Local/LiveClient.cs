using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Server.Tests.Local;

/// <summary>The WebSocket <c>/api/live</c> as the panel page opens it: the token in the address, the origin of the panel.</summary>
public sealed class LiveClient : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(20));

    private LiveClient()
    {
    }

    public static async Task<LiveClient> ConnectAsync(string address, string? cookie = null)
    {
        var client = new LiveClient();
        await client.OpenAsync(new Uri(address), LocalHost.Token, origin: null, host: null, cookie);
        return client;
    }

    /// <summary>The HTTP status of a handshake that the panel refuses.</summary>
    public static async Task<HttpStatusCode> RefusedAsync(string address, string? token = LocalHost.Token, string? origin = null, string? host = null)
    {
        await using var client = new LiveClient();
        client._socket.Options.CollectHttpResponseDetails = true;
        await Assert.ThrowsAsync<WebSocketException>(() => client.OpenAsync(new Uri(address), token, origin, host, cookie: null));
        return client._socket.HttpStatusCode;
    }

    public Task SendAsync(string json) =>
        _socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, endOfMessage: true, _timeout.Token);

    /// <summary>The next message, or null when the panel closed the socket.</summary>
    public async Task<JsonObject?> NextAsync()
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var part = await _socket.ReceiveAsync(buffer, _timeout.Token);
            if (part.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(buffer, 0, part.Count);
            if (part.EndOfMessage)
            {
                return JsonNode.Parse(message.ToArray())!.AsObject();
            }
        }
    }

    /// <summary>The next message of <paramref name="type"/>; the ones before it are skipped.</summary>
    public async Task<JsonObject> NextAsync(string type)
    {
        while (await NextAsync() is { } message)
        {
            if (JsonRead.Str(message["type"]) == type)
            {
                return message;
            }
        }

        throw new InvalidOperationException($"the socket closed before a message `{type}`");
    }

    public ValueTask DisposeAsync()
    {
        _socket.Dispose();
        _timeout.Dispose();
        return ValueTask.CompletedTask;
    }

    private Task OpenAsync(Uri address, string? token, string? origin, string? host, string? cookie)
    {
        _socket.Options.SetRequestHeader("Origin", origin ?? $"http://{address.Authority}");
        if (host is not null)
        {
            _socket.Options.SetRequestHeader("Host", host);
        }

        if (cookie is not null)
        {
            _socket.Options.SetRequestHeader("Cookie", cookie);
        }

        return _socket.ConnectAsync(new Uri($"ws://{address.Authority}/api/live{(token is null ? string.Empty : $"?token={token}")}"), _timeout.Token);
    }
}
