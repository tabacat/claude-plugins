using System.Text;
using System.Text.Json.Nodes;

namespace Aiflow.Server.Modes;

/// <summary>
/// The routes of a session in a holder on the local panel: <c>GET /api/session/{sid}/history</c> (every event and the
/// status) and <c>GET /api/session/{sid}/events?after=&lt;seq&gt;</c> (Server-Sent Events from the event after
/// <c>seq</c>, then each new one; the <c>id</c> of an SSE event is its <c>seq</c>, so a reconnect with
/// <c>Last-Event-ID</c> resumes). The token is the one of the terminal routes: <c>X-Aiflow-Token</c>, or <c>?token=</c>
/// for an <c>EventSource</c>, which sets no headers. No route logs its address: the query may hold the token.
/// </summary>
public static class SessionRoutes
{
    /// <summary>How often the event stream looks for new events and the status.</summary>
    public static TimeSpan Poll { get; set; } = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);

    /// <summary>Maps the routes on <paramref name="api"/>; must come before the 404 catch-all of <c>/api</c>.</summary>
    public static void Map(RouteGroupBuilder api, Func<string, bool> tokenOk)
    {
        api.MapGet("/session/{sid}/history", (string sid, HttpContext c) =>
        {
            if (!Allowed(c, tokenOk))
            {
                return Forbidden();
            }

            if (c.RequestServices.GetService<ISessionFeed>() is not { } feed)
            {
                return NoSessions();
            }

            var status = feed.Status(sid); // before the events, as in the stream
            if (feed.Events(sid, 0) is not { } events)
            {
                return Unknown();
            }

            return Results.Json(new JsonObject
            {
                ["sid"] = sid,
                ["status"] = status,
                ["events"] = new JsonArray([.. events.Select(e => (JsonNode)e.DeepClone())]),
            });
        });
        api.MapGet("/session/{sid}/events", (string sid, HttpContext c) => StreamAsync(sid, c, tokenOk));
    }

    private static bool Allowed(HttpContext c, Func<string, bool> tokenOk) =>
        tokenOk(c.Request.Headers[LocalAuth.TokenHeader].ToString())
        || tokenOk(c.Request.Query["token"].LastOrDefault() ?? string.Empty);

    // the SSE stream: "event: session" with the status when it changes, the events with their seq as the id
    private static async Task<IResult> StreamAsync(string sid, HttpContext c, Func<string, bool> tokenOk)
    {
        if (!Allowed(c, tokenOk))
        {
            return Forbidden();
        }

        if (c.RequestServices.GetService<ISessionFeed>() is not { } feed)
        {
            return NoSessions();
        }

        var after = After(c);
        if (feed.Events(sid, after) is null)
        {
            return Unknown();
        }

        var response = c.Response;
        response.Headers.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        var cancellation = c.RequestAborted;
        string? lastStatus = null;
        var quiet = DateTime.UtcNow;
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var sent = false;
                // read before the events and sent after them: the holder logs a message first, so a page that learns of a
                // running turn has its message already
                var status = feed.Status(sid)?.ToJsonString();
                foreach (var e in feed.Events(sid, after) ?? [])
                {
                    var seq = e["seq"]?.GetValue<long>() ?? after + 1;
                    await response.WriteAsync($"id: {seq}\nevent: event\ndata: {e.ToJsonString()}\n\n", Encoding.UTF8, cancellation);
                    after = Math.Max(after, seq);
                    sent = true;
                }

                if (status is not null && status != lastStatus)
                {
                    await response.WriteAsync($"event: session\ndata: {status}\n\n", Encoding.UTF8, cancellation);
                    lastStatus = status;
                    sent = true;
                }

                if (!sent && DateTime.UtcNow - quiet > KeepAlive)
                {
                    await response.WriteAsync(": keep-alive\n\n", Encoding.UTF8, cancellation);
                    sent = true;
                }

                if (sent)
                {
                    await response.Body.FlushAsync(cancellation);
                    quiet = DateTime.UtcNow;
                }

                await Task.Delay(Poll, cancellation);
            }
        }
        catch (OperationCanceledException)
        {
            // the page went away
        }

        return Results.Empty;
    }

    // ?after=<seq>, else the Last-Event-ID of a reconnect, else from the start
    private static long After(HttpContext c)
    {
        var text = c.Request.Query["after"].LastOrDefault() ?? c.Request.Headers["Last-Event-ID"].ToString();
        return long.TryParse(text, out var after) && after > 0 ? after : 0;
    }

    private static IResult Forbidden() => Results.Json(new JsonObject { ["error"] = "forbidden" }, statusCode: StatusCodes.Status403Forbidden);

    private static IResult Unknown() => Results.Json(new JsonObject
    {
        ["error"] = Aiflow.Core.Lang.L("нет такой сессии", "no such session"),
    }, statusCode: StatusCodes.Status404NotFound);

    private static IResult NoSessions() => Results.Json(new JsonObject
    {
        ["error"] = Aiflow.Core.Lang.L("эта панель не показывает сессии", "this panel shows no sessions"),
    }, statusCode: StatusCodes.Status404NotFound);
}
