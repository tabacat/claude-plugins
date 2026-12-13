using System.Net;
using Aiflow.Server.Nodes;
using static Aiflow.Server.Tests.Nodes.EnrollTests;

namespace Aiflow.Server.Tests.Nodes;

public sealed class TokenTests : IDisposable
{
    private readonly NodeTestHost _host = new();
    private readonly TestNode _node = new();

    public void Dispose()
    {
        _node.Dispose();
        _host.Dispose();
    }

    [Fact]
    public async Task Unknown_node_gets_401()
    {
        AssertError(await _host.TokenAsync(_node), HttpStatusCode.Unauthorized, "unknown_node");
    }

    [Fact]
    public async Task Pending_node_gets_403_pending()
    {
        await _host.EnrollAsync(_node);

        var reply = await _host.TokenAsync(_node);

        Assert.Equal(HttpStatusCode.Forbidden, reply.Status);
        ProtocolSchemas.AssertValid("node-status.403", reply.Body);
        Assert.Equal("pending", reply.Json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Revoked_node_gets_403_revoked()
    {
        await _host.ApprovedTokenAsync(_node);
        await _host.WithRegistryAsync(r => r.RevokeAsync(_node.NodeId, "user:test"));

        var reply = await _host.TokenAsync(_node);

        Assert.Equal(HttpStatusCode.Forbidden, reply.Status);
        ProtocolSchemas.AssertValid("node-status.403", reply.Body);
        Assert.Equal("revoked", reply.Json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Approved_node_gets_a_one_hour_token_stored_only_as_its_hash()
    {
        await _host.EnrollAsync(_node);
        await _host.WithRegistryAsync(r => r.ApproveAsync(_node.NodeId, "user:test"));

        var reply = await _host.TokenAsync(_node);

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        ProtocolSchemas.AssertValid("token.response", reply.Body);
        Assert.Equal("2026-12-07T13:00:00Z", reply.Json.GetProperty("expires_at").GetString());

        var token = reply.Json.GetProperty("token").GetString()!;
        var stored = Assert.Single(_host.WithDb(db => db.Tokens.ToList()));
        Assert.Equal(NodeKey.HashToken(token), stored.Hash);
        Assert.NotEqual(token, stored.Hash);
        Assert.Equal(_host.Time.Now.UtcDateTime, _host.WithDb(db => db.Nodes.Single().LastSeenAt));
    }

    [Fact]
    public async Task Pending_status_is_not_revealed_without_a_valid_signature()
    {
        using var other = new TestNode();
        await _host.EnrollAsync(_node);
        var challenge = await _host.ChallengeAsync(_node.NodeId);

        var reply = await _host.TokenAsync(_node, challenge, other.Sign(NodeKey.PurposeToken, challenge, nodeId: _node.NodeId));

        AssertError(reply, HttpStatusCode.BadRequest, "invalid_signature");
    }

    [Fact]
    public async Task Bad_signatures_and_challenges_issue_no_token()
    {
        await _host.ApprovedTokenAsync(_node);
        var before = _host.WithDb(db => db.Tokens.Count());

        var challenge = await _host.ChallengeAsync(_node.NodeId);
        AssertError(await _host.TokenAsync(_node, challenge, _node.Sign(NodeKey.PurposeEnroll, challenge)), HttpStatusCode.BadRequest, "invalid_signature");
        AssertError(await _host.TokenAsync(_node, challenge), HttpStatusCode.BadRequest, "invalid_challenge");

        challenge = await _host.ChallengeAsync(_node.NodeId);
        _host.Time.Advance(TimeSpan.FromSeconds(61));
        AssertError(await _host.TokenAsync(_node, challenge), HttpStatusCode.BadRequest, "invalid_challenge");

        Assert.Equal(before, _host.WithDb(db => db.Tokens.Count()));
    }

    [Fact]
    public async Task Expired_pending_request_is_an_unknown_node()
    {
        await _host.EnrollAsync(_node);
        _host.Time.Advance(TimeSpan.FromHours(24));

        AssertError(await _host.TokenAsync(_node), HttpStatusCode.Unauthorized, "unknown_node");
    }
}
