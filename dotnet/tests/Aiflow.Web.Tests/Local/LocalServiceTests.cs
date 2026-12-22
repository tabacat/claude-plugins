using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Local;

/// <summary>An event sink that keeps the events and answers <c>{"ok": true}</c>.</summary>
public sealed class FakeSink(string token) : IEventSink
{
    public List<JsonObject> Events { get; } = [];

    /// <summary>The webhook of a source: null (the default) is an unknown source.</summary>
    public Func<string, JsonObject, IReadOnlyDictionary<string, string>, List<JsonObject>?>? Hook { get; set; }

    public string NotifyToken() => token;

    public JsonObject Submit(JsonObject ev)
    {
        Events.Add(ev);
        return new JsonObject { ["ok"] = true };
    }

    public List<JsonObject>? Webhook(string source, JsonObject body, IReadOnlyDictionary<string, string> query) =>
        Hook?.Invoke(source, body, query);
}

/// <summary>The routes of the panel of the service: <c>/api/wait</c> and <c>/api/notify</c>.</summary>
[Collection(LocalCollection.Name)]
public sealed class LocalServiceTests() : LocalCase("en")
{
    private const string NotifyToken = "notify-test-token";

    [Fact]
    public async Task Wait_without_a_generation_answers_at_once()
    {
        var feed = new ChangeFeed();
        feed.Changed();
        await using var host = await Start(feed, new FakeSink(NotifyToken));

        var watch = Stopwatch.StartNew();
        var reply = await host.GetAsync("/api/wait");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(1, reply.Json.GetProperty("gen").GetInt32());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Wait_with_the_current_generation_returns_the_next_one_after_a_change()
    {
        var feed = new ChangeFeed();
        await using var host = await Start(feed, new FakeSink(NotifyToken));

        var pending = host.GetAsync("/api/wait?gen=0");
        await Task.Delay(200);
        Assert.False(pending.IsCompleted);
        feed.Changed();
        var reply = await pending.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, reply.Json.GetProperty("gen").GetInt32());
    }

    [Fact]
    public async Task Change_feed_wait_returns_after_the_timeout_with_the_same_generation()
    {
        var feed = new ChangeFeed();

        var gen = await feed.WaitAsync(0, TimeSpan.FromMilliseconds(50));

        Assert.Equal(0, gen);
    }

    [Fact]
    public async Task Change_feed_wait_returns_at_once_after_a_change_from_another_thread()
    {
        var feed = new ChangeFeed();
        var waiting = Task.Run(() => feed.Wait(0, TimeSpan.FromSeconds(20)));
        await Task.Delay(100);

        await Task.Run(feed.Changed);

        Assert.Equal(1, await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Notify_with_the_token_reaches_the_sink_with_the_query_fields()
    {
        var sink = new FakeSink(NotifyToken);
        await using var host = await Start(new ChangeFeed(), sink);

        var reply = await host.SendAsync(HttpMethod.Post, $"/api/notify?project=p&token={NotifyToken}",
            """{"text": "fix it", "task": "a"}""", token: null);

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.True(reply.Json.GetProperty("ok").GetBoolean());
        var ev = Assert.Single(sink.Events);
        Assert.Equal("p", JsonRead.Str(ev["project"]));
        Assert.Equal("fix it", JsonRead.Str(ev["text"]));
        Assert.Equal("a", JsonRead.Str(ev["task"]));
        Assert.False(ev.ContainsKey("token"));
    }

    [Fact]
    public async Task Notify_of_a_source_submits_the_events_of_its_webhook()
    {
        var sink = new FakeSink(NotifyToken);
        var seen = new List<(string Source, string Body, string Token)>();
        sink.Hook = (source, body, query) =>
        {
            seen.Add((source, body.ToJsonString(), query.GetValueOrDefault("token", "")));
            return [new JsonObject { ["text"] = "one" }, new JsonObject { ["text"] = "two" }];
        };
        await using var host = await Start(new ChangeFeed(), sink);

        var reply = await host.SendAsync(HttpMethod.Post, $"/api/notify?source=agentation&token={NotifyToken}",
            """{"event": "submit"}""", token: null);

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(2, reply.Json.GetProperty("results").GetArrayLength());
        Assert.Equal(("agentation", """{"event":"submit"}""", NotifyToken), Assert.Single(seen));
        Assert.Equal(["one", "two"], sink.Events.Select(e => JsonRead.Str(e["text"])));
    }

    [Fact]
    public async Task Notify_of_an_unknown_source_takes_the_body_as_events()
    {
        var sink = new FakeSink(NotifyToken);
        await using var host = await Start(new ChangeFeed(), sink);

        var reply = await host.SendAsync(HttpMethod.Post, "/api/notify?source=ci", """{"text": "red"}""", token: NotifyToken);

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var ev = Assert.Single(sink.Events);
        Assert.Equal(("red", "ci"), (JsonRead.Str(ev["text"]), JsonRead.Str(ev["source"])));
    }

    [Fact]
    public async Task Notify_takes_a_list_and_answers_each_result()
    {
        var sink = new FakeSink(NotifyToken);
        await using var host = await Start(new ChangeFeed(), sink);

        var reply = await host.SendAsync(HttpMethod.Post, "/api/notify", """[{"text": "one"}, {"text": "two"}]""", token: NotifyToken);

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(2, reply.Json.GetProperty("results").GetArrayLength());
        Assert.Equal(["one", "two"], sink.Events.Select(e => JsonRead.Str(e["text"])));
    }

    [Fact]
    public async Task Notify_with_a_wrong_token_is_403_and_never_reaches_the_sink()
    {
        var sink = new FakeSink(NotifyToken);
        await using var host = await Start(new ChangeFeed(), sink);

        var wrong = await host.SendAsync(HttpMethod.Post, "/api/notify", """{"text": "x"}""", token: "wrong");
        var panelToken = await host.SendAsync(HttpMethod.Post, "/api/notify", """{"text": "x"}""", token: LocalHost.Token);

        LocalAssert.Error(wrong, HttpStatusCode.Forbidden, "forbidden");
        LocalAssert.Error(panelToken, HttpStatusCode.Forbidden, "forbidden");
        Assert.Empty(sink.Events);
    }

    [Fact]
    public async Task Notify_with_broken_json_is_400()
    {
        await using var host = await Start(new ChangeFeed(), new FakeSink(NotifyToken));

        var reply = await host.SendAsync(HttpMethod.Post, "/api/notify", "{not json", token: NotifyToken);

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
    }

    [Fact]
    public async Task Notify_preflight_allows_any_page_and_a_private_network()
    {
        await using var host = await Start(new ChangeFeed(), new FakeSink(NotifyToken));

        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/notify");
        request.Headers.Add("Origin", "https://example.test");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("*", Header(response, "Access-Control-Allow-Origin"));
        Assert.Equal("POST, OPTIONS", Header(response, "Access-Control-Allow-Methods"));
        Assert.Equal("Content-Type, X-Aiflow-Token", Header(response, "Access-Control-Allow-Headers"));
        Assert.Equal("true", Header(response, "Access-Control-Allow-Private-Network"));
    }

    [Fact]
    public async Task Notify_answer_carries_the_cors_header()
    {
        await using var host = await Start(new ChangeFeed(), new FakeSink(NotifyToken));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/notify")
        {
            Content = new StringContent("""{"text": "x"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(LocalAuth.TokenHeader, NotifyToken);
        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("*", Header(response, "Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task One_project_panel_has_no_notify_and_says_it_is_not_the_service()
    {
        var sink = new FakeSink(NotifyToken);
        await using var host = await LocalHost.StartAsync(s =>
        {
            s.AddSingleton<IProjectSource>(new FakeSource("a"));
            s.AddSingleton<IActionTarget>(new FakeTarget());
            s.AddSingleton<IEventSink>(sink);
        }, service: false);

        var notify = await host.SendAsync(HttpMethod.Post, "/api/notify", """{"text": "x"}""", token: NotifyToken);
        var state = await host.GetAsync("/api/state");

        // without the route the notify token is no panel token: the POST is refused before any route
        Assert.Equal(HttpStatusCode.Forbidden, notify.Status);
        Assert.Empty(sink.Events);
        Assert.False(state.Json.GetProperty("service").GetBoolean());
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : string.Empty;

    private static Task<LocalHost> Start(ChangeFeed feed, IEventSink sink) => LocalHost.StartAsync(s =>
    {
        s.AddSingleton<IProjectSource>(new FakeSource("a"));
        s.AddSingleton<IActionTarget>(new FakeTarget());
        s.AddSingleton(feed);
        s.AddSingleton(sink);
    });
}
