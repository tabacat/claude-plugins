using System.Net;
using System.Text.Json.Nodes;
using Aiflow.Server.Modes;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Local;

/// <summary>A feed with one session of three events; any other sid is unknown.</summary>
public sealed class FakeFeed : ISessionFeed
{
    public const string Sid = "opencode-0000abcd";

    private readonly object _gate = new();
    private readonly List<JsonObject> _lines = [Event(1, "turn_start"), Event(2, "user", "go"), Event(3, "text", "done")];
    private int _reads;

    /// <summary>A turn with the message 4 starts right after this many reads of the events; 0: never.</summary>
    public int TurnAfterReads { get; init; }

    /// <summary>A new event; the session runs from now on.</summary>
    public void Add(string kind, string? text = null)
    {
        lock (_gate)
        {
            _lines.Add(Event(_lines.Count + 1, kind, text));
        }
    }

    public IReadOnlyList<JsonObject>? Events(string sid, long after)
    {
        if (sid != Sid)
        {
            return null;
        }

        lock (_gate)
        {
            List<JsonObject> found = [.. _lines.Where(e => e["seq"]!.GetValue<long>() > after).Select(e => e.DeepClone().AsObject())];
            if (++_reads == TurnAfterReads)
            {
                _lines.Add(Event(4, "user", "more"));
            }

            return found;
        }
    }

    public ISessionTail? Tail(string sid, long after) => sid == Sid ? new FakeTail(this, after) : null;

    public JsonObject? Status(string sid)
    {
        lock (_gate)
        {
            return sid == Sid ? new JsonObject { ["status"] = _lines.Count > 3 ? "running" : "waiting", ["live"] = true } : null;
        }
    }

    private static JsonObject Event(long seq, string kind, string? text = null) =>
        new() { ["v"] = 1, ["seq"] = seq, ["turn"] = 1, ["kind"] = kind, ["text"] = text };

    private sealed class FakeTail(FakeFeed feed, long after) : ISessionTail
    {
        private long _after = after;

        public IReadOnlyList<JsonObject> Next()
        {
            var events = feed.Events(Sid, _after)!;
            _after = events.Count > 0 ? events[^1]["seq"]!.GetValue<long>() : _after;
            return events;
        }
    }
}

/// <summary>The history of a session in a holder on the local panel.</summary>
[Collection(LocalCollection.Name)]
public sealed class SessionRoutesTests() : LocalCase("en")
{
    private const string Sid = FakeFeed.Sid;

    private static Task<LocalHost> StartAsync(bool feed = true, int turnAfterReads = 0) => LocalHost.StartAsync(s =>
    {
        s.AddSingleton<IProjectSource>(new FakeSource());
        s.AddSingleton<IActionTarget>(new FakeTarget());
        if (feed)
        {
            s.AddSingleton<ISessionFeed>(new FakeFeed { TurnAfterReads = turnAfterReads });
        }
    });

    [Fact]
    public async Task The_history_gives_every_event_of_the_feed_and_the_status()
    {
        await using var host = await StartAsync();

        var reply = await host.SendAsync(HttpMethod.Get, $"/api/session/{Sid}/history");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(Sid, reply.Json.GetProperty("sid").GetString());
        Assert.Equal("waiting", reply.Json.GetProperty("status").GetProperty("status").GetString());
        Assert.Equal([1L, 2L, 3L], reply.Json.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("seq").GetInt64()));
    }

    [Fact]
    public async Task The_history_has_no_running_status_without_the_message_of_its_turn()
    {
        // the turn starts between the read of the status and that of the events
        await using var host = await StartAsync(turnAfterReads: 1);

        var reply = await host.SendAsync(HttpMethod.Get, $"/api/session/{Sid}/history");

        Assert.Equal([1L, 2L, 3L], reply.Json.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("seq").GetInt64()));
        Assert.Equal("waiting", reply.Json.GetProperty("status").GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_history_needs_the_token_in_the_header()
    {
        await using var host = await StartAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Get, $"/api/session/{Sid}/history", token: null)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Get, $"/api/session/{Sid}/history", token: "wrong")).Status);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await host.SendAsync(HttpMethod.Get, $"/api/session/{Sid}/history?token={LocalHost.Token}", token: null)).Status);
    }

    [Fact]
    public async Task A_session_the_feed_does_not_know_is_not_found()
    {
        await using var host = await StartAsync();

        var reply = await host.SendAsync(HttpMethod.Get, "/api/session/claude-0000beef/history");

        LocalAssert.Error(reply, HttpStatusCode.NotFound, "no such session");
    }

    [Fact]
    public async Task A_panel_without_a_feed_has_no_sessions()
    {
        await using var host = await StartAsync(feed: false);

        var reply = await host.SendAsync(HttpMethod.Get, $"/api/session/{Sid}/history");

        LocalAssert.Error(reply, HttpStatusCode.NotFound, "this panel shows no sessions");
    }
}
