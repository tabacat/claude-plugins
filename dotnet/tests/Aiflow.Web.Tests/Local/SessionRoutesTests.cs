using System.Net;
using System.Text.Json.Nodes;
using Aiflow.Server.Modes;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Local;

/// <summary>The history and the event stream of a session in a holder on the local panel.</summary>
[Collection(LocalCollection.Name)]
public sealed class SessionRoutesTests() : LocalCase("en")
{
    private const string Sid = "opencode-0000abcd";

    /// <summary>A feed with one session of three events; any other sid is unknown.</summary>
    private sealed class FakeFeed : ISessionFeed
    {
        public List<JsonObject> Lines { get; } =
        [
            Event(1, "turn_start"),
            Event(2, "user", "go"),
            Event(3, "text", "done"),
        ];

        /// <summary>A turn with the message 4 starts right after this many reads of the events; 0: never.</summary>
        public int TurnAfterReads { get; init; }

        private int _reads;

        public IReadOnlyList<JsonObject>? Events(string sid, long after)
        {
            if (sid != Sid)
            {
                return null;
            }

            List<JsonObject> found = [.. Lines.Where(e => e["seq"]!.GetValue<long>() > after).Select(e => e.DeepClone().AsObject())];
            if (++_reads == TurnAfterReads)
            {
                Lines.Add(Event(4, "user", "more"));
            }

            return found;
        }

        public JsonObject? Status(string sid) =>
            sid == Sid ? new JsonObject { ["status"] = Lines.Count > 3 ? "running" : "waiting", ["live"] = true } : null;

        private static JsonObject Event(long seq, string kind, string? text = null) =>
            new() { ["v"] = 1, ["seq"] = seq, ["turn"] = 1, ["kind"] = kind, ["text"] = text };
    }

    private static Task<LocalHost> StartAsync(bool feed = true, int turnAfterReads = 0) => LocalHost.StartAsync(s =>
    {
        s.AddSingleton<IProjectSource>(new FakeSource());
        s.AddSingleton<IActionTarget>(new FakeTarget());
        if (feed)
        {
            s.AddSingleton<ISessionFeed>(new FakeFeed { TurnAfterReads = turnAfterReads });
        }
    });

    // the ids of the events and the status that the stream sends before its first quiet poll
    private static async Task<(List<long> Ids, string? Status)> StreamAsync(LocalHost host, string path, string? lastEventId = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(LocalAuth.TokenHeader, LocalHost.Token);
        if (lastEventId is not null)
        {
            request.Headers.Add("Last-Event-ID", lastEventId);
        }

        using var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var ids = new List<long>();
        var session = false;
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("id: ", StringComparison.Ordinal))
            {
                ids.Add(long.Parse(line[4..], System.Globalization.CultureInfo.InvariantCulture));
            }
            else if (line == "event: session")
            {
                session = true;
            }
            else if (session && line.StartsWith("data: ", StringComparison.Ordinal))
            {
                // the status comes after the events of the same poll
                return (ids, JsonNode.Parse(line[6..])!["status"]!.GetValue<string>());
            }
        }

        return (ids, null);
    }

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
    public async Task The_stream_sends_only_the_events_after_the_given_seq_with_the_seq_as_the_id()
    {
        await using var host = await StartAsync();

        var (ids, status) = await StreamAsync(host, $"/api/session/{Sid}/events?after=1&token={LocalHost.Token}");

        Assert.Equal([2L, 3L], ids);
        Assert.Equal("waiting", status);
    }

    [Fact]
    public async Task A_running_status_does_not_come_before_the_message_of_its_turn()
    {
        // the turn starts between the two reads of one poll; the first read only checks that the session is there
        await using var host = await StartAsync(turnAfterReads: 2);

        var (ids, status) = await StreamAsync(host, $"/api/session/{Sid}/events?after=1");

        Assert.Equal([2L, 3L], ids);
        Assert.Equal("waiting", status); // the next poll sends the message, then `running`
    }

    [Fact]
    public async Task A_reconnect_with_the_last_event_id_resumes_after_it()
    {
        await using var host = await StartAsync();

        var (ids, _) = await StreamAsync(host, $"/api/session/{Sid}/events", lastEventId: "2");

        Assert.Equal([3L], ids);
    }

    [Theory]
    [InlineData("history")]
    [InlineData("events")]
    public async Task A_missing_or_wrong_token_is_forbidden(string route)
    {
        await using var host = await StartAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Get, $"/api/session/{Sid}/{route}", token: null)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Get, $"/api/session/{Sid}/{route}", token: "wrong")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendAsync(HttpMethod.Get, $"/api/session/{Sid}/{route}?token=wrong", token: null)).Status);
    }

    [Theory]
    [InlineData("history")]
    [InlineData("events")]
    public async Task A_session_the_feed_does_not_know_is_not_found(string route)
    {
        await using var host = await StartAsync();

        var reply = await host.SendAsync(HttpMethod.Get, $"/api/session/claude-0000beef/{route}");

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
