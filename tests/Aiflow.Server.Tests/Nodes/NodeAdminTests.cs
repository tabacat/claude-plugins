using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aiflow.Server.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Nodes;

public sealed class NodeAdminTests : IDisposable
{
    private readonly NodeTestHost _host = new(configure: b => b.ConfigureTestServices(
        s => s.AddTransient<IStartupFilter, FixedIp>()));

    public void Dispose() => _host.Dispose();

    private static async Task<Reply> PostAsync(HttpClient user, string path, object? body = null)
    {
        var response = await user.PostAsJsonAsync(path, body ?? new { });
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response);
    }

    private async Task<string> EnrollAsync(TestNode node)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await _host.EnrollAsync(node)).Status);
        return node.NodeId;
    }

    [Fact]
    public async Task List_shows_fingerprint_online_and_orders_by_status()
    {
        using var pending = new TestNode("zeta");
        using var approved = new TestNode("alpha");
        using var revoked = new TestNode("beta");
        await EnrollAsync(pending);
        await _host.ApprovedTokenAsync(approved);
        await _host.ApprovedTokenAsync(revoked);
        Assert.True(await _host.WithRegistryAsync(r => r.RevokeAsync(revoked.NodeId, "user:test")));
        using var user = await _host.UserAsync();

        var reply = await NodeTestHost.UserGetAsync(user, "/api/nodes");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var nodes = reply.Json.GetProperty("nodes").EnumerateArray().ToList();
        Assert.Equal(
            [pending.NodeId, approved.NodeId, revoked.NodeId],
            nodes.Select(n => n.GetProperty("id").GetString()));
        Assert.Equal(["pending", "approved", "revoked"], nodes.Select(n => n.GetProperty("status").GetString()));
        Assert.Equal(NodeAdminEndpoints.Fingerprint(approved.NodeId), nodes[1].GetProperty("fingerprint").GetString());
        Assert.Equal(24, nodes[1].GetProperty("fingerprint").GetString()!.Length);
        Assert.True(nodes[1].GetProperty("online").GetBoolean());
        Assert.False(nodes[0].GetProperty("online").GetBoolean());
        Assert.Equal("0.2.196", nodes[1].GetProperty("plugin_version").GetString());

        _host.Time.Advance(TimeSpan.FromMinutes(2));
        var later = await NodeTestHost.UserGetAsync(user, "/api/nodes");
        Assert.False(later.Json.GetProperty("nodes")[1].GetProperty("online").GetBoolean());
    }

    [Fact]
    public async Task Expired_pending_request_is_not_listed_and_cannot_be_approved()
    {
        using var node = new TestNode();
        await EnrollAsync(node);
        _host.Time.Advance(TimeSpan.FromHours(25));
        using var user = await _host.UserAsync();

        var list = await NodeTestHost.UserGetAsync(user, "/api/nodes");
        var approve = await PostAsync(user, $"/api/nodes/{node.NodeId}/approve");

        Assert.Empty(list.Json.GetProperty("nodes").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, approve.Status);
    }

    [Fact]
    public async Task Approve_lets_the_node_get_a_token_and_writes_audit_with_user_and_ip()
    {
        using var node = new TestNode();
        await EnrollAsync(node);
        using var user = await _host.UserAsync("alice");

        var reply = await PostAsync(user, $"/api/nodes/{node.NodeId}/approve");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("approved", reply.Json.GetProperty("status").GetString());
        Assert.Equal("alice", reply.Json.GetProperty("approved_by").GetString());
        Assert.Equal(HttpStatusCode.OK, (await _host.TokenAsync(node)).Status);
        var entry = Assert.Single(_host.Audit("node.approve"));
        Assert.Equal("alice", entry.Actor);
        Assert.Equal("203.0.113.7", entry.Ip);
        Assert.Equal(node.NodeId, JsonDocument.Parse(entry.Details!).RootElement.GetProperty("node_id").GetString());
    }

    [Fact]
    public async Task Approve_twice_and_unknown_node()
    {
        using var node = new TestNode();
        await EnrollAsync(node);
        using var user = await _host.UserAsync();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(user, $"/api/nodes/{node.NodeId}/approve")).Status);

        var again = await PostAsync(user, $"/api/nodes/{node.NodeId}/approve");
        var unknown = await PostAsync(user, "/api/nodes/nope/approve");

        Assert.Equal(HttpStatusCode.Conflict, again.Status);
        Assert.Equal("conflict", again.Error);
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.Equal("not_found", unknown.Error);
    }

    [Fact]
    public async Task Revoke_stops_the_token_at_once_and_writes_audit()
    {
        using var node = new TestNode();
        var token = await _host.ApprovedTokenAsync(node);
        Assert.Equal(HttpStatusCode.NoContent, (await _host.PingAsync(token)).Status);
        using var user = await _host.UserAsync("alice");

        var reply = await PostAsync(user, $"/api/nodes/{node.NodeId}/revoke");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("revoked", reply.Json.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.PingAsync(token)).Status);
        var entry = Assert.Single(_host.Audit("node.revoke"));
        Assert.Equal("alice", entry.Actor);
        Assert.Equal("203.0.113.7", entry.Ip);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(user, $"/api/nodes/{node.NodeId}/revoke")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(user, "/api/nodes/nope/revoke")).Status);
    }

    [Fact]
    public async Task Pending_request_can_be_rejected()
    {
        using var node = new TestNode();
        await EnrollAsync(node);
        using var user = await _host.UserAsync();

        var reply = await PostAsync(user, $"/api/nodes/{node.NodeId}/revoke");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("revoked", reply.Json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Rename_trims_validates_and_audits()
    {
        using var node = new TestNode("old");
        await EnrollAsync(node);
        using var user = await _host.UserAsync("alice");

        var ok = await PostAsync(user, $"/api/nodes/{node.NodeId}/rename", new { name = "  new name  " });

        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Equal("new name", ok.Json.GetProperty("name").GetString());
        var entry = Assert.Single(_host.Audit("node.rename"));
        var details = JsonDocument.Parse(entry.Details!).RootElement;
        Assert.Equal("old", details.GetProperty("from").GetString());
        Assert.Equal("new name", details.GetProperty("to").GetString());
        Assert.Equal("203.0.113.7", entry.Ip);

        foreach (var bad in new object[] { new { name = "" }, new { name = "   " }, new { name = new string('x', 65) }, new { name = "a\nb" }, new { name = 5 }, new { } })
        {
            var reply = await PostAsync(user, $"/api/nodes/{node.NodeId}/rename", bad);
            Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
            Assert.Equal("bad_request", reply.Error);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(user, "/api/nodes/nope/rename", new { name = "x" })).Status);
        Assert.Single(_host.Audit("node.rename"));
    }

    [Fact]
    public async Task Post_without_antiforgery_header_is_rejected()
    {
        using var node = new TestNode();
        await EnrollAsync(node);
        using var user = await _host.UserAsync(antiforgery: false);

        var reply = await PostAsync(user, $"/api/nodes/{node.NodeId}/approve");

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Empty(_host.Audit("node.approve"));
    }

    [Fact]
    public async Task User_without_group_gets_403()
    {
        using var client = _host.App.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
        });
        (await client.GetAsync("/test/signin?user=eve&groups=other")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/nodes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/nodes/x/approve", new { })).StatusCode);
    }

    private sealed class FixedIp : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, n) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
                return n(context);
            });
            next(app);
        };
    }
}
