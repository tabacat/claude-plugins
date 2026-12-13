using System.Net;
using Aiflow.Server.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Nodes;

public sealed class CleanupTests : IDisposable
{
    private readonly NodeTestHost _host = new();

    public void Dispose() => _host.Dispose();

    private Task RunCleanupAsync() => _host.App.Services.GetRequiredService<NodeCleanupService>().RunOnceAsync();

    [Fact]
    public async Task Cleanup_removes_expired_tokens_and_old_pending_requests_only()
    {
        using var approved = new TestNode("approved");
        using var oldPending = new TestNode("old");
        using var newPending = new TestNode("new");

        await _host.ApprovedTokenAsync(approved);
        Assert.Equal(HttpStatusCode.Accepted, (await _host.EnrollAsync(oldPending)).Status);

        _host.Time.Advance(TimeSpan.FromMinutes(30));
        var liveToken = (await _host.TokenAsync(approved)).Json.GetProperty("token").GetString()!;
        Assert.Equal(HttpStatusCode.Accepted, (await _host.EnrollAsync(newPending)).Status);

        _host.Time.Advance(TimeSpan.FromMinutes(31));
        await RunCleanupAsync();

        var tokens = _host.WithDb(db => db.Tokens.ToList());
        Assert.Equal(NodeKey.HashToken(liveToken), Assert.Single(tokens).Hash);
        Assert.Equal(3, _host.WithDb(db => db.Nodes.Count()));

        _host.Time.Advance(TimeSpan.FromHours(23));
        await RunCleanupAsync();

        var nodes = _host.WithDb(db => db.Nodes.Select(n => n.Name).OrderBy(n => n).ToList());
        Assert.Equal(["approved", "new"], nodes);
        Assert.Empty(_host.WithDb(db => db.Tokens.ToList()));
        var expired = Assert.Single(_host.WithDb(db => db.Audit.Where(a => a.Action == "node.enroll_expired").ToList()));
        Assert.Equal("node:" + oldPending.NodeId, expired.Actor);
    }

    [Fact]
    public async Task Cleanup_drops_expired_challenges()
    {
        await _host.ChallengeAsync(NodeKey.NewSecret());
        var store = _host.App.Services.GetRequiredService<ChallengeStore>();
        Assert.Equal(1, store.Count);

        _host.Time.Advance(TimeSpan.FromSeconds(61));
        await RunCleanupAsync();

        Assert.Equal(0, store.Count);
    }
}
