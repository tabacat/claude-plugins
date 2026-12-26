using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Server.Modes;

/// <summary>
/// <c>GET /api/live?token=…</c>: the one WebSocket of a page of the local panel (not of the hub), protected as the one of a
/// terminal (<see cref="TerminalRoutes"/>). JSON text messages with a <c>type</c>.
/// From the page: <c>state</c> <c>{visible}</c> subscribes to the board, again when the page is hidden or shown;
/// <c>refresh</c> <c>{id}</c> asks for a state built from now on; <c>chat</c> <c>{sub, sid, after}</c> subscribes to the
/// events of a session with a <c>seq</c> above <c>after</c>, the same <c>sub</c> again replaces it; <c>chat_end</c>
/// <c>{sub}</c>.
/// From the service: <c>state</c> <c>{rev, state}</c>, <c>patch</c> <c>{from, rev, set, unset, projects, order}</c>,
/// <c>refreshed</c> <c>{id}</c> and <c>error</c> <c>{message}</c> (<see cref="StateFeed"/>); <c>events</c>
/// <c>{sub, events}</c>; <c>session</c> <c>{sub, status}</c>, once and then on each change; <c>gone</c> <c>{sub}</c>, no
/// such session. The route does not log its address: the query holds the token.
/// </summary>
public static class LiveRoutes
{
    private const int MaxMessage = 64 * 1024;

    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(1);

    /// <summary>How often a chat looks for new events and the status.</summary>
    public static TimeSpan Poll { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Maps the route on <paramref name="api"/>; must come before the 404 catch-all of <c>/api</c>.</summary>
    public static void Map(RouteGroupBuilder api, Func<string, bool> tokenOk) =>
        api.MapGet("/live", (HttpContext c, StateFeed states) => ServeAsync(c, tokenOk, states, c.RequestServices.GetService<ISessionFeed>()));

    /// <summary>Checks the request and serves its socket until one side ends it.</summary>
    public static async Task<IResult> ServeAsync(HttpContext c, Func<string, bool> tokenOk, StateFeed states, ISessionFeed? sessions)
    {
        if (!tokenOk(c.Request.Query["token"].LastOrDefault() ?? string.Empty) || !TerminalRoutes.OriginOk(c))
        {
            return Results.Json(new JsonObject { ["error"] = "forbidden" }, statusCode: StatusCodes.Status403Forbidden);
        }

        if (!c.WebSockets.IsWebSocketRequest)
        {
            return Results.Json(new JsonObject { ["error"] = "websocket only" }, statusCode: StatusCodes.Status400BadRequest);
        }

        var stopping = c.RequestServices.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None;
        using var socket = await c.WebSockets.AcceptWebSocketAsync();
        using var connection = new Connection(socket, states, sessions, c.RequestAborted);
        await connection.RunAsync(stopping);
        return Results.Empty;
    }

    private sealed class Connection(WebSocket socket, StateFeed states, ISessionFeed? sessions, CancellationToken aborted) : IDisposable
    {
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(aborted);

        // a socket takes one send at a time; the board and every chat share it
        private readonly SemaphoreSlim _sending = new(1);
        private readonly TaskCompletionSource _broken = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // only the receiving loop touches these
        private readonly Dictionary<long, CancellationTokenSource> _chats = [];
        private readonly List<Task> _loops = [];
        private StateSubscriber? _state;

        public async Task RunAsync(CancellationToken stopping)
        {
            using var onStopping = stopping.Register(() => _broken.TrySetResult());
            var receive = Guarded(ReceiveAsync);
            await Task.WhenAny(receive, _broken.Task);
            await CloseAsync();
            await Task.WhenAny(receive, Task.Delay(CloseWait)); // the page answers the close frame; a cancelled receive aborts the socket
            await _stop.CancelAsync();
            await receive;
            await Task.WhenAll(_loops);
        }

        public void Dispose()
        {
            _state?.Dispose();
            foreach (var chat in _chats.Values)
            {
                chat.Dispose();
            }

            _sending.Dispose();
            _stop.Dispose();
        }

        // a loop that fails ends the connection: the page connects again and goes on from where it was
        private async Task Guarded(Func<Task> loop)
        {
            try
            {
                await loop();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _broken.TrySetResult();
            }
        }

        private async Task CloseAsync()
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(CloseWait);
            try
            {
                await _sending.WaitAsync(limit.Token);
                try
                {
                    if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, null, limit.Token);
                    }
                }
                finally
                {
                    _sending.Release();
                }
            }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException)
            {
                // the page went away, or it does not read
            }
        }

        private async Task ReceiveAsync()
        {
            var buffer = new byte[4096];
            using var message = new MemoryStream();
            while (true)
            {
                var part = await socket.ReceiveAsync(buffer, _stop.Token);
                if (part.MessageType == WebSocketMessageType.Close || message.Length + part.Count > MaxMessage)
                {
                    return;
                }

                message.Write(buffer, 0, part.Count);
                if (part.EndOfMessage)
                {
                    var bytes = message.ToArray();
                    message.SetLength(0);
                    if (part.MessageType == WebSocketMessageType.Text)
                    {
                        Handle(ParseObject(bytes));
                    }
                }
            }
        }

        private static JsonObject? ParseObject(byte[] bytes)
        {
            try
            {
                return JsonNode.Parse(bytes) as JsonObject;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        // a message that this service does not know is of a newer page: nothing happens
        private void Handle(JsonObject? message)
        {
            switch (JsonRead.AsString(message?["type"]))
            {
                case "state":
                    Show(JsonRead.Truthy(message!["visible"]));
                    break;
                case "refresh" when JsonRead.Int(message!["id"]) is { } id:
                    (_state ?? Show(visible: true)).Refresh(id);
                    break;
                case "chat" when JsonRead.Int(message!["sub"]) is { } sub && JsonRead.AsString(message["sid"]) is { } sid:
                    EndChat(sub);
                    var chat = _chats[sub] = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    var after = JsonRead.Int(message["after"]) ?? 0;
                    Start(() => ChatAsync(sub, sid, after, chat.Token));
                    break;
                case "chat_end" when JsonRead.Int(message!["sub"]) is { } sub:
                    EndChat(sub);
                    break;
            }
        }

        private StateSubscriber Show(bool visible)
        {
            if (_state is { } known)
            {
                known.Show(visible);
                return known;
            }

            var state = _state = states.Subscribe(visible);
            Start(async () =>
            {
                while (true)
                {
                    foreach (var bytes in await state.NextAsync(_stop.Token))
                    {
                        await SendAsync(bytes, CancellationToken.None);
                    }
                }
            });
            return state;
        }

        private void Start(Func<Task> loop)
        {
            _loops.RemoveAll(l => l.IsCompleted);
            _loops.Add(Task.Run(() => Guarded(loop)));
        }

        private void EndChat(long sub)
        {
            if (_chats.Remove(sub, out var chat))
            {
                chat.Cancel();
                chat.Dispose();
            }
        }

        private async Task ChatAsync(long sub, string sid, long after, CancellationToken ended)
        {
            if (sessions?.Tail(sid, after) is not { } tail)
            {
                await SendAsync(new JsonObject { ["type"] = "gone", ["sub"] = sub }, ended);
                return;
            }

            string? last = null;
            while (true)
            {
                // read before the events and sent after them: the holder logs a message first, so a page that learns of a
                // running turn has its message already
                var status = sessions.Status(sid);
                var events = tail.Next();
                if (events.Count > 0)
                {
                    await SendAsync(new JsonObject { ["type"] = "events", ["sub"] = sub, ["events"] = new JsonArray([.. events]) }, ended);
                }

                if (status?.ToJsonString() is { } text && text != last)
                {
                    await SendAsync(new JsonObject { ["type"] = "session", ["sub"] = sub, ["status"] = status }, ended);
                    last = text;
                }

                await Task.Delay(Poll, ended);
            }
        }

        private Task SendAsync(JsonObject message, CancellationToken ended) => SendAsync(LiveJson.Bytes(message), ended);

        // `ended` stops a wait for the turn, never a send that has begun: that would abort the socket
        private async Task SendAsync(byte[] message, CancellationToken ended)
        {
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, ended))
            {
                await _sending.WaitAsync(wait.Token);
            }

            try
            {
                ended.ThrowIfCancellationRequested();
                await socket.SendAsync(message, WebSocketMessageType.Text, endOfMessage: true, _stop.Token);
            }
            finally
            {
                _sending.Release();
            }
        }
    }
}
