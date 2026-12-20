using System.Diagnostics;
using System.Net;
using Aiflow.Server.Tests.Nodes;

namespace Aiflow.Server.Tests.Commands;

public sealed class LongPollTests : IDisposable
{
    private readonly NodeTestHost _host = new();
    private readonly TestNode _node = new();

    public void Dispose()
    {
        _node.Dispose();
        _host.Dispose();
    }

    [Fact]
    public async Task Command_reaches_a_waiting_poll_at_once_and_its_result_answers_the_action()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync("alice");

        var poll = _host.PollAsync(token, "20");
        await Task.Delay(300);
        var clock = Stopwatch.StartNew();
        var action = NodeTestHost.ActionAsync(user, new
        {
            project = _node.NodeId + "/proj",
            action = "approve",
            id = "task-1",
            later = true,
        });

        var polled = await poll;
        Assert.Equal(HttpStatusCode.OK, polled.Status);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"The poll took {clock.Elapsed}.");

        var command = Assert.Single(polled.Json.GetProperty("commands").EnumerateArray());
        Assert.Equal("proj", command.GetProperty("project").GetString());
        Assert.Equal("approve", command.GetProperty("action").GetString());
        Assert.Equal("task-1", command.GetProperty("task").GetString());
        Assert.True(command.GetProperty("later").GetBoolean());
        Assert.Equal("alice", command.GetProperty("issued_by").GetString());
        Assert.Equal("2026-12-07T12:00:00Z", command.GetProperty("created_at").GetString());
        Assert.Equal("2026-12-07T12:10:00Z", command.GetProperty("expires_at").GetString());
        var id = command.GetProperty("id").GetString()!;
        Assert.True(Guid.TryParse(id, out _));

        var result = await _host.PostResultAsync(token, id, new { ok = true, data = new { ok = true, answer = 42 } });
        Assert.Equal(HttpStatusCode.NoContent, result.Status);

        var answer = await action;
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(42, answer.Json.GetProperty("answer").GetInt32());
    }

    [Fact]
    public async Task Node_error_comes_back_as_400()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();

        var poll = _host.PollAsync(token, "20");
        var action = NodeTestHost.ActionAsync(user, new { project = _node.NodeId + "/proj", action = "retry", id = "t-9" });
        var id = (await poll).Json.GetProperty("commands")[0].GetProperty("id").GetString()!;
        await _host.PostResultAsync(token, id, new { ok = false, error = "unknown task" });

        var answer = await action;
        Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
        Assert.Equal("unknown task", answer.Error);
    }

    [Fact]
    public async Task Project_settings_reach_the_node_in_value_and_its_field_errors_come_back()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();

        var poll = _host.PollAsync(token, "20");
        var action = NodeTestHost.ActionAsync(user, new
        {
            project = _node.NodeId + "/proj",
            action = "set_project_config",
            value = new { set = new { concurrency = 0 }, reset = new[] { "base_fix" } },
        });
        var command = (await poll).Json.GetProperty("commands")[0];
        var value = command.GetProperty("value");
        Assert.Equal(0, value.GetProperty("set").GetProperty("concurrency").GetInt32());
        Assert.Equal("base_fix", value.GetProperty("reset")[0].GetString());

        await _host.PostResultAsync(token, command.GetProperty("id").GetString()!, new
        {
            ok = false,
            error = "not saved",
            data = new { error = "not saved", fields = new { concurrency = "at least 1" } },
        });

        var answer = await action;
        Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
        Assert.Equal("not saved", answer.Error);
        Assert.Equal("at least 1", answer.Json.GetProperty("fields").GetProperty("concurrency").GetString());
    }

    [Fact]
    public async Task Poll_without_commands_answers_204_after_the_wait()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");

        var clock = Stopwatch.StartNew();
        var reply = await _host.PollAsync(token, "1");

        Assert.True(reply.Status == HttpStatusCode.NoContent, reply.Status + ": " + reply.Body);
        Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(900), $"The poll took {clock.Elapsed}.");
    }
}
