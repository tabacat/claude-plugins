using System.Net;
using System.Text;
using System.Text.Json;
using Aiflow.Core;
using Aiflow.Server.Tests.Nodes;
using Microsoft.AspNetCore.Hosting;

namespace Aiflow.Server.Tests.State;

public sealed class SnapshotTests : IDisposable
{
    private readonly NodeTestHost _host = new(configure: b => b.UseSetting("Aiflow:Lang", "ru"));
    private readonly TestNode _node = new("box");

    public void Dispose()
    {
        _node.Dispose();
        _host.Dispose();
    }

    private (long Seq, string Json)? Stored() =>
        _host.WithDb(db => db.Snapshots.Where(s => s.NodeId == _node.NodeId).Select(s => new { s.Seq, s.Json }).FirstOrDefault()) is { } s
            ? (s.Seq, s.Json)
            : null;

    [Fact]
    public async Task Plain_and_gzip_snapshots_are_stored_as_sent()
    {
        var token = await _host.ApprovedTokenAsync(_node);

        var plain = """{"seq":1,"projects":[{"key":"p1","title":"one"}]}""";
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PutStateRawAsync(token, Encoding.UTF8.GetBytes(plain))).Status);
        Assert.Equal((1L, plain), Stored());

        var zipped = """{"seq":2,"projects":[],"plugin_version":"0.3.0"}""";
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PutStateRawAsync(token, Encoding.UTF8.GetBytes(zipped), gzip: true)).Status);
        Assert.Equal((2L, zipped), Stored());
        Assert.Equal("0.3.0", _host.WithDb(db => db.Nodes.Single(n => n.Id == _node.NodeId).PluginVersion));
    }

    [Fact]
    public async Task Old_or_equal_seq_is_ignored()
    {
        var token = await _host.ApprovedTokenAsync(_node);
        await _host.PutStateAsync(token, new { seq = 5, projects = new[] { new { key = "a" } } });
        var stored = Stored();

        Assert.Equal(HttpStatusCode.NoContent, (await _host.PutStateAsync(token, new { seq = 5, projects = new[] { new { key = "b" } } })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PutStateAsync(token, new { seq = 4, plugin_version = "0.4.0", projects = new[] { new { key = "c" } } })).Status);
        Assert.Equal(stored, Stored());
        Assert.Equal("0.4.0", _host.WithDb(db => db.Nodes.Single(n => n.Id == _node.NodeId).PluginVersion));

        await _host.PutStateAsync(token, new { seq = 6, projects = new[] { new { key = "d" } } });
        Assert.Equal(6, Stored()!.Value.Seq);
    }

    [Fact]
    public async Task Body_over_ten_megabytes_is_413_plain_and_after_decompression()
    {
        var token = await _host.ApprovedTokenAsync(_node);
        var huge = Encoding.UTF8.GetBytes($$"""{"seq":1,"projects":[],"pad":"{{new string('x', 10 * 1024 * 1024)}}"}""");

        var plain = await _host.PutStateRawAsync(token, huge);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, plain.Status);
        Assert.Equal("too_large", plain.Error);

        var zipped = await _host.PutStateRawAsync(token, huge, gzip: true);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, zipped.Status);
        Assert.Null(Stored());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"projects":[]}""")]
    [InlineData("""{"seq":-1,"projects":[]}""")]
    [InlineData("""{"seq":"1","projects":[]}""")]
    [InlineData("""{"seq":1.5,"projects":[]}""")]
    [InlineData("""{"seq":1}""")]
    [InlineData("""{"seq":1,"projects":[{"title":"no key"}]}""")]
    [InlineData("""{"seq":1,"projects":[{"key":"a/b"}]}""")]
    [InlineData("""{"seq":1,"projects":["p"]}""")]
    public async Task Invalid_snapshot_is_400(string body)
    {
        var token = await _host.ApprovedTokenAsync(_node);

        var reply = await _host.PutStateRawAsync(token, Encoding.UTF8.GetBytes(body));

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("bad_request", reply.Error);
    }

    [Fact]
    public async Task Unsupported_encoding_is_415()
    {
        var token = await _host.ApprovedTokenAsync(_node);

        var reply = await _host.PutStateRawAsync(token, Encoding.UTF8.GetBytes("""{"seq":1,"projects":[]}"""), encoding: "br");

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, reply.Status);
    }

    [Fact]
    public async Task State_lists_projects_with_node_and_keeps_offline_nodes()
    {
        var token = await _host.ApprovedTokenAsync(_node);
        await _host.PutStateAsync(token, new
        {
            seq = 1,
            lang = "de",
            plugin_version = "0.2.200",
            projects = new object[] { new { key = "p1", title = "one" }, new { key = "p2", title = "two" } },
        });
        var user = await _host.UserAsync();

        var state = (await NodeTestHost.UserGetAsync(user, "/api/state")).Json;
        Assert.Equal(
            ["version", "lang", "service", "now", "projects"],
            state.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("ru", state.GetProperty("lang").GetString());
        Assert.True(state.GetProperty("service").GetBoolean());
        // the numeric app version, also for a dev build (0.0.0-dev → 0.0.0), as in local mode
        Assert.Equal(BuildInfo.Version, state.GetProperty("version").GetString());
        Assert.Matches(@"^\d+\.\d+\.\d+$", state.GetProperty("version").GetString());
        Assert.Equal("2026-12-07T12:00:00Z", state.GetProperty("now").GetString());

        var projects = state.GetProperty("projects").EnumerateArray().ToList();
        Assert.Equal([_node.NodeId + "/p1", _node.NodeId + "/p2"], projects.Select(p => p.GetProperty("key").GetString()));
        Assert.Equal("one", projects[0].GetProperty("title").GetString());
        var node = projects[0].GetProperty("node");
        Assert.Equal(_node.NodeId, node.GetProperty("id").GetString());
        Assert.Equal("box", node.GetProperty("name").GetString());
        Assert.True(node.GetProperty("online").GetBoolean());
        Assert.Equal("2026-12-07T12:00:00Z", node.GetProperty("last_seen").GetString());
        Assert.Equal("0.2.200", node.GetProperty("plugin_version").GetString());
        Assert.Equal("2026-12-07T12:00:00Z", node.GetProperty("snapshot_at").GetString());

        _host.Time.Advance(TimeSpan.FromSeconds(91));
        state = (await NodeTestHost.UserGetAsync(user, "/api/state")).Json;
        projects = state.GetProperty("projects").EnumerateArray().ToList();
        Assert.Equal(2, projects.Count);
        Assert.False(projects[0].GetProperty("node").GetProperty("online").GetBoolean());
    }

    [Fact]
    public async Task Node_requests_update_last_seen_at_most_every_ten_seconds()
    {
        var token = await _host.ApprovedTokenAsync(_node);
        DateTime? LastSeen() => _host.WithDb(db => db.Nodes.Single(n => n.Id == _node.NodeId).LastSeenAt);
        var start = LastSeen();

        _host.Time.Advance(TimeSpan.FromSeconds(5));
        await _host.PingAsync(token);
        Assert.Equal(start, LastSeen());

        _host.Time.Advance(TimeSpan.FromSeconds(6));
        await _host.PingAsync(token);
        Assert.Equal(_host.Time.Now.UtcDateTime, LastSeen());
    }

    [Fact]
    public async Task State_without_snapshots_has_no_projects()
    {
        var user = await _host.UserAsync();

        var state = (await NodeTestHost.UserGetAsync(user, "/api/state")).Json;

        Assert.Equal(JsonValueKind.Array, state.GetProperty("projects").ValueKind);
        Assert.Equal(0, state.GetProperty("projects").GetArrayLength());
    }
}
