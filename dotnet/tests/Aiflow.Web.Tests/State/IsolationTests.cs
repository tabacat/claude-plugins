using System.Net;
using Aiflow.Server.Tests.Nodes;

namespace Aiflow.Server.Tests.State;

public sealed class IsolationTests : IDisposable
{
    private readonly NodeTestHost _host = new();
    private readonly TestNode _a = new("node-a");
    private readonly TestNode _b = new("node-b");

    public void Dispose()
    {
        _a.Dispose();
        _b.Dispose();
        _host.Dispose();
    }

    private async Task<Dictionary<string, string>> TitlesAsync(HttpClient user)
    {
        var state = (await NodeTestHost.UserGetAsync(user, "/api/state")).Json;
        return state.GetProperty("projects").EnumerateArray()
            .ToDictionary(p => p.GetProperty("key").GetString()!, p => p.GetProperty("title").GetString()!);
    }

    [Fact]
    public async Task Same_project_key_on_two_nodes_stays_separate()
    {
        var tokenA = await _host.ApprovedTokenAsync(_a);
        var tokenB = await _host.ApprovedTokenAsync(_b);
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PutStateAsync(tokenA, new { seq = 5, projects = new[] { new { key = "proj", title = "A" } } })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PutStateAsync(tokenB, new { seq = 1, projects = new[] { new { key = "proj", title = "B" } } })).Status);
        var user = await _host.UserAsync();

        Assert.Equal(
            new Dictionary<string, string> { [_a.NodeId + "/proj"] = "A", [_b.NodeId + "/proj"] = "B" },
            await TitlesAsync(user));

        await _host.PutStateAsync(tokenB, new { seq = 100, projects = new[] { new { key = "proj", title = "B2" } } });
        var titles = await TitlesAsync(user);
        Assert.Equal("A", titles[_a.NodeId + "/proj"]);
        Assert.Equal("B2", titles[_b.NodeId + "/proj"]);
    }

    [Fact]
    public async Task Projects_of_a_revoked_node_leave_the_state()
    {
        await _host.NodeWithProjectsAsync(_a, "proj");
        await _host.NodeWithProjectsAsync(_b, "proj");
        var user = await _host.UserAsync();

        Assert.True(await _host.WithRegistryAsync(r => r.RevokeAsync(_a.NodeId, "user:test")));

        Assert.Equal([_b.NodeId + "/proj"], (await TitlesAsync(user)).Keys);
    }
}
