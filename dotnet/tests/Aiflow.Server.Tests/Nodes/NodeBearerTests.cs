using System.Net;
using Aiflow.Server.Nodes;
using static Aiflow.Server.Tests.Nodes.EnrollTests;

namespace Aiflow.Server.Tests.Nodes;

public sealed class NodeBearerTests : IDisposable
{
    private readonly NodeTestHost _host = new();
    private readonly TestNode _node = new();

    public void Dispose()
    {
        _node.Dispose();
        _host.Dispose();
    }

    [Fact]
    public async Task Valid_token_is_accepted()
    {
        var token = await _host.ApprovedTokenAsync(_node);

        Assert.Equal(HttpStatusCode.NoContent, (await _host.PingAsync(token)).Status);
    }

    [Fact]
    public async Task Expired_token_is_refused()
    {
        var token = await _host.ApprovedTokenAsync(_node);
        _host.Time.Advance(TimeSpan.FromHours(1));

        AssertInvalidToken(await _host.PingAsync(token));
    }

    [Fact]
    public async Task Revoking_a_node_invalidates_all_its_tokens_at_once()
    {
        var first = await _host.ApprovedTokenAsync(_node);
        var second = (await _host.TokenAsync(_node)).Json.GetProperty("token").GetString()!;

        Assert.True(await _host.WithRegistryAsync(r => r.RevokeAsync(_node.NodeId, "user:test")));

        AssertInvalidToken(await _host.PingAsync(first));
        AssertInvalidToken(await _host.PingAsync(second));
        Assert.Empty(_host.WithDb(db => db.Tokens.ToList()));
    }

    [Fact]
    public async Task Missing_unknown_or_malformed_token_is_refused()
    {
        AssertInvalidToken(await _host.PingAsync(null));
        AssertInvalidToken(await _host.PingAsync(NodeKey.NewSecret()));
        AssertInvalidToken(await _host.PingAsync("not a token"));
    }

    [Fact]
    public async Task Cookie_only_request_is_refused()
    {
        var token = await _host.ApprovedTokenAsync(_node);
        var request = new HttpRequestMessage(HttpMethod.Get, NodeProtocol.PathPrefix + "/ping");
        request.Headers.Add("Cookie", ".AspNetCore.Cookies=anything; token=" + token);

        AssertInvalidToken(await _host.SendAsync(request));
    }

    private static void AssertInvalidToken(Reply reply)
    {
        AssertError(reply, HttpStatusCode.Unauthorized, "invalid_token");
        Assert.Equal("Bearer", reply.Response.Headers.WwwAuthenticate.Single().Scheme);
    }
}
