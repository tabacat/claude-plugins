using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Server.Modes;

/// <summary>
/// The terminal routes of the local panel (not of the hub): the list, the WebSocket of one terminal and its delete.
/// Every route needs the panel token: the list and the delete in <c>X-Aiflow-Token</c>, the WebSocket in
/// <c>?token=</c> (a browser sets no headers on a WebSocket), and the WebSocket also an <c>Origin</c> equal to
/// <c>http://</c> and the host of the request. No route logs its address: the query holds the token.
/// </summary>
public static class TerminalRoutes
{
    private const int ReceiveBuffer = 16 * 1024;

    /// <summary>Maps the routes on <paramref name="api"/>; must come before the 404 catch-all of <c>/api</c>.</summary>
    public static void Map(RouteGroupBuilder api, Func<string, bool> tokenOk)
    {
        api.MapGet("/terminals", (HttpContext c) =>
        {
            if (!tokenOk(c.Request.Headers[LocalAuth.TokenHeader].ToString()))
            {
                return Forbidden();
            }

            return c.RequestServices.GetService<ITerminalHost>() is { } host
                ? Results.Json(new JsonObject { ["terminals"] = new JsonArray([.. host.List().Select(t => (JsonNode)t.ToJson())]) })
                : NoTerminals();
        });
        api.MapDelete("/terminal/{id}", (string id, HttpContext c) =>
        {
            if (!tokenOk(c.Request.Headers[LocalAuth.TokenHeader].ToString()))
            {
                return Forbidden();
            }

            if (c.RequestServices.GetService<ITerminalHost>() is not { } host)
            {
                return NoTerminals();
            }

            return host.Kill(id) ? Results.Json(new JsonObject { ["ok"] = true }) : Unknown();
        });
        api.MapGet("/terminal/{id}/ws", (string id, HttpContext c) => SocketAsync(id, c, tokenOk));
    }

    /// <summary>The <c>Origin</c> of a page of this panel: <c>http://</c> and the host the request names.</summary>
    public static bool OriginOk(HttpContext context)
    {
        var origin = context.Request.Headers.Origin.ToString();
        return origin.Length > 0 && string.Equals(origin, "http://" + context.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<IResult> SocketAsync(string id, HttpContext c, Func<string, bool> tokenOk)
    {
        if (!tokenOk(c.Request.Query["token"].LastOrDefault() ?? string.Empty) || !OriginOk(c))
        {
            return Forbidden();
        }

        if (c.RequestServices.GetService<ITerminalHost>() is not { } host)
        {
            return NoTerminals();
        }

        if (!c.WebSockets.IsWebSocketRequest)
        {
            return Results.Json(new JsonObject { ["error"] = "websocket only" }, statusCode: StatusCodes.Status400BadRequest);
        }

        using var view = host.View(id);
        if (view is null)
        {
            return Unknown();
        }

        using var socket = await c.WebSockets.AcceptWebSocketAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted);
        var send = SendAsync(socket, view, stop.Token);
        var receive = ReceiveAsync(socket, view, stop.Token);
        if (await Task.WhenAny(send, receive) == send && send.IsCompletedSuccessfully)
        {
            // the end was sent with a close frame: let the page answer it, a cancelled receive aborts the connection
            await Task.WhenAny(receive, Task.Delay(TimeSpan.FromSeconds(2), c.RequestAborted));
        }

        await stop.CancelAsync();
        try
        {
            await Task.WhenAll(send, receive);
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
            // the page went away
        }

        return Results.Empty;
    }

    // the scrollback, the output, the size ({"type":"size","cols","rows","owner"}) and the end event; then the socket
    // closes normally
    private static async Task SendAsync(WebSocket socket, ITerminalView view, CancellationToken cancellation)
    {
        await foreach (var e in view.Events.ReadAllAsync(cancellation))
        {
            if (e.Output is { } output)
            {
                await socket.SendAsync(output, WebSocketMessageType.Binary, endOfMessage: true, cancellation);
                continue;
            }

            var message = new JsonObject { ["type"] = e.Type };
            if (e.Type == "exit")
            {
                message["code"] = e.Code;
            }
            else if (e.Type == TerminalEvent.Size)
            {
                message["cols"] = e.Cols;
                message["rows"] = e.Rows;
                message["owner"] = e.Owner;
            }

            await socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, endOfMessage: true, cancellation);
        }

        if (socket.State == WebSocketState.Open)
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "ended", cancellation);
        }
    }

    // binary: the input; text: {"type":"resize","cols","rows"} and "claim":true when the viewer got the focus
    private static async Task ReceiveAsync(WebSocket socket, ITerminalView view, CancellationToken cancellation)
    {
        var buffer = new byte[ReceiveBuffer];
        using var message = new MemoryStream();
        while (socket.State is WebSocketState.Open or WebSocketState.CloseSent)
        {
            var result = await socket.ReceiveAsync(buffer, cancellation);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                if (message.Length > 1024 * 1024)
                {
                    return; // nobody types a megabyte at once
                }

                continue;
            }

            var bytes = message.ToArray();
            message.SetLength(0);
            if (result.MessageType == WebSocketMessageType.Binary)
            {
                await view.WriteAsync(bytes, cancellation);
            }
            else if (Resize(bytes) is { } size)
            {
                view.Resize(size.Cols, size.Rows, size.Claim);
            }
        }
    }

    private static (int Cols, int Rows, bool Claim)? Resize(byte[] text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "resize"
                && root.TryGetProperty("cols", out var cols) && cols.TryGetInt32(out var c)
                && root.TryGetProperty("rows", out var rows) && rows.TryGetInt32(out var r)
                && c > 0 && r > 0
                ? (c, r, root.TryGetProperty("claim", out var claim) && claim.ValueKind == JsonValueKind.True)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null; // a number of another kind
        }
    }

    private static IResult Forbidden() => Results.Json(new JsonObject { ["error"] = "forbidden" }, statusCode: StatusCodes.Status403Forbidden);

    private static IResult Unknown() => Results.Json(new JsonObject
    {
        ["error"] = Aiflow.Core.Lang.L("нет такой консоли", "no such console"),
    }, statusCode: StatusCodes.Status404NotFound);

    private static IResult NoTerminals() => Results.Json(new JsonObject
    {
        ["error"] = Aiflow.Core.Lang.L("эта панель не открывает консоли", "this panel opens no consoles"),
    }, statusCode: StatusCodes.Status404NotFound);
}
