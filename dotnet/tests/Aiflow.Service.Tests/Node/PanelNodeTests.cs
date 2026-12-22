using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Node;
using Aiflow.Testing;

namespace Aiflow.Service.Tests.Node;

/// <summary>The node in the panel: the join and leave actions, the settings form, the status line.</summary>
public sealed class PanelNodeTests : PanelCase
{
    public PanelNodeTests()
    {
        Seams = Seams with { NodeView = NodeCli.SettingsView };
    }

    [Fact]
    public async Task Panel_joins_and_leaves_the_server()
    {
        await using var stub = await NodeServerStub.StartAsync();

        var (status, body) = Run("node_join", new JsonObject { ["value"] = $"  {stub.Origin}  ", ["name"] = " my\n box " });

        Assert.Equal(200, status);
        Assert.Equal((true, "pending", stub.Origin), ((bool)body["ok"]!, JsonRead.Str(body["status"]), JsonRead.Str(body["origin"])));
        Assert.Equal(NodeIdentity.Fingerprint(NodeIdentity.KeyId()!), JsonRead.Str(body["fingerprint"]));
        Assert.Equal("my box", Assert.Single(stub.Nodes.Values).Name);

        var view = Run("get_settings").Body["node"]!;
        Assert.Equal((stub.Origin, "my box", "pending", JsonRead.Str(body["fingerprint"]), string.Empty),
            (JsonRead.Str(view["origin"]), JsonRead.Str(view["name"]), JsonRead.Str(view["status"]), JsonRead.Str(view["fingerprint"]), JsonRead.Str(view["error"])));
        Assert.False(Run("get_settings", origin: "remote:bob").Body.ContainsKey("node"));

        Assert.Equal(200, Run("node_leave").Status);
        Assert.False(File.Exists(NodeFiles.KeyPath()));
        Assert.False(File.Exists(NodeFiles.FileOf("node.json")));
        Assert.False(File.Exists(NodeFiles.FileOf("status.json")));
        Assert.Equal("not_joined", JsonRead.Str(Run("get_settings").Body["node"]!["status"]));
    }

    [Fact]
    public async Task Refused_join_is_a_400_with_the_message()
    {
        await using var stub = await NodeServerStub.StartAsync(stub: new RefusingStub());

        var (status, body) = Run("node_join", new JsonObject { ["value"] = stub.Origin });

        Assert.Equal(400, status);
        Assert.Equal("вход не выполнен: HTTP 400: invalid_signature bad", JsonRead.Str(body["error"]));
    }

    [Fact]
    public void Join_and_leave_are_refused_to_remote_users()
    {
        foreach (var name in (string[])["node_join", "node_leave"])
        {
            var (status, body) = Run(name, new JsonObject { ["value"] = "https://hub.example" }, "remote:bob");
            Assert.Equal((403, "local_only"), (status, JsonRead.Str(body["error"])));
        }
    }

    [Fact]
    public void Leave_without_a_node_is_fine() => Assert.Equal(200, Run("node_leave").Status);

    [Fact]
    public async Task Status_line_and_panel_info_show_a_newer_error()
    {
        Assert.Null(NodeCli.StatusLine());
        Assert.Null(NodeCli.PanelInfo());
        await using var stub = await NodeServerStub.StartAsync();
        Run("node_join", new JsonObject { ["value"] = stub.Origin, ["name"] = "box" });

        Assert.Equal($"сервер {stub.Origin}: ждёт одобрения", NodeCli.StatusLine());
        var info = NodeCli.PanelInfo()!;
        Assert.Equal(["origin", "status", "error", "text", "state", "name", "fingerprint"], info.Select(p => p.Key));
        Assert.False((bool)info["error"]!);

        Clock.Now += TimeSpan.FromMinutes(1);
        NodeFiles.RecordError("HTTP 502", Clock);

        Assert.Equal($"сервер {stub.Origin}: ждёт одобрения: ошибка — HTTP 502", NodeCli.StatusLine());
        info = NodeCli.PanelInfo()!;
        Assert.True((bool)info["error"]!);
        Assert.Equal("ждёт одобрения: ошибка — HTTP 502", JsonRead.Str(info["state"]));
        Assert.Equal("HTTP 502", JsonRead.Str(NodeCli.SettingsView()["error"]));
    }

    [Fact]
    public void Error_older_than_the_last_success_is_not_shown()
    {
        var s = new JsonObject
        {
            ["origin"] = "https://hub.example",
            ["status"] = "approved",
            ["last_ok_at"] = "2026-03-01T10:00:00Z",
            ["last_error"] = new JsonObject { ["at"] = "2026-03-01T09:00:00Z", ["message"] = "old" },
        };

        Assert.False(NodeCli.Failing(s));
        Assert.Equal("сервер https://hub.example: подключена", NodeCli.StatusLine(s));
        s["status"] = "revoked";
        s["last_error"]!["at"] = "2026-03-01T11:00:00Z";
        Assert.True(NodeCli.Failing(s));
        Assert.Equal("отозвана сервером", NodeCli.StateText(s));
    }
}

/// <summary><c>record_pass</c>: the count of the queue passes of one start of the service.</summary>
public sealed class RecordPassTests : ServiceCase
{
    private static JsonObject Passes() => (JsonObject)AiflowJson.Read(NodeFiles.FileOf("passes.json"))!;

    [Fact]
    public void Passes_are_counted_per_process_and_start()
    {
        NodeFiles.RecordPass("2026-03-01T09:00:00Z", Clock);
        Clock.Now += TimeSpan.FromSeconds(5);
        NodeFiles.RecordPass("2026-03-01T09:00:00Z", Clock);

        Assert.Equal((2L, Environment.ProcessId, "2026-03-01T10:00:05Z"),
            (JsonRead.Int(Passes()["passes"]), (int)JsonRead.Int(Passes()["pid"])!, JsonRead.Str(Passes()["last_pass_at"])));

        NodeFiles.RecordPass("2026-03-01T10:00:00Z", Clock);
        Assert.Equal(1L, JsonRead.Int(Passes()["passes"]));

        AiflowJson.Write(NodeFiles.FileOf("passes.json"),
            new JsonObject { ["passes"] = 7, ["started_at"] = "2026-03-01T10:00:00Z", ["pid"] = Environment.ProcessId + 1 });
        NodeFiles.RecordPass("2026-03-01T10:00:00Z", Clock);
        Assert.Equal(1L, JsonRead.Int(Passes()["passes"]));
        Assert.Equal(1L, JsonRead.Int(NodeCli.Status()["passes"]));
    }

    [Fact]
    public void Seq_always_grows()
    {
        var first = NodeFiles.NextSeq(Clock);
        Assert.Equal(Clock.GetUtcNow().ToUnixTimeMilliseconds(), first);
        Assert.Equal(first + 1, NodeFiles.NextSeq(Clock));
    }
}
