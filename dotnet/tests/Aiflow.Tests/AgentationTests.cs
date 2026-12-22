using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service;
using Aiflow.Testing;

namespace Aiflow.Tests;

/// <summary>
/// The agentation adapter: the SSE stream of the server and the webhooks of the toolbar give aiflow events
/// (<c>test_agentation.py</c>, at the level of the functions: the delivery is checked by the amend commands of the task).
/// </summary>
public sealed class AgentationTests : IDisposable
{
    private const string Page = "http://localhost:5175/entries";
    private const long ToolbarTime = 1796218831653;

    private readonly TempProject _p = new();
    private readonly Dictionary<string, JsonObject> _pages = [];
    private readonly Watcher _w;

    public AgentationTests()
    {
        _pages["S1"] = new JsonObject { ["id"] = "S1", ["url"] = Page, ["annotations"] = new JsonArray() };
        _w = new Watcher(() => "http://localhost:4747/", Submit, _ => { }, path => _pages[path[(path.LastIndexOf('/') + 1)..]]);
    }

    private string Home => Path.Combine(_p.Tmp, "home");

    public void Dispose() => _p.Dispose();

    [Fact]
    public void AnnotationReachesTheTaskThatServesThePage()
    {
        LiveSession();
        Serve("live", 5175);
        Assert.True(_w.Handle(Created()));
        var amend = Assert.Single(Amends());
        Assert.Equal(("live", "agentation"), (JsonRead.Str(amend["id"]), JsonRead.Str(amend["source"])));
        var text = JsonRead.Str(amend["text"]);
        Assert.Contains("кнопка синяя", text);
        Assert.Contains("agentation_reply(annotationId=\"A1\")", text);
        Assert.Contains("Element: button.save", text);
        Assert.StartsWith($"Annotation A1 from agentation on {Page}:", text);
    }

    [Fact]
    public void ReplayedAnnotationComesOnce()
    {
        LiveSession();
        Serve("live", 5175);
        var first = Created();
        Assert.True(_w.Handle(first));
        var replay = (JsonObject)first.DeepClone();
        replay["sequence"] = 0; // on a reconnection the server sends the unhandled annotations again
        Assert.False(_w.Handle(replay));
        Assert.Single(Amends());
    }

    [Fact]
    public void WebhookTakesTheServerCopyAndSseDoesNotRepeatIt()
    {
        LiveSession();
        Serve("live", 5175);
        BornBeforeTheAnnotation();
        var copy = ServerCopy();
        var evs = Agentation.Webhook(AddBody("http://localhost:5175/x"), wait: 0, getJson: ServerUp(copy));
        Assert.Contains("agentation_reply(annotationId=\"mx66\")", JsonRead.Str(evs[0]["text"])); // the server's id, not the toolbar's
        Assert.True(JsonRead.Truthy(Submit(evs[0])["ok"]));
        Assert.False(_w.Handle(new JsonObject { ["type"] = "annotation.created", ["sessionId"] = "S1", ["sequence"] = 7, ["payload"] = copy }));
        Assert.Single(Amends());
    }

    [Fact]
    public void SseFirstThenTheWebhookIsARepeat()
    {
        LiveSession();
        Serve("live", 5175);
        BornBeforeTheAnnotation();
        var copy = ServerCopy();
        Assert.True(_w.Handle(new JsonObject { ["type"] = "annotation.created", ["sessionId"] = "S1", ["sequence"] = 7, ["payload"] = copy.DeepClone() }));
        var evs = Agentation.Webhook(AddBody("http://localhost:5175/x"), wait: 0, getJson: ServerUp(copy));
        Assert.True(JsonRead.Truthy(Submit(evs[0])["duplicate"]));
    }

    [Fact]
    public void AnnotationDeliveredUnderTheOldKeyIsNotRepeated()
    {
        LiveSession();
        Serve("live", 5175);
        AiflowJson.Write(Path.Combine(Home, "events-seen.json"),
            new JsonObject { ["seen"] = new JsonObject { ["agentation:a:A1"] = "2026-12-02T13:44:45+00:00" } });
        Assert.False(_w.Handle(Created())); // an older version kept the annotation by its id, not by its timestamp
    }

    [Fact]
    public void WebhookWaitsForSseWhileTheCopyIsNotOnTheServer() =>
        Assert.Empty(Agentation.Webhook(AddBody("http://localhost:5175/"), wait: 0, getJson: ServerUp()));

    [Fact]
    public void WithoutTheServerTheWebhookBringsTheToolbarAnnotation()
    {
        var ev = Assert.Single(Agentation.Webhook(AddBody("http://localhost:5175/"), wait: 0, getJson: ServerDown));
        Assert.Contains("1796218831653", JsonRead.Str(ev["text"]));
        Assert.Equal(5175L, ev["port"]!.GetValue<long>());
        Assert.Equal("a:t1796218831653", JsonRead.Str(ev["key"]));
        Assert.Equal(ToolbarTime, ev["created"]!.GetValue<long>());
    }

    [Fact]
    public void WebhookSubmitBringsEveryPendingAnnotation()
    {
        var body = new JsonObject
        {
            ["event"] = "submit",
            ["url"] = "http://localhost:5175/",
            ["output"] = "…",
            ["annotations"] = new JsonArray(Annotation("A1"), Annotation("A2"), Annotation("A3", new JsonObject { ["status"] = "resolved" })),
        };
        Assert.Equal(2, Agentation.Webhook(body, wait: 0, getJson: ServerDown).Count);
        var server = new JsonObject
        {
            ["sessionId"] = "S1",
            ["output"] = "…",
            ["annotations"] = new JsonArray(Annotation("A4", new JsonObject { ["sessionId"] = "S1" })),
        };
        Assert.Contains("A4", JsonRead.Str(Agentation.Webhook(server, wait: 0, getJson: ServerUp())[0]["text"])); // the server's webhook
        Assert.Empty(Agentation.Webhook(new JsonObject { ["event"] = "annotation.delete", ["annotation"] = Annotation() }));
    }

    [Fact]
    public void UrlOfTheQueryServesWhenTheBodyHasNone()
    {
        var body = new JsonObject { ["event"] = "annotation.add", ["annotation"] = Annotation(extra: new JsonObject { ["timestamp"] = null }) };
        var ev = Assert.Single(Agentation.Webhook(body, new Dictionary<string, string> { ["url"] = "http://localhost:6100/" }));
        Assert.Equal(6100L, ev["port"]!.GetValue<long>());
    }

    [Fact]
    public void AbsoluteSourceFileFindsTheWorktree()
    {
        LiveSession("a");
        LiveSession("b");
        var src = Path.Combine(_p.Root, ".claude", "worktrees", "b", "src", "App.tsx");
        var ev = Agentation.AnnotationEvent(Annotation(extra: new JsonObject { ["sourceFile"] = $"{src}:12:4" }), "http://localhost:9999/")!;
        Assert.Equal(src, JsonRead.Str(ev["path"]));
        Assert.Equal("b", JsonRead.Str(Submit(ev)["task"]));
        var rel = Agentation.AnnotationEvent(Annotation(extra: new JsonObject { ["sourceFile"] = "src/App.tsx:12" }), "http://localhost:9999/")!;
        Assert.Null(rel["path"]);
    }

    [Fact]
    public void HumanReplyInTheThreadComesWithItsAnnotation()
    {
        LiveSession();
        Serve("live", 5175);
        var msg = new JsonObject { ["id"] = "M1", ["role"] = "human", ["content"] = "нет, темнее", ["timestamp"] = NowMs() };
        _pages["S1"]["annotations"] = new JsonArray(new JsonObject { ["id"] = "A1", ["comment"] = "кнопка синяя", ["thread"] = new JsonArray(msg.DeepClone()) });
        Assert.True(_w.Handle(new JsonObject { ["type"] = "thread.message", ["sessionId"] = "S1", ["payload"] = msg }));
        var text = JsonRead.Str(Assert.Single(Amends())["text"]);
        Assert.Contains("replied in the thread of agentation annotation A1 (\"кнопка синяя\")", text);
        Assert.Contains("нет, темнее", text);
    }

    [Fact]
    public void AgentReplyIsNotSentBack()
    {
        LiveSession();
        var msg = new JsonObject { ["id"] = "M2", ["role"] = "agent", ["content"] = "сделал", ["timestamp"] = NowMs() };
        Assert.False(_w.Handle(new JsonObject { ["type"] = "thread.message", ["sessionId"] = "S1", ["payload"] = msg }));
        Assert.Empty(Amends());
    }

    [Fact]
    public void ServerAddressFromTheMcpConfig()
    {
        var mcp = Path.Combine(_p.Root, ".mcp.json");
        Assert.Equal(Agentation.DefaultUrl, Agentation.DiscoverUrl([_p.Root], []));
        AiflowJson.Write(mcp, Mcp("-y", "agentation-mcp", "server", "--port", "4800"));
        Assert.Equal("http://localhost:4800", Agentation.DiscoverUrl([_p.Root], []));
        AiflowJson.Write(mcp, Mcp("agentation-mcp", "server", "--http-url", "http://127.0.0.1:5000/"));
        Assert.Equal("http://127.0.0.1:5000", Agentation.DiscoverUrl([_p.Root], []));
        var claudeJson = Path.Combine(_p.Tmp, ".claude.json");
        AiflowJson.Write(claudeJson, new JsonObject
        {
            ["projects"] = new JsonObject { ["C:/x"] = Mcp("agentation-mcp", "server", "--port", "4900") },
        });
        Assert.Equal("http://localhost:4900", Agentation.DiscoverUrl([], [claudeJson]));
        // an empty address is skipped: the next server, else the default
        AiflowJson.Write(claudeJson, new JsonObject
        {
            ["projects"] = new JsonObject { ["C:/x"] = Mcp("agentation-mcp", "server", "--http-url", "/") },
        });
        AiflowJson.Write(mcp, Mcp("-y", "agentation-mcp", "server", "--port", "4800"));
        Assert.Equal("http://localhost:4800", Agentation.DiscoverUrl([_p.Root], [claudeJson]));
        Assert.Equal(Agentation.DefaultUrl, Agentation.DiscoverUrl([], [claudeJson]));
    }

    [Theory]
    [InlineData("--http-url", "http://192.0.2.10:4747", null)]
    [InlineData("--http-url", "https://agentation.example.com", null)]
    [InlineData("--http-url", "http://localhost.example.com:5000", null)]
    [InlineData("--http-url", "http://user@127.0.0.1:5000", null)]
    [InlineData("--http-url", "ftp://127.0.0.1:5000", null)]
    [InlineData("--http-url", "not an address", null)]
    [InlineData("--port", "4800@example.com", null)]
    [InlineData("--port", "4800.example.com", null)]
    [InlineData("--port", "x", null)]
    [InlineData("--port", "4800", "http://localhost:4800")]
    [InlineData("--http-url", "http://127.0.0.1:5000/", "http://127.0.0.1:5000")]
    [InlineData("--http-url", "http://[::1]:5000", "http://[::1]:5000")]
    [InlineData("--http-url", "https://LOCALHOST:5000", "https://LOCALHOST:5000")]
    public void OnlyALoopbackAddressOfTheMcpConfigIsUsed(string flag, string value, string? expected)
    {
        var mcp = Path.Combine(_p.Root, ".mcp.json");
        var claudeJson = Path.Combine(_p.Tmp, ".claude.json");
        AiflowJson.Write(mcp, Mcp("agentation-mcp", "server", flag, value));
        AiflowJson.Write(claudeJson, Mcp("agentation-mcp", "server", flag, value));
        Assert.Equal(expected ?? Agentation.DefaultUrl, Agentation.DiscoverUrl([_p.Root], []));
        Assert.Equal(expected ?? Agentation.DefaultUrl, Agentation.DiscoverUrl([], [claudeJson]));

        // the next configured server is used when the first one is skipped
        AiflowJson.Write(mcp, Mcp("agentation-mcp", "server", "--port", "4900"));
        Assert.Equal(expected ?? "http://localhost:4900", Agentation.DiscoverUrl([_p.Root], [claudeJson]));
    }

    [Fact]
    public async System.Threading.Tasks.Task AnExplicitUrlOfTheSourceIsNotLimited()
    {
        var logged = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        var run = System.Threading.Tasks.Task.Run(() => Agentation.Run(new JsonObject { ["url"] = "http://agentation.invalid:4747" },
            () => [_p.Root], ev => ev, line => logged.TrySetResult(line), stop.Token));
        Assert.StartsWith("agentation: http://agentation.invalid:4747 unavailable (", await logged.Task.WaitAsync(TimeSpan.FromSeconds(60)));
        stop.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async System.Threading.Tasks.Task ARedirectOfTheServerIsNotFollowed()
    {
        using var target = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        using var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        target.Start();
        server.Start();
        var body = "{\"url\": \"http://localhost:5175/\"}";
        var answers = new[]
        {
            AnswerAsync(server, $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{Port(target)}/sessions/S1\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"),
            AnswerAsync(target, $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"),
        };

        var watcher = new Watcher(() => $"http://127.0.0.1:{Port(server)}", Submit, _ => { });
        Assert.Throws<HttpRequestException>(() => watcher.Handle(Created()));

        await answers[0].WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(answers[1].IsCompleted); // the second address got no request
    }

    private static int Port(System.Net.Sockets.TcpListener listener) => ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

    // one request, one answer; a listener that is stopped before a request ends quietly
    private static async System.Threading.Tasks.Task AnswerAsync(System.Net.Sockets.TcpListener listener, string answer)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[4096];
            _ = await stream.ReadAsync(buffer);
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(answer));
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or ObjectDisposedException or IOException)
        {
        }
    }

    [Fact]
    public void LongTextsAreCutByCharactersNotByUtf16Units()
    {
        // 199 letters, then an emoji (two UTF-16 units, one character) at position 200, then more
        var comment = new string('a', 199) + "😀" + "tail";
        var reply = Agentation.ReplyText(new JsonObject { ["id"] = "A1", ["comment"] = comment }, new JsonObject { ["content"] = "ok" });
        Assert.Contains($"(\"{new string('a', 199)}😀\")", reply);
        var selected = new string('b', 399) + "😀" + "tail";
        var text = Agentation.AnnotationText(new JsonObject { ["id"] = "A1", ["selectedText"] = selected }, Page);
        Assert.Contains($"Selected text: {new string('b', 399)}😀\n", text);
        var shorter = new string('c', 198) + "😀😀" + "x";
        var cut = Agentation.ReplyText(new JsonObject { ["id"] = "A1", ["comment"] = shorter }, new JsonObject { ["content"] = "ok" });
        Assert.Contains($"(\"{new string('c', 198)}😀😀\")", cut); // 200 characters, 202 UTF-16 units
    }

    [Fact]
    public void TheAdapterIsRegisteredForItsSource()
    {
        var adapter = EventAdapters.Of(Agentation.Source);
        Assert.NotNull(adapter);
        Assert.Null(EventAdapters.Of("nope"));
        Assert.Empty(adapter.Webhook(new JsonObject { ["event"] = "annotation.delete" }));
    }

    [Fact]
    public async System.Threading.Tasks.Task RunLogsAnUnavailableServerAndStopsOnCancel()
    {
        var logs = new List<string>();
        var logged = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        var run = System.Threading.Tasks.Task.Run(() => Agentation.Run(new JsonObject { ["url"] = "http://127.0.0.1:1" }, () => [],
            _ => throw new InvalidOperationException("nothing to submit"), line =>
            {
                lock (logs)
                {
                    logs.Add(line);
                }

                logged.Set();
            }, stop.Token));
        Assert.True(logged.Wait(TimeSpan.FromSeconds(30)));
        stop.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        lock (logs)
        {
            var line = Assert.Single(logs);
            Assert.StartsWith("agentation: http://127.0.0.1:1 unavailable (", line);
            Assert.EndsWith("); retrying every 20 s", line);
        }
    }

    private JsonObject Submit(JsonObject ev) => Events.Submit([_p.Root], ev, Home);

    private void LiveSession(string tid = "live")
    {
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = tid, ["text"] = $"сделать {tid}", ["kind"] = "session" });
        _p.Store.SaveTask(t);
    }

    // the toolbar timestamp of the tests is fixed: the task must be older
    private void BornBeforeTheAnnotation()
    {
        var t = _p.Store.Task("live")!;
        t["created_at"] = "2020-01-01T00:00:00+00:00";
        _p.Store.SaveTask(t);
    }

    private void Serve(string tid, int port) =>
        AiflowJson.Write(ServeFile.ServePath(_p.Store, tid), new JsonObject { ["web"] = new JsonObject { ["name"] = "web", ["port"] = port } });

    private List<JsonObject> Amends() =>
        [.. _p.Store.PendingCommands().Select(c => c!.AsObject()).Where(c => JsonRead.Str(c["cmd"]) == "amend")];

    private static double NowMs() => (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 + 1) * 1000;

    private static JsonObject Annotation(string aid = "A1", JsonObject? extra = null)
    {
        var a = new JsonObject
        {
            ["id"] = aid,
            ["comment"] = "кнопка синяя",
            ["element"] = "button.save",
            ["status"] = "pending",
            ["timestamp"] = NowMs(),
        };
        foreach (var (key, value) in extra ?? [])
        {
            a[key] = value?.DeepClone();
        }

        return a;
    }

    private static JsonObject Created() =>
        new() { ["type"] = "annotation.created", ["sessionId"] = "S1", ["sequence"] = 5, ["payload"] = Annotation() };

    // the annotation as the webhook of the toolbar sends it: its own id, no sessionId
    private static JsonObject Toolbar() => new()
    {
        ["id"] = ToolbarTime.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["comment"] = "кнопка синяя",
        ["element"] = "button.save",
        ["timestamp"] = ToolbarTime,
    };

    private static JsonObject ServerCopy()
    {
        var copy = Toolbar();
        copy["id"] = "mx66";
        copy["sessionId"] = "S1";
        copy["status"] = "pending";
        return copy;
    }

    private static JsonObject AddBody(string url) => new() { ["event"] = "annotation.add", ["url"] = url, ["annotation"] = Toolbar() };

    private static Func<string, JsonNode?> ServerUp(params JsonObject[] items) =>
        _ => new JsonObject { ["annotations"] = new JsonArray([.. items.Select(i => (JsonNode?)i.DeepClone())]) };

    private static JsonNode? ServerDown(string url) => throw new IOException("connection refused");

    private static JsonObject Mcp(params string[] args) => new()
    {
        ["mcpServers"] = new JsonObject
        {
            ["agentation"] = new JsonObject { ["command"] = "npx", ["args"] = new JsonArray([.. args.Select(a => (JsonNode?)a)]) },
        },
    };
}
