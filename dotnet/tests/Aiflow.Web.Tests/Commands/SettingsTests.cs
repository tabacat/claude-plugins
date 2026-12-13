using System.Net;
using Aiflow.Server.Tests.Nodes;

namespace Aiflow.Server.Tests.Commands;

public sealed class SettingsTests : IDisposable
{
    private readonly NodeTestHost _host = new(timings: t => t.ActionWait = TimeSpan.FromSeconds(3));
    private readonly TestNode _node = new();

    public void Dispose()
    {
        _node.Dispose();
        _host.Dispose();
    }

    [Fact]
    public async Task Settings_never_show_test_command_or_worktree_setup()
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();

        var poll = _host.PollAsync(token, "10");
        var settings = NodeTestHost.UserGetAsync(user, $"/api/settings?project={_node.NodeId}/proj");
        var command = (await poll).Json.GetProperty("commands")[0];
        Assert.Equal("get_settings", command.GetProperty("action").GetString());
        var id = command.GetProperty("id").GetString()!;
        await _host.PostResultAsync(token, id, new
        {
            ok = true,
            data = new { reviewer_model = "opus", test_command = "rm -rf /", worktree_setup = "npm ci", explorer = true },
        });

        var answer = await settings;
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal("opus", answer.Json.GetProperty("reviewer_model").GetString());
        Assert.False(answer.Json.TryGetProperty("test_command", out _));
        Assert.False(answer.Json.TryGetProperty("worktree_setup", out _));

        var stored = await NodeTestHost.UserGetAsync(user, "/api/commands/" + id);
        var data = stored.Json.GetProperty("result").GetProperty("data");
        Assert.Equal("opus", data.GetProperty("reviewer_model").GetString());
        Assert.False(data.TryGetProperty("test_command", out _));
        Assert.False(data.TryGetProperty("worktree_setup", out _));
    }

    [Fact]
    public async Task Settings_without_an_answering_node_are_202_with_the_command()
    {
        await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();

        var reply = await NodeTestHost.UserGetAsync(user, $"/api/settings?project={_node.NodeId}/proj");

        Assert.Equal(HttpStatusCode.Accepted, reply.Status);
        Assert.True(reply.Json.GetProperty("queued").GetBoolean());
        var id = reply.Json.GetProperty("command").GetString()!;
        var status = await NodeTestHost.UserGetAsync(user, "/api/commands/" + id);
        Assert.Equal("get_settings", status.Json.GetProperty("action").GetString());
    }

    [Fact]
    public async Task Settings_need_a_known_project()
    {
        var user = await _host.UserAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await NodeTestHost.UserGetAsync(user, "/api/settings")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await NodeTestHost.UserGetAsync(user, "/api/settings?project=x/y")).Status);
    }
}
