using System.Net;
using System.Text.Json;
using Aiflow.Server.Nodes;
using Aiflow.Server.Tests.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Commands;

public sealed class AuditTests : IDisposable
{
    private readonly NodeTestHost _host = new(timings: t => t.ActionWait = TimeSpan.FromMilliseconds(100));
    private readonly TestNode _node = new();

    public void Dispose()
    {
        _node.Dispose();
        _host.Dispose();
    }

    private string Project => _node.NodeId + "/proj";

    private static JsonElement Details(Aiflow.Server.Data.AuditEntry entry) => JsonDocument.Parse(entry.Details!).RootElement;

    private Task RunCleanupAsync() => _host.App.Services.GetRequiredService<NodeCleanupService>().RunOnceAsync();

    private async Task<string> QueueAsync(HttpClient user, string action = "tick", string? task = null)
    {
        var reply = await NodeTestHost.ActionAsync(user, new { project = Project, action, id = task });
        Assert.Equal(HttpStatusCode.Accepted, reply.Status);
        return reply.Json.GetProperty("command").GetString()!;
    }

    [Fact]
    public async Task Issue_result_and_rejection_are_audited()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync("alice");

        var ok = await QueueAsync(user, "approve", "t-1");
        var failed = await QueueAsync(user, "retry", "t-2");
        await _host.PollAsync(token);
        await _host.PostResultAsync(token, ok, new { ok = true, data = new { } });
        await _host.PostResultAsync(token, failed, new { ok = false, error = "busy" });
        await NodeTestHost.ActionAsync(user, new { project = Project, action = "delete_task" });

        var issues = _host.Audit("command.issue");
        Assert.Equal(2, issues.Count);
        Assert.All(issues, e => Assert.Equal("alice", e.Actor));
        var first = Details(issues[0]);
        Assert.Equal(ok, first.GetProperty("command").GetString());
        Assert.Equal(_node.NodeId, first.GetProperty("node_id").GetString());
        Assert.Equal("proj", first.GetProperty("project").GetString());
        Assert.Equal("approve", first.GetProperty("action").GetString());
        Assert.Equal("t-1", first.GetProperty("task").GetString());

        var results = _host.Audit("command.result");
        Assert.Equal(2, results.Count);
        Assert.All(results, e => Assert.Equal("node:" + _node.NodeId, e.Actor));
        Assert.True(Details(results[0]).GetProperty("ok").GetBoolean());
        Assert.False(Details(results[1]).GetProperty("ok").GetBoolean());
        Assert.Equal("busy", Details(results[1]).GetProperty("error").GetString());

        var rejected = Assert.Single(_host.Audit("command.rejected"));
        Assert.Equal("alice", rejected.Actor);
        Assert.Equal("local_only", Details(rejected).GetProperty("reason").GetString());
        Assert.Equal("delete_task", Details(rejected).GetProperty("action").GetString());
        Assert.Equal(Project, Details(rejected).GetProperty("project").GetString());
    }

    [Fact]
    public async Task Expiry_is_audited_exactly_once_whether_on_read_or_in_cleanup()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();
        var readFirst = await QueueAsync(user);
        var cleanedUp = await QueueAsync(user);

        _host.Time.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal("expired", (await NodeTestHost.UserGetAsync(user, "/api/commands/" + readFirst)).Json.GetProperty("status").GetString());
        await RunCleanupAsync();
        await RunCleanupAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PollAsync(token)).Status);
        Assert.Equal("expired", (await NodeTestHost.UserGetAsync(user, "/api/commands/" + cleanedUp)).Json.GetProperty("status").GetString());

        var expired = _host.Audit("command.expired");
        Assert.Equal(2, expired.Count);
        Assert.All(expired, e => Assert.Equal("server", e.Actor));
        Assert.Equal(
            new[] { readFirst, cleanedUp }.Order(),
            expired.Select(e => Details(e).GetProperty("command").GetString()!).Order());
    }

    [Fact]
    public async Task Result_after_server_expiry_goes_only_to_the_audit_log()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();
        var id = await QueueAsync(user);
        await _host.PollAsync(token);

        _host.Time.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PostResultAsync(token, id, new { ok = true })).Status);

        var status = await NodeTestHost.UserGetAsync(user, "/api/commands/" + id);
        Assert.Equal("expired", status.Json.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, status.Json.GetProperty("result").ValueKind);
        var late = Assert.Single(_host.Audit("command.result"));
        Assert.True(Details(late).GetProperty("late").GetBoolean());
        Assert.Single(_host.Audit("command.expired"));
    }

    [Fact]
    public async Task Cleanup_deletes_final_commands_older_than_seven_days()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();
        var old = await QueueAsync(user);
        await _host.PollAsync(token);
        await _host.PostResultAsync(token, old, new { ok = true });

        // The 12-hour session ends with the clock jump: sign in again.
        _host.Time.Advance(TimeSpan.FromDays(6));
        var recent = await QueueAsync(await _host.UserAsync());
        _host.Time.Advance(TimeSpan.FromDays(1));
        await RunCleanupAsync();

        var left = _host.WithDb(db => db.Commands.Select(c => c.Id).ToList());
        Assert.Equal(Guid.Parse(recent), Assert.Single(left));
    }
}
