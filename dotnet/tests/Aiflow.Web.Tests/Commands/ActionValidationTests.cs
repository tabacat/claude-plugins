using System.Net;
using System.Net.Http.Json;
using Aiflow.Server.Tests.Nodes;

namespace Aiflow.Server.Tests.Commands;

public sealed class ActionValidationTests : IDisposable
{
    private readonly NodeTestHost _host = new(timings: t => t.ActionWait = TimeSpan.FromMilliseconds(100));
    private readonly TestNode _node = new();

    public void Dispose()
    {
        _node.Dispose();
        _host.Dispose();
    }

    private string Project => _node.NodeId + "/proj";

    private int CommandCount => _host.WithDb(db => db.Commands.Count());

    [Theory]
    [InlineData("delete_task")]
    [InlineData("set_test_command")]
    [InlineData("TICK")]
    [InlineData("open_session")]
    [InlineData("rerun_ci")]
    public async Task Action_outside_the_remote_list_is_local_only(string action)
    {
        var token = await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();

        var reply = await NodeTestHost.ActionAsync(user, new { project = Project, action });

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("local_only", reply.Error);
        Assert.Equal(0, CommandCount);
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PollAsync(token)).Status);
    }

    [Fact]
    public async Task Unknown_node_or_project_is_404_unknown_project()
    {
        await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();

        foreach (var project in new[] { _node.NodeId + "/other", "unknown-node/proj", "proj", _node.NodeId + "/" })
        {
            var reply = await NodeTestHost.ActionAsync(user, new { project, action = "tick" });
            Assert.Equal(HttpStatusCode.NotFound, reply.Status);
            Assert.Equal("unknown_project", reply.Error);
        }

        Assert.Equal(0, CommandCount);
    }

    [Fact]
    public async Task Project_of_a_revoked_node_is_unknown()
    {
        await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();
        Assert.True(await _host.WithRegistryAsync(r => r.RevokeAsync(_node.NodeId, "user:test")));

        var reply = await NodeTestHost.ActionAsync(user, new { project = Project, action = "tick" });

        Assert.Equal(HttpStatusCode.NotFound, reply.Status);
        Assert.Equal("unknown_project", reply.Error);
    }

    [Fact]
    public async Task Missing_antiforgery_header_is_rejected()
    {
        await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync(antiforgery: false);

        var reply = await NodeTestHost.ActionAsync(user, new { project = Project, action = "tick" });

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("antiforgery", reply.Error);
        Assert.Equal(0, CommandCount);
    }

    [Fact]
    public async Task Enqueue_needs_title_and_text()
    {
        await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();

        var missing = await NodeTestHost.ActionAsync(user, new { project = Project, action = "enqueue", value = new { title = "t", text = " " } });
        Assert.Equal(HttpStatusCode.BadRequest, missing.Status);
        Assert.Equal("bad_request", missing.Error);
        Assert.Equal(0, CommandCount);

        var valid = await NodeTestHost.ActionAsync(user, new { project = Project, action = "enqueue", value = new { title = "t", text = "do it" } });
        Assert.Equal(HttpStatusCode.Accepted, valid.Status);
        Assert.Equal(1, CommandCount);
    }

    [Fact]
    public async Task Bad_bodies_are_rejected()
    {
        await _host.NodeWithProjectsAsync(_node, "proj");
        var user = await _host.UserAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await NodeTestHost.ActionAsync(user, new { project = Project })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await NodeTestHost.ActionAsync(user, new { action = "tick" })).Status);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await NodeTestHost.ActionAsync(user, new { project = Project, action = "tick", later = "yes" })).Status);

        var big = await user.PostAsJsonAsync("/api/action", new { project = Project, action = "tick", value = new string('x', 70 * 1024) });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        Assert.Equal(0, CommandCount);
    }

    [Fact]
    public async Task Remote_endpoints_need_a_user_session()
    {
        var anonymous = _host.App.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
        });

        foreach (var path in new[] { "/api/state", "/api/commands/" + Guid.NewGuid(), "/api/settings?project=x/y" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        }
    }
}
