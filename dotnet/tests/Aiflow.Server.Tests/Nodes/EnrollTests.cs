using System.Net;
using Aiflow.Server.Nodes;

namespace Aiflow.Server.Tests.Nodes;

public sealed class EnrollTests : IDisposable
{
    private readonly NodeTestHost _host = new();
    private readonly TestNode _node = new("build-box-1");

    public void Dispose()
    {
        _node.Dispose();
        _host.Dispose();
    }

    [Fact]
    public async Task New_key_creates_one_pending_request_and_a_repeat_keeps_it()
    {
        var first = await _host.EnrollAsync(_node);
        Assert.Equal(HttpStatusCode.Accepted, first.Status);
        ProtocolSchemas.AssertValid("enroll.response", first.Body);
        Assert.Equal(_node.NodeId, first.Json.GetProperty("node_id").GetString());

        var createdAt = _host.WithDb(db => db.Nodes.Single().CreatedAt);
        _host.Time.Advance(TimeSpan.FromMinutes(5));

        var second = await _host.EnrollAsync(_node, name: "  renamed  ");
        Assert.Equal(HttpStatusCode.Accepted, second.Status);
        ProtocolSchemas.AssertValid("enroll.response", second.Body);

        var nodes = _host.WithDb(db => db.Nodes.ToList());
        var node = Assert.Single(nodes);
        Assert.Equal("pending", node.Status);
        Assert.Equal("renamed", node.Name);
        Assert.Equal(createdAt, node.CreatedAt);
        Assert.Equal(_node.Pem, node.PublicKey);
        Assert.Single(_host.WithDb(db => db.Audit.Where(a => a.Action == "node.enroll").ToList()));
    }

    [Fact]
    public async Task Approved_node_gets_409_and_revoked_node_gets_403()
    {
        Assert.Equal(HttpStatusCode.Accepted, (await _host.EnrollAsync(_node)).Status);
        await _host.WithRegistryAsync(r => r.ApproveAsync(_node.NodeId, "user:test"));

        var approved = await _host.EnrollAsync(_node);
        Assert.Equal(HttpStatusCode.Conflict, approved.Status);
        ProtocolSchemas.AssertValid("node-status.409", approved.Body);

        await _host.WithRegistryAsync(r => r.RevokeAsync(_node.NodeId, "user:test"));
        var revoked = await _host.EnrollAsync(_node);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.Status);
        ProtocolSchemas.AssertValid("node-status.403", revoked.Body);
        Assert.Equal("revoked", revoked.Json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Challenge_issued_for_another_node_is_refused()
    {
        using var other = new TestNode();
        var challenge = await _host.ChallengeAsync(other.NodeId);

        var reply = await _host.EnrollAsync(_node, challenge);

        AssertError(reply, HttpStatusCode.BadRequest, "invalid_challenge");
        Assert.Empty(_host.WithDb(db => db.Nodes.ToList()));
    }

    [Fact]
    public async Task Signatures_by_another_key_over_another_origin_or_purpose_are_refused()
    {
        using var other = new TestNode();

        var challenge = await _host.ChallengeAsync(_node.NodeId);
        var foreignKey = other.Sign(NodeKey.PurposeEnroll, challenge, nodeId: _node.NodeId);
        AssertError(await _host.EnrollAsync(_node, challenge, foreignKey), HttpStatusCode.BadRequest, "invalid_signature");

        challenge = await _host.ChallengeAsync(_node.NodeId);
        var foreignOrigin = _node.Sign(NodeKey.PurposeEnroll, challenge, "https://evil.example.com");
        AssertError(await _host.EnrollAsync(_node, challenge, foreignOrigin), HttpStatusCode.BadRequest, "invalid_signature");

        Assert.Empty(_host.WithDb(db => db.Nodes.ToList()));
        Assert.Equal(2, _host.WithDb(db => db.Audit.Count(a => a.Action == "node.auth_failed")));
    }

    [Fact]
    public async Task Signature_with_token_purpose_is_refused()
    {
        var challenge = await _host.ChallengeAsync(_node.NodeId);

        var reply = await _host.EnrollAsync(_node, challenge, _node.Sign(NodeKey.PurposeToken, challenge));

        AssertError(reply, HttpStatusCode.BadRequest, "invalid_signature");
    }

    [Fact]
    public async Task Used_and_expired_challenges_are_refused()
    {
        var challenge = await _host.ChallengeAsync(_node.NodeId);
        Assert.Equal(HttpStatusCode.Accepted, (await _host.EnrollAsync(_node, challenge)).Status);
        AssertError(await _host.EnrollAsync(_node, challenge), HttpStatusCode.BadRequest, "invalid_challenge");

        challenge = await _host.ChallengeAsync(_node.NodeId);
        _host.Time.Advance(TimeSpan.FromSeconds(61));
        AssertError(await _host.EnrollAsync(_node, challenge), HttpStatusCode.BadRequest, "invalid_challenge");
    }

    [Fact]
    public async Task Failed_signature_burns_the_challenge()
    {
        var challenge = await _host.ChallengeAsync(_node.NodeId);
        AssertError(await _host.EnrollAsync(_node, challenge, _node.Sign(NodeKey.PurposeToken, challenge)), HttpStatusCode.BadRequest, "invalid_signature");

        AssertError(await _host.EnrollAsync(_node, challenge), HttpStatusCode.BadRequest, "invalid_challenge");
    }

    [Fact]
    public async Task Twenty_pending_requests_block_a_new_one()
    {
        for (var i = 0; i < NodeRegistry.MaxPending; i++)
        {
            using var pending = new TestNode();
            await _host.WithRegistryAsync(r => r.EnrollAsync(pending.NodeId, pending.Pem, "n" + i, "0.2.196", "test"));
        }

        var reply = await _host.EnrollAsync(_node);

        AssertError(reply, HttpStatusCode.TooManyRequests, "too_many_pending");
        Assert.Equal(NodeRegistry.MaxPending, _host.WithDb(db => db.Nodes.Count()));
    }

    [Fact]
    public async Task Expired_pending_request_is_replaced_by_a_new_one()
    {
        Assert.Equal(HttpStatusCode.Accepted, (await _host.EnrollAsync(_node)).Status);
        _host.Time.Advance(TimeSpan.FromHours(25));

        Assert.Equal(HttpStatusCode.Accepted, (await _host.EnrollAsync(_node)).Status);

        var node = Assert.Single(_host.WithDb(db => db.Nodes.ToList()));
        Assert.Equal(_host.Time.Now.UtcDateTime, node.CreatedAt);
        Assert.Single(_host.WithDb(db => db.Audit.Where(a => a.Action == "node.enroll_expired").ToList()));
    }

    [Fact]
    public async Task Bad_public_key_and_bad_name_are_refused()
    {
        using var p384 = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP384);
        var challenge = await _host.ChallengeAsync(_node.NodeId);
        var badKey = await _host.PostAsync("/enroll", new
        {
            public_key = p384.ExportSubjectPublicKeyInfoPem(),
            name = "x",
            plugin_version = "0.2.196",
            challenge,
            signature = _node.Sign(NodeKey.PurposeEnroll, challenge),
        });
        AssertError(badKey, HttpStatusCode.BadRequest, "invalid_public_key");

        AssertError(await _host.EnrollAsync(_node, name: "bad\u0001name"), HttpStatusCode.BadRequest, "bad_request");
        AssertError(await _host.EnrollAsync(_node, name: new string('n', 65)), HttpStatusCode.BadRequest, "bad_request");
    }

    [Fact]
    public async Task Server_without_public_origin_answers_503()
    {
        using var host = new NodeTestHost(publicOrigin: null);

        var reply = await host.PostAsync("/challenge", new { node_id = _node.NodeId });

        AssertError(reply, HttpStatusCode.ServiceUnavailable, "not_configured");
    }

    internal static void AssertError(Reply reply, HttpStatusCode status, string error)
    {
        Assert.Equal(status, reply.Status);
        ProtocolSchemas.AssertValid("error", reply.Body);
        Assert.Equal(error, reply.Error);
    }
}
