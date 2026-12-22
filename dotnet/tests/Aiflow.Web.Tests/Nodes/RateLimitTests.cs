using System.Net;
using Aiflow.Server.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static Aiflow.Server.Tests.Nodes.EnrollTests;

namespace Aiflow.Server.Tests.Nodes;

public sealed class RateLimitTests : IDisposable
{
    private readonly NodeTestHost _host = new(configure: b => b.ConfigureTestServices(
        s => s.AddTransient<IStartupFilter, IpOfTheHeader>()));

    public void Dispose() => _host.Dispose();

    /// <summary>A node client whose requests come from <paramref name="ip"/>.</summary>
    private HttpClient From(string ip)
    {
        var client = _host.App.CreateClient();
        client.DefaultRequestHeaders.Add(NodeProtocol.VersionHeader, "1");
        client.DefaultRequestHeaders.Add(IpOfTheHeader.Name, ip);
        return client;
    }

    private async Task<Dictionary<string, HttpStatusCode>> LastOfAsync(string path, object body, int count, params string[] ips)
    {
        var output = new Dictionary<string, HttpStatusCode>();
        foreach (var ip in ips)
        {
            using var client = From(ip);
            for (var i = 0; i < count; i++)
            {
                output[ip] = (await _host.PostAsync(path, body, client)).Status;
            }
        }

        return output;
    }

    [Theory]
    [InlineData("/challenge", NodeRateLimits.ChallengePolicy)]
    [InlineData("/enroll", NodeRateLimits.EnrollPolicy)]
    [InlineData("/token", NodeRateLimits.TokenPolicy)]
    public async Task The_limit_of_a_node_is_counted_for_each_address(string path, string policy)
    {
        using var node = new TestNode();
        object body = path == "/enroll"
            ? new { public_key = node.Pem, name = "box", plugin_version = "0.2.196", challenge = NodeKey.NewSecret(), signature = NodeKey.NewSecret() }
            : new { node_id = node.NodeId, challenge = NodeKey.NewSecret(), signature = NodeKey.NewSecret() };
        var limit = NodeRateLimits.PerNode[policy];

        // the first address is over its limit, twice; the second one is not
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LastOfAsync(path, body, limit + 2, "203.0.113.7"))["203.0.113.7"]);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await LastOfAsync(path, body, limit, "203.0.113.8"))["203.0.113.8"]);
        Assert.Equal("203.0.113.7", Assert.Single(_host.Audit("node.rate_limited")).Ip);

        // the second one has its own limit and its own audit entry
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LastOfAsync(path, body, 2, "203.0.113.8"))["203.0.113.8"]);
        Assert.Equal(["203.0.113.7", "203.0.113.8"], _host.Audit("node.rate_limited").Select(a => a.Ip));
        Assert.All(_host.Audit("node.rate_limited"), a => Assert.Equal("node:" + node.NodeId, a.Actor));
    }

    /// <summary>Takes the client address from a header of the request.</summary>
    private sealed class IpOfTheHeader : IStartupFilter
    {
        public const string Name = "X-Test-Ip";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, n) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[Name].ToString(), out var ip))
                {
                    context.Connection.RemoteIpAddress = ip;
                }

                return n(context);
            });
            next(app);
        };
    }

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
