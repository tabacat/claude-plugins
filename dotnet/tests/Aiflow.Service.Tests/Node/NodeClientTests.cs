using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Service.Actions;
using Aiflow.Service.Node;
using Aiflow.Testing;

namespace Aiflow.Service.Tests.Node;

/// <summary>
/// The node client on the fake server: short intervals of the environment (restored after the test), the project of
/// the case as the only project of the service, the real clock (the intervals are real time) and the log in a list.
/// </summary>
public abstract class NodeClientCase : ServiceCase
{
    private static readonly Dictionary<string, string> Fast = new(StringComparer.Ordinal)
    {
        ["AIFLOW_NODE_HEARTBEAT"] = "60",
        ["AIFLOW_NODE_PENDING_RETRY"] = "0.3",
        ["AIFLOW_NODE_WAIT"] = "1",
        ["AIFLOW_NODE_RETRY"] = "0.2",
    };

    private readonly Dictionary<string, string?> _env = [];
    private readonly List<NodeClient> _clients = [];

    protected NodeClientCase()
    {
        foreach (var (name, value) in Fast)
        {
            _env[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        Roots.Add(Root);
        Key = PanelLinks.ProjectKey(Root);
    }

    protected static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>The project folders of the service.</summary>
    protected List<string> Roots { get; } = [];

    protected string Key { get; }

    /// <summary>The lines the clients logged.</summary>
    protected List<string> Logged { get; } = [];

    /// <summary>The log writer throws an <see cref="IOException"/> after it records the line.</summary>
    protected bool LogFails { get; set; }

    protected static void SetEnv(string name, string value) => Environment.SetEnvironmentVariable(name, value);

    /// <summary>A client over the projects and the actions of the panel without the service, or over <paramref name="run"/>.</summary>
    protected NodeClient Client(bool start = true, Func<JsonObject, string, (int Status, JsonObject Body)>? run = null)
    {
        var projects = new LocalProjects(() => Roots, TimeProvider.System);
        var actions = PanelHost.ActionsOf(projects, null, null, Seams);
        var client = new NodeClient(projects.Stores, run ?? actions.Run, projects.ProjectState, TimeProvider.System, line =>
        {
            lock (Logged)
            {
                Logged.Add(line);
            }

            if (LogFails)
            {
                throw new IOException("the log is on a full disk");
            }
        });
        _clients.Add(client);
        return start ? client.Start() : client;
    }

    /// <summary><c>aiflow node join</c> of the box; → the node id.</summary>
    protected string Join(NodeServerStub stub)
    {
        var r = NodeCli.Enroll(stub.Origin, "box", false, Clock);
        Assert.Equal(0, r.Code);
        return r.NodeId;
    }

    protected static T Wait<T>(Func<T?> probe, TimeSpan? timeout = null)
        where T : class
    {
        T? value = null;
        Assert.True(NodeServerStub.WaitFor(() => (value = probe()) is not null, timeout ?? Timeout), "timed out");
        return value!;
    }

    protected static JsonObject Status() => NodeFiles.LoadStatus();

    protected void AddTask(string id)
    {
        var task = TaskIntake.NormalizeTask(new JsonObject { ["id"] = id, ["text"] = $"сделать {id}" });
        Store.SaveTask(task);
    }

    public override void Dispose()
    {
        foreach (var client in _clients)
        {
            client.Close(TimeSpan.FromSeconds(5));
        }

        foreach (var (name, value) in _env)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        base.Dispose();
    }
}

/// <summary>The token: reused, renewed near its end and after a 401; pending, revoked and an unknown node.</summary>
public sealed class NodeTokenTests : NodeClientCase
{
    private static string Token(NodeClient c, NodeClient.Ident ident, bool force = false) => c.GetToken(ident, force);

    [Fact]
    public async Task Token_is_reused_then_renewed_near_its_end_and_after_401()
    {
        await using var stub = await NodeServerStub.StartAsync();
        stub.EnrollStatus = "approved";
        Join(stub);
        var c = Client(start: false);
        var ident = c.Ready()!;

        Token(c, ident);
        Token(c, ident);
        Assert.Equal(1, stub.TokensIssued);
        stub.TokenTtl = TimeSpan.FromSeconds(300); // less than 10 minutes: renewed at every call
        Token(c, ident, force: true);
        Token(c, ident);
        Assert.Equal(3, stub.TokensIssued);
        stub.TokenTtl = TimeSpan.FromHours(1);
        Token(c, ident, force: true);
        stub.ClearTokens(); // the server forgot the token: 401 → one new token and a retry

        var (code, _) = c.Authed(ident, "PUT", "/node/v1/state", c.Snapshot(1), compress: true);

        Assert.Equal(204, code);
        Assert.Equal(5, stub.TokensIssued);
    }

    [Fact]
    public async Task Pending_node_asks_again_after_the_interval()
    {
        await using var stub = await NodeServerStub.StartAsync();
        stub.EnrollStatus = "approved";
        var nid = Join(stub);
        var c = Client(start: false);
        var ident = c.Ready()!;
        stub.Nodes[nid].Status = "pending";

        Assert.Equal("pending", Assert.Throws<NodeClient.BlockedException>(() => Token(c, ident)).Status);

        Assert.Null(c.Ready());
        Assert.Equal("pending", JsonRead.Str(Status()["status"]));
        Thread.Sleep(400);
        Assert.NotNull(c.Ready());
        stub.Nodes[nid].Status = "approved";
        Assert.NotEmpty(Token(c, ident));
        Assert.Equal("approved", JsonRead.Str(NodeCli.Status()["status"]));
    }

    [Fact]
    public async Task Revoked_node_makes_no_requests_until_a_new_join()
    {
        await using var stub = await NodeServerStub.StartAsync();
        stub.EnrollStatus = "approved";
        var nid = Join(stub);
        stub.Nodes[nid].Status = "revoked";

        Client();

        Assert.True(NodeServerStub.WaitFor(() => JsonRead.AsString(Status()["status"]) == "revoked", Timeout));
        Thread.Sleep(200);
        var seen = stub.Requests.Count;
        Thread.Sleep(800);
        Assert.Equal(seen, stub.Requests.Count);
        Assert.Null(Client(start: false).Ready()); // also after a restart of the service
        Assert.Equal("revoked", JsonRead.Str(NodeCli.Status()["status"]));
        Assert.Equal("сервер отозвал ноду: нужен новый aiflow node join", JsonRead.Str(Status()["last_error"]!["message"]));
    }

    [Fact]
    public async Task Unknown_node_is_told_to_join_again()
    {
        await using var stub = await NodeServerStub.StartAsync();
        stub.EnrollStatus = "approved";
        Join(stub);
        var c = Client(start: false);
        var ident = c.Ready()!;
        stub.Nodes.Clear();

        Assert.Equal("not_joined", Assert.Throws<NodeClient.BlockedException>(() => Token(c, ident)).Status);

        var status = NodeCli.Status();
        Assert.Equal("not_joined", JsonRead.Str(status["status"]));
        Assert.Contains("aiflow node join", JsonRead.Str(status["last_error"]!["message"]), StringComparison.Ordinal);
        Assert.Null(c.Ready());
    }
}

/// <summary>The snapshot: what it hides, its seq, and when it is sent.</summary>
public sealed class NodeSnapshotTests : NodeClientCase
{
    [Fact]
    public void Snapshot_has_no_paths_or_commands_and_hides_a_closed_project()
    {
        var config = (JsonObject)AiflowJson.Read(Path.Combine(Root, ".aiflow", "config.json"))!;
        config["test_command"] = "pytest --secret-flag";
        config["worktree_setup"] = "make secret-setup";
        AiflowJson.Write(Path.Combine(Root, ".aiflow", "config.json"), config);
        Store.Event("config", null, "команда тестов: pytest --secret-flag (из панели)");
        Store.Event("plan_ready", null, $"план: {Path.Combine(Root, "docs", "a.md")}");
        AddTask("fix-cart");
        var other = Path.Combine(Project.Tmp, "private");
        Directory.CreateDirectory(Path.Combine(other, ".aiflow"));
        AiflowJson.Write(Path.Combine(other, ".aiflow", "config.json"), new JsonObject { ["remote"] = false });
        Roots.Add(other);

        var snap = Client(start: false).Snapshot(7);

        Assert.Equal([Key], snap["projects"]!.AsArray().Select(p => JsonRead.Str(p!["key"])));
        Assert.Equal(7L, JsonRead.Int(snap["seq"]));
        var text = AiflowJson.Line(snap);
        foreach (var secret in new[] { Root, Root.Replace('\\', '/'), "secret-flag", "secret-setup",
                     Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }

        Assert.Contains("<project>", text, StringComparison.Ordinal);
        Assert.Null(snap["projects"]![0]!["root"]);
    }

    [Fact]
    public void Hash_ignores_now_and_seq_at_any_depth_and_the_key_order()
    {
        var a = JsonNode.Parse("""{"seq":1,"now":"x","projects":[{"now":"y","b":1,"a":[{"now":2,"c":3}]}]}""");
        var b = JsonNode.Parse("""{"projects":[{"a":[{"c":3,"now":5}],"b":1}],"seq":9}""");
        var c = JsonNode.Parse("""{"projects":[{"a":[{"c":4}],"b":1}]}""");

        Assert.Equal(NodeClient.SnapshotHash(a), NodeClient.SnapshotHash(b));
        Assert.NotEqual(NodeClient.SnapshotHash(a), NodeClient.SnapshotHash(c));
    }

    [Fact]
    public async Task Snapshot_is_sent_on_a_change_and_at_the_heartbeat_only()
    {
        SetEnv("AIFLOW_NODE_HEARTBEAT", "3");
        await using var stub = await NodeServerStub.StartAsync();
        stub.EnrollStatus = "approved";
        Join(stub);
        var c = Client();
        // the first snapshot may leave while the panel still loads the sessions: that is a change, it is sent
        Wait(() => stub.States.LastOrDefault() is JsonObject s
            && !s["projects"]!.AsArray().Any(p => JsonRead.Truthy(p!["sessions_loading"])) ? s : null);
        var start = stub.States.Count;

        c.Poke(); // a pass without changes sends nothing
        Thread.Sleep(600);
        Assert.Equal(start, stub.States.Count);

        AddTask("new-task");
        c.Poke();
        Assert.True(NodeServerStub.WaitFor(() => stub.States.Count >= start + 1, TimeSpan.FromSeconds(2)));
        Assert.Contains("new-task", stub.States.ElementAt(start)!.ToJsonString(), StringComparison.Ordinal);

        // the heartbeat: an unchanged snapshot, sent again
        var (first, beat) = Wait(() =>
        {
            var s = stub.States.Skip(start).ToList();
            return s.Zip(s.Skip(1)).Where(p => NodeClient.SnapshotHash(p.First) == NodeClient.SnapshotHash(p.Second))
                .Select(p => Tuple.Create(p.First!, p.Second!)).FirstOrDefault();
        });
        Assert.True(JsonRead.Int(first["seq"]) < JsonRead.Int(beat["seq"]));
        Assert.True(JsonRead.Truthy(NodeCli.Status()["last_state_at"]));
        Assert.Equal("gzip", stub.RequestsTo("/node/v1/state").First().Headers["content-encoding"]);
    }
}

/// <summary>The commands of the server: run as remote actions, answered once, remembered in <c>seen.json</c>.</summary>
public sealed class NodeCommandTests : NodeClientCase
{
    private NodeServerStub _stub = null!;

    private async Task<NodeServerStub> Server(Func<JsonObject, string, (int Status, JsonObject Body)>? run = null)
    {
        _stub = await NodeServerStub.StartAsync();
        _stub.EnrollStatus = "approved";
        Join(_stub);
        Client(run: run);
        return _stub;
    }

    private JsonObject Command(JsonObject fields)
    {
        fields["id"] ??= Guid.NewGuid().ToString("N");
        _stub.Commands.Enqueue(fields);
        return fields;
    }

    private JsonObject Result(int count = 1) =>
        Wait(() => _stub.Results.Count >= count ? (JsonObject)_stub.Results.ElementAt(count - 1)! : null);

    private string ResultPath() =>
        Wait(() => _stub.Requests.FirstOrDefault(r => r.Path.EndsWith("/result", StringComparison.Ordinal))?.Path);

    [Fact]
    public async Task Pause_of_alice_is_a_queue_command_of_the_remote_user()
    {
        await using var stub = await Server();

        var cmd = Command(new JsonObject { ["project"] = Key, ["action"] = "pause", ["issued_by"] = "alice" });

        var result = Result();
        Assert.True(JsonRead.Truthy(result["ok"]), result.ToJsonString());
        Assert.Equal($"/node/v1/commands/{cmd["id"]}/result", ResultPath());
        var pending = Store.PendingCommands();
        Assert.Contains(pending, c => JsonRead.AsString(c!["cmd"]) == "pause" && JsonRead.AsString(c["reason"]) == "remote: alice");
    }

    [Fact]
    public async Task Local_only_expired_and_unknown_project_are_refused()
    {
        await using var stub = await Server();

        Command(new JsonObject { ["project"] = Key, ["action"] = "open_session", ["task"] = "x" });
        Command(new JsonObject { ["project"] = Key, ["action"] = "pause", ["expires_at"] = RemoteState.Zulu(DateTimeOffset.UtcNow.AddSeconds(-5)) });
        Command(new JsonObject { ["project"] = "0123456789", ["action"] = "pause" });
        Command(new JsonObject { ["project"] = Key });

        Assert.Equal("local_only", JsonRead.Str(Result(1)["error"]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"ok":false,"data":null,"error":"expired"}"""), Result(2)));
        Assert.Equal("unknown_project", JsonRead.Str(Result(3)["error"]));
        Assert.Equal("bad_command", JsonRead.Str(Result(4)["error"]));
        Assert.Empty(Store.TakeCommands()); // no pause written
    }

    [Fact]
    public async Task Redelivery_gets_the_stored_result_without_a_second_run()
    {
        await using var stub = await Server();
        var cmd = Command(new JsonObject
        {
            ["project"] = Key,
            ["action"] = "enqueue",
            ["value"] = new JsonObject { ["title"] = "Add a dark theme", ["text"] = "Тёмная тема в настройках." },
        });
        var first = Result();
        Assert.Equal("add-a-dark-theme", JsonRead.Str(first["data"]!["id"]));

        Command((JsonObject)cmd.DeepClone());
        var second = Result(2);

        Assert.True(JsonNode.DeepEquals(first, second));
        Assert.Equal(["add-a-dark-theme"], Store.Tasks().Select(t => JsonRead.Str(t["id"])));
        var seen = (JsonObject)AiflowJson.Read(NodeFiles.FileOf("seen.json"))!;
        Assert.Equal(JsonRead.Str(cmd["id"]), JsonRead.Str(seen["results"]!.AsArray().Last()![0]));
    }

    /// <summary>A second project of the service, inside the folder of the project of the case.</summary>
    private string Nested()
    {
        var nested = Path.Combine(Root, "packages", "shared-lib");
        Directory.CreateDirectory(nested);
        Roots.Add(nested);
        return nested;
    }

    [Fact]
    public async Task Results_leave_the_machine_without_paths_and_left_out_keys()
    {
        var nested = Nested();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        await using var stub = await Server((body, _) => JsonRead.Str(body["action"]) switch
        {
            "ok" => (200, new JsonObject
            {
                ["file"] = Path.Combine(nested, "a.cs"),
                ["list"] = new JsonArray(new JsonObject { ["note"] = $"see {Root}/b.cs and {home}/c.log", ["test_command"] = "make", ["count"] = 3 }),
                ["token"] = "t",
            }),
            "refuse" => (400, new JsonObject
            {
                ["error"] = $"no folder {nested.Replace('\\', '/')}/x",
                ["fields"] = new JsonObject { ["folders"] = $"{Root} is not empty" },
            }),
            _ => throw new IOException($"cannot open '{Path.Combine(home, "x.json")}'"),
        });

        foreach (var action in new[] { "ok", "refuse", "throw" })
        {
            Command(new JsonObject { ["project"] = Key, ["action"] = action });
        }

        var sep = Path.DirectorySeparatorChar;
        Assert.True(JsonNode.DeepEquals(new JsonObject
        {
            ["ok"] = true,
            ["data"] = new JsonObject
            {
                ["file"] = $"<project>{sep}a.cs",
                ["list"] = new JsonArray(new JsonObject { ["note"] = "see <project>/b.cs and ~/c.log", ["count"] = 3 }),
            },
            ["error"] = null,
        }, Result(1)), Result(1).ToJsonString());
        Assert.True(JsonNode.DeepEquals(new JsonObject
        {
            ["ok"] = false,
            ["data"] = new JsonObject { ["error"] = "no folder <project>/x", ["fields"] = new JsonObject { ["folders"] = "<project> is not empty" } },
            ["error"] = "no folder <project>/x",
        }, Result(2)), Result(2).ToJsonString());
        Assert.Equal($"cannot open '~{sep}x.json'", JsonRead.Str(Result(3)["error"]));
    }

    [Fact]
    public async Task A_stored_result_is_cleaned_when_it_is_sent_again()
    {
        var nested = Nested();
        Directory.CreateDirectory(NodeFiles.Dir());
        AiflowJson.Write(NodeFiles.FileOf("seen.json"), new JsonObject
        {
            ["results"] = new JsonArray(new JsonArray("c1", new JsonObject
            {
                ["ok"] = true,
                ["data"] = new JsonObject { ["path"] = nested + "/a", ["root"] = Root },
                ["error"] = null,
            })),
        });
        await using var stub = await Server((_, _) => throw new InvalidOperationException("the command ran again"));

        Command(new JsonObject { ["id"] = "c1", ["project"] = Key, ["action"] = "pause" });

        Assert.Equal("""{"path":"<project>/a"}""", Result()["data"]!.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    [Fact]
    public void Corrupt_seen_starts_empty_with_one_log_line()
    {
        Directory.CreateDirectory(NodeFiles.Dir());
        File.WriteAllText(NodeFiles.FileOf("seen.json"), "{not json");

        var c = Client(start: false);

        Assert.Empty(c.Seen);
        var line = Assert.Single(Logged);
        Assert.StartsWith("node: seen.json испорчен, начинаю с пустого: ", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Seen_keeps_the_last_thousand_results_in_order()
    {
        var c = Client(start: false);
        for (var i = 0; i < NodeClient.SeenMax + 5; i++)
        {
            c.Remember($"c{i}", new JsonObject { ["ok"] = true });
        }

        Assert.Equal(NodeClient.SeenMax, c.Seen.Count);
        var results = ((JsonObject)AiflowJson.Read(NodeFiles.FileOf("seen.json"))!)["results"]!.AsArray();
        Assert.Equal(NodeClient.SeenMax, results.Count);
        Assert.Equal(("c5", $"c{NodeClient.SeenMax + 4}"), (JsonRead.Str(results[0]![0]), JsonRead.Str(results[^1]![0])));
    }
}

/// <summary>A running client without <c>node.json</c> waits silently, picks the join up without a restart, and stops
/// connecting after a leave.</summary>
public sealed class NodeClientJoinTests : NodeClientCase
{
    [Fact]
    public async Task Running_client_picks_up_a_join_and_a_leave()
    {
        await using var stub = await NodeServerStub.StartAsync();
        stub.EnrollStatus = "approved";
        Client();
        Thread.Sleep(300);
        Assert.Empty(stub.Requests); // never joined: no request

        Join(stub);

        var state = Wait(() => stub.States.FirstOrDefault() as JsonObject);
        Assert.Equal([Key], state["projects"]!.AsArray().Select(p => JsonRead.Str(p!["key"])));

        // node leave: both loops go idle (a long poll of 1 s may still end, then a check every 2 s at most).
        Assert.Equal(0, NodeCli.Leave(quiet: true));
        Thread.Sleep(3000);
        var count = stub.Requests.Count();
        Thread.Sleep(2500);
        Assert.Equal(count, stub.Requests.Count());
    }

    [Fact]
    public async Task Failing_log_does_not_end_the_threads()
    {
        await using var stub = await NodeServerStub.StartAsync();
        stub.EnrollStatus = "approved";
        Join(stub);
        var nodeFile = NodeFiles.FileOf("node.json");
        var node = (JsonObject)AiflowJson.Read(nodeFile)!;
        node["origin"] = "http://127.0.0.1:1";
        AiflowJson.Write(nodeFile, node);
        LogFails = true;
        Client();

        // both loops fail to connect and the log write throws
        Wait(() => Logged.Count >= 2 ? Logged : null);

        node["origin"] = stub.Origin;
        AiflowJson.Write(nodeFile, node);

        Wait(() => stub.States.FirstOrDefault());
        Wait(() => stub.Requests.FirstOrDefault(r => r.Path.StartsWith("/node/v1/commands", StringComparison.Ordinal)));
    }
}
