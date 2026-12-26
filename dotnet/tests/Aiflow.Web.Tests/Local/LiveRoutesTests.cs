using System.Net;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Local;

/// <summary>The WebSocket of the panel page: who may open it, the board and the chats on it.</summary>
[Collection(LocalCollection.Name)]
public sealed class LiveRoutesTests() : LocalCase("en")
{
    private const string Sid = FakeFeed.Sid;

    /// <summary>A source whose projects a test changes; it answers only after <see cref="Gate"/>.</summary>
    private sealed class ChangingSource : IProjectSource
    {
        public volatile string[] Keys = ["a"];

        public Task Gate { get; init; } = Task.CompletedTask;

        public async Task<IReadOnlyList<JsonObject>> ProjectsAsync(CancellationToken ct)
        {
            await Gate.WaitAsync(ct);
            return [.. Keys.Select(k => new JsonObject { ["key"] = k, ["name"] = k })];
        }
    }

    private static Task<LocalHost> StartAsync(IProjectSource? source = null, ChangeFeed? changes = null, FakeFeed? feed = null) => LocalHost.StartAsync(s =>
    {
        s.AddSingleton(source ?? new FakeSource("a"));
        s.AddSingleton<IActionTarget>(new FakeTarget());
        s.AddSingleton(changes ?? new ChangeFeed());
        s.AddSingleton<ISessionFeed>(feed ?? new FakeFeed());
    });

    private static Task<LiveClient> OpenAsync(LocalHost host) => LiveClient.ConnectAsync(host.Addresses[0]);

    private static IEnumerable<long> Seqs(JsonObject message) => message["events"]!.AsArray().Select(e => e!["seq"]!.GetValue<long>());

    [Fact]
    public async Task Only_the_page_of_the_panel_with_its_token_opens_the_socket()
    {
        await using var host = await StartAsync();
        var address = host.Addresses[0];

        Assert.Equal(HttpStatusCode.Forbidden, await LiveClient.RefusedAsync(address, token: null));
        Assert.Equal(HttpStatusCode.Forbidden, await LiveClient.RefusedAsync(address, token: "wrong"));
        Assert.Equal(HttpStatusCode.Forbidden, await LiveClient.RefusedAsync(address, origin: "http://example.test"));
        Assert.Equal(HttpStatusCode.Forbidden, await LiveClient.RefusedAsync(address, host: "example.test"));
    }

    [Fact]
    public async Task The_board_comes_as_the_answer_of_the_state_route_and_a_queue_change_at_once()
    {
        var (source, changes) = (new ChangingSource(), new ChangeFeed());
        await using var host = await StartAsync(source, changes);
        await using var page = await OpenAsync(host);

        await page.SendAsync("""{"type":"state","visible":true}""");
        var state = (await page.NextAsync("state"))["state"]!.AsObject();
        var route = JsonNode.Parse((await host.GetAsync("/api/state")).Body)!.AsObject();
        source.Keys = ["a", "b"];
        changes.Changed();
        var patch = await page.NextAsync();

        Assert.Equal(route.Select(f => f.Key), state.Select(f => f.Key));
        Assert.Equal("patch", JsonRead.Str(patch!["type"]));
        Assert.Equal("""["a","b"]""", patch["order"]!.ToJsonString());
        Assert.Equal("b", JsonRead.Str(Assert.Single(patch["projects"]!.AsArray())!["key"]));
    }

    [Fact]
    public async Task A_refresh_is_answered_after_the_state_that_it_asked_for()
    {
        var source = new ChangingSource();
        await using var host = await StartAsync(source);
        await using var page = await OpenAsync(host);
        await page.SendAsync("""{"type":"state","visible":false}""");
        await page.NextAsync("state");

        source.Keys = ["b"];
        await page.SendAsync("""{"type":"refresh","id":7}""");

        Assert.Equal("""["b"]""", (await page.NextAsync("patch"))["order"]!.ToJsonString());
        Assert.Equal(7, JsonRead.Int((await page.NextAsync("refreshed"))["id"]));
    }

    [Fact]
    public async Task A_chat_gets_the_events_after_its_seq_then_the_status_then_each_new_one()
    {
        var feed = new FakeFeed();
        await using var host = await StartAsync(feed: feed);
        await using var page = await OpenAsync(host);

        await page.SendAsync($$"""{"type":"chat","sub":1,"sid":"{{Sid}}","after":1}""");
        var first = await page.NextAsync();
        var status = await page.NextAsync();
        feed.Add("user", "more");
        var added = await page.NextAsync();
        var running = await page.NextAsync();

        Assert.Equal((1L, "events"), (JsonRead.Int(first!["sub"]), JsonRead.Str(first["type"])));
        Assert.Equal([2L, 3L], Seqs(first));
        Assert.Equal((1L, "waiting"), (JsonRead.Int(status!["sub"]), JsonRead.Str(status["status"]!["status"])));
        Assert.Equal([4L], Seqs(added!));
        Assert.Equal("running", JsonRead.Str(running!["status"]!["status"]));
    }

    [Fact]
    public async Task A_running_status_does_not_come_before_the_message_of_its_turn()
    {
        // the turn starts right after the first read of the events
        await using var host = await StartAsync(feed: new FakeFeed { TurnAfterReads = 1 });
        await using var page = await OpenAsync(host);

        await page.SendAsync($$"""{"type":"chat","sub":1,"sid":"{{Sid}}","after":1}""");

        Assert.Equal([2L, 3L], Seqs((await page.NextAsync())!));
        Assert.Equal("waiting", JsonRead.Str((await page.NextAsync())!["status"]!["status"]));
        Assert.Equal([4L], Seqs((await page.NextAsync())!));
        Assert.Equal("running", JsonRead.Str((await page.NextAsync())!["status"]!["status"]));
    }

    [Fact]
    public async Task Each_chat_has_its_own_subscription_that_can_be_replaced_and_ended()
    {
        var feed = new FakeFeed();
        await using var host = await StartAsync(feed: feed);
        await using var page = await OpenAsync(host);

        await page.SendAsync("""{"type":"chat","sub":1,"sid":"claude-0000beef","after":0}""");
        Assert.Equal((1L, "gone"), Named(await page.NextAsync()));

        await page.SendAsync($$"""{"type":"chat","sub":1,"sid":"{{Sid}}","after":3}""");
        Assert.Equal((1L, "session"), Named(await page.NextAsync()));
        await page.SendAsync($$"""{"type":"chat","sub":2,"sid":"{{Sid}}","after":2}""");
        Assert.Equal((2L, "events"), Named(await page.NextAsync()));
        Assert.Equal((2L, "session"), Named(await page.NextAsync()));

        await page.SendAsync("""{"type":"chat_end","sub":1}""");
        await page.SendAsync($$"""{"type":"chat","sub":2,"sid":"{{Sid}}","after":1}""");
        Assert.Equal([2L, 3L], Seqs((await page.NextAsync())!)); // again, from the new seq
        Assert.Equal((2L, "session"), Named(await page.NextAsync()));
        feed.Add("user", "more");
        Assert.Equal((2L, "events"), Named(await page.NextAsync()));
        Assert.Equal((2L, "session"), Named(await page.NextAsync()));

        static (long?, string) Named(JsonObject? message) => (JsonRead.Int(message!["sub"]), JsonRead.Str(message["type"]));
    }

    [Fact]
    public async Task A_slow_state_does_not_hold_a_chat()
    {
        var gate = new TaskCompletionSource();
        await using var host = await StartAsync(new ChangingSource { Gate = gate.Task });
        await using var page = await OpenAsync(host);

        await page.SendAsync("""{"type":"state","visible":true}""");
        await page.SendAsync($$"""{"type":"chat","sub":1,"sid":"{{Sid}}","after":0}""");
        var first = await page.NextAsync();
        gate.SetResult();

        Assert.Equal("events", JsonRead.Str(first!["type"]));
        await page.NextAsync("state");
    }

    [Fact]
    public async Task What_the_panel_does_not_know_does_not_end_the_socket()
    {
        await using var host = await StartAsync();
        await using var page = await OpenAsync(host);

        foreach (var text in new[] { "not json", "[]", "{}", """{"type":"later"}""", """{"type":"chat","sub":"x"}""", """{"type":"chat_end","sub":9}""" })
        {
            await page.SendAsync(text);
        }

        await page.SendAsync("""{"type":"state","visible":true}""");
        await page.NextAsync("state");
    }

    [Fact]
    public async Task A_service_that_stops_closes_the_socket_and_does_not_wait_for_the_page()
    {
        var host = await StartAsync();
        await using var page = await OpenAsync(host);
        await page.SendAsync("""{"type":"state","visible":true}""");
        await page.NextAsync("state");

        var stop = host.DisposeAsync().AsTask();

        Assert.Null(await page.NextAsync());
        await stop.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
