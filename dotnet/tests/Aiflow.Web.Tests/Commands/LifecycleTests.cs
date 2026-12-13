using System.Diagnostics;
using System.Net;
using Aiflow.Server.Tests.Nodes;

namespace Aiflow.Server.Tests.Commands;

public sealed class LifecycleTests : IDisposable
{
    private readonly NodeTestHost _host = new(timings: t =>
    {
        t.ActionWait = TimeSpan.FromMilliseconds(100);
        t.MaxPoll = TimeSpan.FromMilliseconds(300);
    });

    private readonly TestNode _node = new();

    public void Dispose()
    {
        _node.Dispose();
        _host.Dispose();
    }

    private string Project => _node.NodeId + "/proj";

    private async Task<string> QueueAsync(HttpClient user, string action = "tick")
    {
        var reply = await NodeTestHost.ActionAsync(user, new { project = Project, action });
        Assert.Equal(HttpStatusCode.Accepted, reply.Status);
        Assert.True(reply.Json.GetProperty("queued").GetBoolean());
        return reply.Json.GetProperty("command").GetString()!;
    }

    [Fact]
    public async Task Without_a_polling_node_the_action_is_queued_then_expires_and_is_never_delivered()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();
        var id = await QueueAsync(user);

        var queued = await NodeTestHost.UserGetAsync(user, "/api/commands/" + id);
        Assert.Equal(HttpStatusCode.OK, queued.Status);
        Assert.Equal("queued", queued.Json.GetProperty("status").GetString());
        Assert.Equal(Project, queued.Json.GetProperty("project").GetString());
        Assert.Equal("tick", queued.Json.GetProperty("action").GetString());
        Assert.Equal("alice", queued.Json.GetProperty("issued_by").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, queued.Json.GetProperty("result").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, queued.Json.GetProperty("delivered_at").ValueKind);

        _host.Time.Advance(TimeSpan.FromMinutes(10));

        var expired = await NodeTestHost.UserGetAsync(user, "/api/commands/" + id);
        Assert.Equal("expired", expired.Json.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PollAsync(token)).Status);
    }

    [Fact]
    public async Task Delivered_command_without_result_is_delivered_again_after_two_minutes_not_before()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();
        var id = await QueueAsync(user);

        var first = await _host.PollAsync(token);
        Assert.Equal(id, first.Json.GetProperty("commands")[0].GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PollAsync(token)).Status);

        _host.Time.Advance(TimeSpan.FromSeconds(119));
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PollAsync(token)).Status);

        _host.Time.Advance(TimeSpan.FromSeconds(1));
        var again = await _host.PollAsync(token);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(id, Assert.Single(again.Json.GetProperty("commands").EnumerateArray()).GetProperty("id").GetString());

        var status = await NodeTestHost.UserGetAsync(user, "/api/commands/" + id);
        Assert.Equal("delivered", status.Json.GetProperty("status").GetString());
        Assert.Equal("2026-12-07T12:02:00Z", status.Json.GetProperty("delivered_at").GetString());
    }

    [Fact]
    public async Task Parallel_polls_never_get_the_same_command()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();
        var ids = new HashSet<string>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await QueueAsync(user));
        }

        var polls = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => _host.PollAsync(token)));

        var delivered = polls.Where(p => p.Status == HttpStatusCode.OK)
            .SelectMany(p => p.Json.GetProperty("commands").EnumerateArray())
            .Select(c => c.GetProperty("id").GetString()!)
            .ToList();
        Assert.Equal(delivered.Count, delivered.Distinct().Count());
        Assert.True(ids.SetEquals(delivered));
    }

    [Fact]
    public async Task First_result_wins()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();
        var id = await QueueAsync(user);
        await _host.PollAsync(token);

        Assert.Equal(HttpStatusCode.NoContent, (await _host.PostResultAsync(token, id, new { ok = true, data = new { n = 1 } })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PostResultAsync(token, id, new { ok = false, error = "late" })).Status);

        var status = await NodeTestHost.UserGetAsync(user, "/api/commands/" + id);
        Assert.Equal("done", status.Json.GetProperty("status").GetString());
        var result = status.Json.GetProperty("result");
        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(1, result.GetProperty("data").GetProperty("n").GetInt32());
    }

    [Theory]
    [InlineData(false, "failed", "failed")]
    [InlineData(false, "expired", "expired")]
    [InlineData(true, null, "done")]
    public async Task Result_sets_the_final_status(bool ok, string? error, string expected)
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();
        var id = await QueueAsync(user);
        await _host.PollAsync(token);

        await _host.PostResultAsync(token, id, new { ok, error });

        var status = await NodeTestHost.UserGetAsync(user, "/api/commands/" + id);
        Assert.Equal(expected, status.Json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Result_for_an_unknown_command_is_404_and_a_bad_body_is_400()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await _host.PostResultAsync(token, Guid.NewGuid().ToString(), new { ok = true })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _host.PostResultAsync(token, "not-a-guid", new { ok = true })).Status);

        var id = await QueueAsync(user);
        var bad = await _host.PostResultAsync(token, id, new { data = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
        Assert.Equal("bad_request", bad.Error);
    }

    [Fact]
    public async Task Unknown_command_is_404_for_the_user()
    {
        var user = await _host.UserAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await NodeTestHost.UserGetAsync(user, "/api/commands/" + Guid.NewGuid())).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await NodeTestHost.UserGetAsync(user, "/api/commands/nope")).Status);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("1.5")]
    public async Task Invalid_wait_is_400(string wait)
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");

        var reply = await _host.PollAsync(token, wait);

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("bad_request", reply.Error);
    }

    [Fact]
    public async Task Wait_above_the_maximum_is_capped()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");

        var clock = Stopwatch.StartNew();
        var reply = await _host.PollAsync(token, "100");

        Assert.Equal(HttpStatusCode.NoContent, reply.Status);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"The poll took {clock.Elapsed}.");
    }
}
