using System.Net;
using Aiflow.Server.Nodes;

namespace Aiflow.Server.Tests.Nodes;

public sealed class ChallengeTests
{
    private readonly ManualTime _time = new();

    private const string NodeA = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private const string NodeB = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    [Fact]
    public void Challenge_is_single_use()
    {
        var store = new ChallengeStore(_time);
        var (challenge, expiresAt) = store.Issue(NodeA)!.Value;

        Assert.Matches("^[A-Za-z0-9_-]{43}$", challenge);
        Assert.Equal(_time.Now + TimeSpan.FromSeconds(60), expiresAt);
        Assert.True(store.TryConsume(challenge, NodeA));
        Assert.False(store.TryConsume(challenge, NodeA));
    }

    [Fact]
    public void Challenge_expires_after_60_seconds()
    {
        var store = new ChallengeStore(_time);
        var fresh = store.Issue(NodeA)!.Value.Challenge;
        var old = store.Issue(NodeA)!.Value.Challenge;

        _time.Advance(TimeSpan.FromSeconds(59));
        Assert.True(store.TryConsume(fresh, NodeA));

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(store.TryConsume(old, NodeA));
    }

    [Fact]
    public void Challenge_is_bound_to_its_node_and_burnt_by_a_wrong_use()
    {
        var store = new ChallengeStore(_time);
        var challenge = store.Issue(NodeA)!.Value.Challenge;

        Assert.False(store.TryConsume(challenge, NodeB));
        Assert.False(store.TryConsume(challenge, NodeA));
    }

    [Fact]
    public async Task Concurrent_uses_of_one_challenge_succeed_exactly_once()
    {
        var store = new ChallengeStore(_time);
        var challenge = store.Issue(NodeA)!.Value.Challenge;

        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => store.TryConsume(challenge, NodeA))));

        Assert.Single(results, r => r);
    }

    [Fact]
    public void Purge_drops_expired_challenges()
    {
        var store = new ChallengeStore(_time);
        store.Issue(NodeA);
        _time.Advance(TimeSpan.FromSeconds(30));
        store.Issue(NodeB);
        _time.Advance(TimeSpan.FromSeconds(31));

        Assert.Equal(1, store.Purge());
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task Endpoint_issues_a_challenge_for_any_node_id()
    {
        using var host = new NodeTestHost();

        var reply = await host.PostAsync("/challenge", new { node_id = NodeA });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        ProtocolSchemas.AssertValid("challenge.response", reply.Body);
        Assert.Equal("2026-12-07T12:01:00Z", reply.Json.GetProperty("expires_at").GetString());
    }

    [Theory]
    [InlineData("{\"node_id\":\"short\"}")]
    [InlineData("{\"node_id\":42}")]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task Endpoint_refuses_bad_bodies(string body)
    {
        using var host = new NodeTestHost();

        var response = await host.Client.PostAsync(
            NodeProtocol.PathPrefix + "/challenge", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        ProtocolSchemas.AssertValid("error", text);
        Assert.Contains("bad_request", text);
    }

    [Fact]
    public async Task Endpoint_refuses_bodies_over_16_kb()
    {
        using var host = new NodeTestHost();

        var reply = await host.PostAsync("/challenge", new { node_id = NodeA, padding = new string('x', 17 * 1024) });

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("bad_request", reply.Error);
    }
}
