using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Node;
using Aiflow.Testing;

namespace Aiflow.Service.Tests.Node;

/// <summary>A server that refuses every enroll.</summary>
internal sealed class RefusingStub : NodeServerStub
{
    protected override (int Status, JsonNode? Body) Answer(string method, string path, JsonObject body, Microsoft.AspNetCore.Http.HttpRequest request) =>
        path == "/node/v1/enroll"
            ? (400, new JsonObject { ["error"] = "invalid_signature", ["message"] = "bad" })
            : base.Answer(method, path, body, request);
}

/// <summary>The enroll of a node: silent, its codes and the files it writes.</summary>
public sealed class EnrollTests : ServiceCase
{
    private static JsonObject Read(string name) => (JsonObject)AiflowJson.Read(NodeFiles.FileOf(name))!;

    private EnrollResult Enroll(string origin, string? name = "box", bool fresh = false)
    {
        var stdout = Console.Out;
        var stderr = Console.Error;
        using var output = new StringWriter();
        Console.SetOut(output);
        Console.SetError(output);
        try
        {
            return NodeCli.Enroll(origin, name, fresh, Clock);
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            Assert.Equal(string.Empty, output.ToString());
        }
    }

    [Fact]
    public async Task New_node_waits_for_approval_and_writes_its_files()
    {
        await using var stub = await NodeServerStub.StartAsync();

        var r = Enroll(stub.Origin + "/");

        Assert.Equal((0, "pending", stub.Origin), (r.Code, r.Status, r.Origin));
        Assert.Equal("нода ждёт одобрения на сервере", r.Message);
        Assert.Equal(NodeIdentity.KeyId(), r.NodeId);
        Assert.Equal(NodeIdentity.Fingerprint(r.NodeId), r.Fingerprint);
        Assert.Equal(r.NodeId, Assert.Single(stub.Nodes.Keys));
        Assert.Equal("box", stub.Nodes[r.NodeId].Name);
        var node = Read("node.json");
        Assert.Equal(["origin", "name", "node_id", "joined_at"], node.Select(p => p.Key));
        Assert.Equal((stub.Origin, "box", r.NodeId, "2026-03-01T10:00:00Z"),
            (JsonRead.Str(node["origin"]), JsonRead.Str(node["name"]), JsonRead.Str(node["node_id"]), JsonRead.Str(node["joined_at"])));
        var status = Read("status.json");
        Assert.Equal("pending", JsonRead.Str(status["status"]));
        Assert.Equal("2026-03-01T10:00:00Z", JsonRead.Str(status["last_ok_at"]));
        Assert.Null(status["last_error"]);
        Assert.Equal(["/node/v1/challenge", "/node/v1/enroll"], stub.Requests.Select(q => q.Path));
        Assert.All(stub.Requests, q => Assert.Equal("1", q.Headers["x-aiflow-protocol"]));
        var enroll = (JsonObject)JsonNode.Parse(stub.Requests.Last().Body)!;
        Assert.Equal(["public_key", "name", "plugin_version", "challenge", "signature"], enroll.Select(p => p.Key));
    }

    [Fact]
    public async Task Approved_node_keeps_its_key_seq_and_last_state()
    {
        await using var stub = await NodeServerStub.StartAsync();
        var first = Enroll(stub.Origin);
        NodeFiles.SaveStatus(new JsonObject { ["seq"] = 41, ["last_state_at"] = "2026-03-01T09:00:00Z" });
        stub.Nodes[first.NodeId].Status = "approved";

        var r = Enroll(stub.Origin);

        Assert.Equal((0, "approved", first.NodeId), (r.Code, r.Status, r.NodeId));
        Assert.Equal("нода уже одобрена на сервере", r.Message);
        var status = Read("status.json");
        Assert.Equal((41L, "2026-03-01T09:00:00Z", "approved"),
            (JsonRead.Int(status["seq"]), JsonRead.Str(status["last_state_at"]), JsonRead.Str(status["status"])));
    }

    [Fact]
    public async Task Revoked_node_gets_code_3_and_a_new_key_at_the_next_join()
    {
        await using var stub = await NodeServerStub.StartAsync();
        var first = Enroll(stub.Origin);
        stub.Nodes[first.NodeId].Status = "revoked";

        var r = Enroll(stub.Origin);

        Assert.Equal((3, "revoked", first.NodeId), (r.Code, r.Status, r.NodeId));
        Assert.Equal("сервер отозвал эту ноду; следующий join создаст новый ключ", r.Message);
        var status = Read("status.json");
        Assert.Equal("revoked", JsonRead.Str(status["status"]));
        Assert.Equal("revoked", JsonRead.Str(status["last_error"]!["message"]));

        var again = Enroll(stub.Origin);

        Assert.Equal((0, "pending"), (again.Code, again.Status));
        Assert.NotEqual(first.NodeId, again.NodeId);
    }

    [Fact]
    public async Task New_key_makes_another_node()
    {
        await using var stub = await NodeServerStub.StartAsync();
        var first = Enroll(stub.Origin);

        var r = Enroll(stub.Origin, fresh: true);

        Assert.NotEqual(first.NodeId, r.NodeId);
        Assert.Equal(2, stub.Nodes.Count);
    }

    [Fact]
    public async Task Other_refusal_is_code_2_and_writes_no_node()
    {
        await using var stub = await NodeServerStub.StartAsync(stub: new RefusingStub());

        var r = Enroll(stub.Origin);

        Assert.Equal((2, "failed"), (r.Code, r.Status));
        Assert.Equal("вход не выполнен: HTTP 400: invalid_signature bad", r.Message);
        Assert.False(File.Exists(NodeFiles.FileOf("node.json")));
    }

    [Fact]
    public void Unreachable_server_and_bad_address_are_errors()
    {
        var e = Assert.Throws<AiflowError>(() => Enroll("http://127.0.0.1:1"));
        Assert.StartsWith("сервер http://127.0.0.1:1 недоступен: ", e.Message, StringComparison.Ordinal);
        Assert.Throws<AiflowError>(() => Enroll("ftp://x"));
        Assert.False(File.Exists(NodeFiles.FileOf("node.json")));
    }

    [Fact]
    public void Default_name_is_the_host_name_on_one_line()
    {
        Assert.Equal("my box", NodeCli.DefaultName("  my \n box "));
        Assert.Equal(new string('я', 64), NodeCli.DefaultName(new string('я', 70)));
        Assert.Equal("node", NodeCli.DefaultName(" \t "));
        Assert.NotEmpty(NodeCli.DefaultName(null));
    }
}
