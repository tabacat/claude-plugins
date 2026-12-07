using System.Net;
using Aiflow.Server.Tests.Nodes;

namespace Aiflow.Server.Tests.Commands;

public sealed class IsolationTests : IDisposable
{
    private readonly NodeTestHost _host = new(timings: t => t.ActionWait = TimeSpan.FromMilliseconds(100));
    private readonly TestNode _a = new("node-a");
    private readonly TestNode _b = new("node-b");

    public void Dispose()
    {
        _a.Dispose();
        _b.Dispose();
        _host.Dispose();
    }

    [Fact]
    public async Task A_node_never_receives_or_answers_commands_of_another_node()
    {
        var tokenA = await _host.NodeWithProjectsAsync(_a, "proj");
        var tokenB = await _host.NodeWithProjectsAsync(_b, "proj");
        var user = await _host.UserAsync();

        var queued = await NodeTestHost.ActionAsync(user, new { project = _a.NodeId + "/proj", action = "tick" });
        Assert.Equal(HttpStatusCode.Accepted, queued.Status);
        var id = queued.Json.GetProperty("command").GetString()!;

        Assert.Equal(HttpStatusCode.NoContent, (await _host.PollAsync(tokenB)).Status);

        var foreign = await _host.PostResultAsync(tokenB, id, new { ok = true });
        Assert.Equal(HttpStatusCode.NotFound, foreign.Status);
        Assert.Equal("not_found", foreign.Error);

        var polled = await _host.PollAsync(tokenA);
        Assert.Equal(id, polled.Json.GetProperty("commands")[0].GetProperty("id").GetString());

        Assert.Equal(HttpStatusCode.NotFound, (await _host.PostResultAsync(tokenB, id, new { ok = true })).Status);
        var status = await NodeTestHost.UserGetAsync(user, "/api/commands/" + id);
        Assert.Equal("delivered", status.Json.GetProperty("status").GetString());
    }
}
