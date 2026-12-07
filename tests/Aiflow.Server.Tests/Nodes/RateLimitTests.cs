using System.Net;
using Aiflow.Server.Nodes;
using static Aiflow.Server.Tests.Nodes.EnrollTests;

namespace Aiflow.Server.Tests.Nodes;

public sealed class RateLimitTests : IDisposable
{
    private readonly NodeTestHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Challenges_per_ip_are_limited()
    {
        var limit = NodeRateLimits.PerIp[NodeRateLimits.ChallengePolicy];
        for (var i = 0; i < limit; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await _host.PostAsync("/challenge", new { node_id = NodeKey.NewSecret() })).Status);
        }

        var rejected = await _host.PostAsync("/challenge", new { node_id = NodeKey.NewSecret() });
        await _host.PostAsync("/challenge", new { node_id = NodeKey.NewSecret() });

        AssertError(rejected, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.NotNull(rejected.Response.Headers.RetryAfter);
        Assert.Single(_host.WithDb(db => db.Audit.Where(a => a.Action == "node.rate_limited").ToList()));
    }

    [Fact]
    public async Task Challenges_per_node_are_limited_for_one_minute()
    {
        var nodeId = NodeKey.NewSecret();
        var limit = NodeRateLimits.PerNode[NodeRateLimits.ChallengePolicy];
        for (var i = 0; i < limit; i++)
        {
            await _host.ChallengeAsync(nodeId);
        }

        var rejected = await _host.PostAsync("/challenge", new { node_id = nodeId });
        AssertError(rejected, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.NotNull(rejected.Response.Headers.RetryAfter);

        // Another node is not affected; the node itself is free again after the window.
        await _host.ChallengeAsync(NodeKey.NewSecret());
        _host.Time.Advance(NodeRateLimits.Window);
        await _host.ChallengeAsync(nodeId);
    }

    [Fact]
    public async Task Token_requests_per_node_are_limited()
    {
        using var node = new TestNode();
        var limit = NodeRateLimits.PerNode[NodeRateLimits.TokenPolicy];
        for (var i = 0; i < limit; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await _host.TokenAsync(node, NodeKey.NewSecret())).Status);
        }

        AssertError(await _host.TokenAsync(node, NodeKey.NewSecret()), HttpStatusCode.TooManyRequests, "rate_limited");
        AssertError(await _host.TokenAsync(node, NodeKey.NewSecret()), HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.Single(_host.WithDb(db => db.Audit.Where(a => a.Action == "node.rate_limited").ToList()));
    }
}
