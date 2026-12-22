using System.Buffers.Text;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aiflow.Server.Auth;
using Aiflow.Server.Commands;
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

/// <summary>
/// The cookies of a client by name. A <see cref="CookieContainer"/> drops a cookie whose end date is in the past of the
/// real clock, and the hub writes the end date by the clock of the test.
/// </summary>
public sealed class CookiesByName : DelegatingHandler
{
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (_cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));
        }

        var response = await base.SendAsync(request, cancellationToken);
        foreach (var line in response.Headers.TryGetValues("Set-Cookie", out var set) ? set : [])
        {
            var pair = line.Split(';')[0].Split('=', 2);
            if (pair[1].Length > 0)
            {
                _cookies[pair[0]] = pair[1];
            }
            else
            {
                _cookies.Remove(pair[0]);
            }
        }

        return response;
    }
}

/// <summary>The app with <c>PublicOrigin</c> set and a manual clock; helpers for the node protocol.</summary>
public sealed class NodeTestHost : IDisposable
{
    public const string Origin = "https://aiflow.example.com";

    private readonly AiflowFactory _factory = new();

    public NodeTestHost(
        string? publicOrigin = Origin, Action<CommandTimings>? timings = null, Action<IWebHostBuilder>? configure = null)
    {
        timings?.Invoke(Timings);
        App = _factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Aiflow:PublicOrigin", publicOrigin ?? string.Empty);
            configure?.Invoke(b);
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton<TimeProvider>(Time);
                s.AddSingleton(Timings);
            });
        });
        Client = App.CreateClient();
        Client.DefaultRequestHeaders.Add(NodeProtocol.VersionHeader, "1");
    }

    public ManualTime Time { get; } = new();

    public CommandTimings Timings { get; } = new();

    public WebApplicationFactory<HubEntry> App { get; }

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

    /// <summary>A node request with the bearer token.</summary>
    public Task<Reply> NodeSendAsync(HttpMethod method, string path, string token, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, NodeProtocol.PathPrefix + path) { Content = content };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return SendAsync(request);
    }

    public Task<Reply> PutStateAsync(string token, object snapshot) =>
        NodeSendAsync(HttpMethod.Put, "/state", token, JsonContent.Create(snapshot));

    /// <summary><c>PUT /state</c> with raw bytes, optionally gzip-compressed with <c>Content-Encoding: gzip</c>.</summary>
    public Task<Reply> PutStateRawAsync(string token, byte[] body, bool gzip = false, string? encoding = null)
    {
        if (gzip)
        {
            using var output = new MemoryStream();
            using (var zip = new GZipStream(output, CompressionLevel.Fastest))
            {
                zip.Write(body);
            }

            body = output.ToArray();
            encoding ??= "gzip";
        }

        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        if (encoding is not null)
        {
            content.Headers.ContentEncoding.Add(encoding);
        }

        return NodeSendAsync(HttpMethod.Put, "/state", token, content);
    }

    public Task<Reply> PollAsync(string token, string? wait = "0") =>
        NodeSendAsync(HttpMethod.Get, "/commands" + (wait is null ? string.Empty : "?wait=" + wait), token);

    public Task<Reply> PostResultAsync(string token, string commandId, object result) =>
        NodeSendAsync(HttpMethod.Post, $"/commands/{commandId}/result", token, JsonContent.Create(result));

    /// <summary>An approved node with a token and a snapshot (<c>seq</c> 1) of the given projects.</summary>
    public async Task<string> NodeWithProjectsAsync(TestNode node, params string[] keys)
    {
        var token = await ApprovedTokenAsync(node);
        var reply = await PutStateAsync(token, new { seq = 1, projects = keys.Select(k => new { key = k, title = k }) });
        Assert.Equal(HttpStatusCode.NoContent, reply.Status);
        return token;
    }

    /// <summary>A client on <c>https://localhost</c> (the cookies are Secure) that does not follow redirects.</summary>
    public HttpClient HttpsClient() => App.CreateDefaultClient(new Uri("https://localhost"), new CookiesByName());

    /// <summary>A signed-in user of the allowed group, with the antiforgery header set on every request.</summary>
    public async Task<HttpClient> UserAsync(string user = "alice", bool antiforgery = true)
    {
        var client = HttpsClient();
        (await client.GetAsync($"/test/signin?user={Uri.EscapeDataString(user)}&groups=aiflow")).EnsureSuccessStatusCode();
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        if (antiforgery)
        {
            client.DefaultRequestHeaders.Add(AuthSetup.AntiforgeryHeader, session.GetProperty("token").GetString());
        }

        return client;
    }

    public static async Task<Reply> UserGetAsync(HttpClient user, string path)
    {
        var response = await user.GetAsync(path);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response);
    }

    public static async Task<Reply> ActionAsync(HttpClient user, object body)
    {
        var response = await user.PostAsJsonAsync("/api/action", body);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response);
    }

    public List<AuditEntry> Audit(string action) =>
        WithDb(db => db.Audit.Where(a => a.Action == action).OrderBy(a => a.Id).ToList());
}
