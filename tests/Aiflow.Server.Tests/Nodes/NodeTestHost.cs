using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aiflow.Server.Data;
using Aiflow.Server.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Nodes;

/// <summary>A clock the tests move by hand.</summary>
public sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>A node with a fresh P-256 key, signing like the plugin does.</summary>
public sealed class TestNode : IDisposable
{
    public TestNode(string name = "test-node")
    {
        Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Pem = Key.ExportSubjectPublicKeyInfoPem() + "\n";
        NodeId = NodeKey.ComputeNodeId(Key.ExportSubjectPublicKeyInfo());
        Name = name;
    }

    public ECDsa Key { get; }

    public string Pem { get; }

    public string NodeId { get; }

    public string Name { get; }

    public string Sign(string purpose, string challenge, string origin = NodeTestHost.Origin, string? nodeId = null) =>
        Base64Url.EncodeToString(Key.SignData(
            Encoding.UTF8.GetBytes(NodeKey.SigningString(purpose, origin, nodeId ?? NodeId, challenge)),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence));

    public void Dispose() => Key.Dispose();
}

public sealed record Reply(HttpStatusCode Status, string Body, HttpResponseMessage Response)
{
    public JsonElement Json => JsonDocument.Parse(Body).RootElement;

    public string? Error => Json.TryGetProperty("error", out var e) ? e.GetString() : null;
}

/// <summary>The app with <c>PublicOrigin</c> set and a manual clock; helpers for the node protocol.</summary>
public sealed class NodeTestHost : IDisposable
{
    public const string Origin = "https://aiflow.example.com";

    private readonly AiflowFactory _factory = new();

    public NodeTestHost(string? publicOrigin = Origin)
    {
        App = _factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Aiflow:PublicOrigin", publicOrigin ?? string.Empty);
            b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(Time));
        });
        Client = App.CreateClient();
        Client.DefaultRequestHeaders.Add(NodeProtocol.VersionHeader, "1");
    }

    public ManualTime Time { get; } = new();

    public WebApplicationFactory<Program> App { get; }

    public HttpClient Client { get; }

    public void Dispose()
    {
        Client.Dispose();
        _factory.Dispose();
    }

    public async Task<Reply> PostAsync(string path, object body, HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsJsonAsync(NodeProtocol.PathPrefix + path, body);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response);
    }

    public async Task<Reply> SendAsync(HttpRequestMessage request)
    {
        var response = await Client.SendAsync(request);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response);
    }

    public async Task<string> ChallengeAsync(string nodeId)
    {
        var reply = await PostAsync("/challenge", new { node_id = nodeId });
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        ProtocolSchemas.AssertValid("challenge.response", reply.Body);
        return reply.Json.GetProperty("challenge").GetString()!;
    }

    public async Task<Reply> EnrollAsync(TestNode node, string? challenge = null, string? signature = null, string? name = null)
    {
        challenge ??= await ChallengeAsync(node.NodeId);
        return await PostAsync("/enroll", new
        {
            public_key = node.Pem,
            name = name ?? node.Name,
            plugin_version = "0.2.196",
            challenge,
            signature = signature ?? node.Sign(NodeKey.PurposeEnroll, challenge),
        });
    }

    public async Task<Reply> TokenAsync(TestNode node, string? challenge = null, string? signature = null)
    {
        challenge ??= await ChallengeAsync(node.NodeId);
        return await PostAsync("/token", new
        {
            node_id = node.NodeId,
            challenge,
            signature = signature ?? node.Sign(NodeKey.PurposeToken, challenge),
        });
    }

    /// <summary>Enrolls and approves the node, then returns a fresh token.</summary>
    public async Task<string> ApprovedTokenAsync(TestNode node)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await EnrollAsync(node)).Status);
        Assert.True(await WithRegistryAsync(r => r.ApproveAsync(node.NodeId, "user:test")));
        var reply = await TokenAsync(node);
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        return reply.Json.GetProperty("token").GetString()!;
    }

    public async Task<T> WithRegistryAsync<T>(Func<NodeRegistry, Task<T>> action)
    {
        await using var scope = App.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<NodeRegistry>());
    }

    public T WithDb<T>(Func<AiflowDbContext, T> action)
    {
        using var scope = App.Services.CreateScope();
        return action(scope.ServiceProvider.GetRequiredService<AiflowDbContext>());
    }

    public Task<Reply> PingAsync(string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, NodeProtocol.PathPrefix + "/ping");
        if (token is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        return SendAsync(request);
    }
}
