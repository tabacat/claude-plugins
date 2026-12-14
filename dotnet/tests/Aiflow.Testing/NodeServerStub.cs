using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aiflow.Testing;

/// <summary>One request the stub got: the method, the path and the headers (names in lower case).</summary>
public sealed record StubRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers, string Body);

/// <summary>
/// A node server of protocol v1 for the tests of the node client, on a real Kestrel at <c>127.0.0.1</c> and a free
/// port, plain HTTP or TLS with the given certificate. Challenges, enroll with a chosen status, tokens with a TTL,
/// snapshots and commands; every request is logged. Signatures are checked with <see cref="ECDsa"/> alone: the stub
/// does not use the code of the hub. Subclass or set the public fields to change the answers.
/// </summary>
public class NodeServerStub : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _challenges = new(StringComparer.Ordinal);
    private WebApplication? _app;

    /// <summary>The status a new node gets at enroll: <c>pending</c>, <c>approved</c> or <c>revoked</c>.</summary>
    public string EnrollStatus { get; set; } = "pending";

    /// <summary>The life of a token.</summary>
    public TimeSpan TokenTtl { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The nodes by id: their public key and status.</summary>
    public ConcurrentDictionary<string, StubNode> Nodes { get; } = new(StringComparer.Ordinal);

    /// <summary>The tokens issued so far.</summary>
    public int TokensIssued { get; private set; }

    /// <summary>The snapshots of <c>PUT /node/v1/state</c>, in order.</summary>
    public ConcurrentQueue<JsonNode?> States { get; } = new();

    /// <summary>The commands <c>GET /node/v1/commands</c> gives away (and removes).</summary>
    public ConcurrentQueue<JsonObject> Commands { get; } = new();

    /// <summary>The results of <c>POST /node/v1/commands/{id}/result</c>.</summary>
    public ConcurrentQueue<JsonNode?> Results { get; } = new();

    /// <summary>Every request, in order.</summary>
    public ConcurrentQueue<StubRequest> Requests { get; } = new();

    /// <summary><c>scheme://127.0.0.1:port</c>: the origin the client signs.</summary>
    public string Origin { get; private set; } = string.Empty;

    /// <summary>Starts the stub; with <paramref name="certificate"/> it speaks TLS.</summary>
    public static async Task<NodeServerStub> StartAsync(X509Certificate2? certificate = null, NodeServerStub? stub = null)
    {
        stub ??= new NodeServerStub();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, 0, l =>
        {
            if (certificate is not null)
            {
                l.UseHttps(certificate);
            }
        }));
        var app = builder.Build();
        app.Run(stub.HandleAsync);
        await app.StartAsync();
        var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
        stub.Origin = $"{(certificate is null ? "http" : "https")}://127.0.0.1:{address.Port}";
        stub._app = app;
        return stub;
    }

    /// <summary>A self-signed server certificate for <c>127.0.0.1</c> and <c>localhost</c>.</summary>
    public static X509Certificate2 SelfSignedCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        // Windows SChannel needs a key it can use: export and import as PFX
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    /// <summary>The headers of the requests to <paramref name="path"/>.</summary>
    public IEnumerable<StubRequest> RequestsTo(string path) => Requests.Where(r => r.Path == path);

    /// <summary>The answer to one request: the routes of protocol v1 the client uses.</summary>
    protected virtual (int Status, JsonNode? Body) Answer(string method, string path, JsonObject body, HttpRequest request) =>
        (method, path) switch
        {
            ("POST", "/node/v1/challenge") => Challenge(),
            ("POST", "/node/v1/enroll") => Enroll(body),
            ("POST", "/node/v1/token") => Token(body),
            ("PUT", "/node/v1/state") => State(body),
            ("GET", "/node/v1/commands") => TakeCommands(),
            ("POST", _) when path.StartsWith("/node/v1/commands/", StringComparison.Ordinal) => Result(body),
            _ => (404, new JsonObject { ["error"] = "not_found", ["message"] = path }),
        };

    /// <summary>Verifies a base64url DER signature of the signing string with the node's public key.</summary>
    protected static bool Verify(ECDsa key, string? signature, string purpose, string origin, string nodeId, string challenge)
    {
        try
        {
            var der = Base64Url.DecodeFromChars(signature ?? string.Empty);
            var message = Encoding.UTF8.GetBytes($"aiflow-node-v1\n{purpose}\n{origin}\n{nodeId}\n{challenge}");
            return key.VerifyData(message, der, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return false;
        }
    }

    private async Task HandleAsync(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        var text = await reader.ReadToEndAsync();
        Requests.Enqueue(new StubRequest(
            context.Request.Method,
            context.Request.Path.Value ?? string.Empty,
            context.Request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value.ToString()),
            text));
        JsonObject body;
        try
        {
            body = text.Length == 0 ? [] : JsonNode.Parse(text) as JsonObject ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            body = [];
        }

        var (status, answer) = Answer(context.Request.Method, context.Request.Path.Value ?? string.Empty, body, context.Request);
        context.Response.StatusCode = status;
        if (answer is not null)
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(answer.ToJsonString());
        }
    }

    private static (int, JsonNode?) Error(int status, string error) =>
        (status, new JsonObject { ["error"] = error, ["message"] = error });

    private static string Zulu(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    private (int, JsonNode?) Challenge()
    {
        var challenge = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var expires = DateTimeOffset.UtcNow.AddSeconds(60);
        _challenges[challenge] = expires;
        return (200, new JsonObject { ["challenge"] = challenge, ["expires_at"] = Zulu(expires) });
    }

    private bool TakeChallenge(string? challenge) =>
        challenge is not null && _challenges.TryRemove(challenge, out var expires) && expires > DateTimeOffset.UtcNow;

    private (int, JsonNode?) Enroll(JsonObject body)
    {
        var challenge = (string?)body["challenge"];
        if (!TakeChallenge(challenge))
        {
            return Error(400, "invalid_challenge");
        }

        var pem = (string?)body["public_key"] ?? string.Empty;
        ECDsa key;
        string nodeId;
        try
        {
            var der = Convert.FromBase64String(string.Concat(pem.Split('\n').Where(l => !l.StartsWith("-----", StringComparison.Ordinal)).Select(l => l.Trim())));
            key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(der, out _);
            nodeId = Base64Url.EncodeToString(SHA256.HashData(der));
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return Error(400, "invalid_public_key");
        }

        if (!Verify(key, (string?)body["signature"], "enroll", Origin, nodeId, challenge!))
        {
            key.Dispose();
            return Error(400, "invalid_signature");
        }

        var node = Nodes.GetOrAdd(nodeId, _ => new StubNode(key, (string?)body["name"] ?? string.Empty, EnrollStatus));
        return node.Status switch
        {
            "approved" => (409, new JsonObject { ["status"] = "approved" }),
            "revoked" => (403, new JsonObject { ["status"] = "revoked" }),
            _ => (202, new JsonObject { ["node_id"] = nodeId, ["status"] = "pending" }),
        };
    }

    private (int, JsonNode?) Token(JsonObject body)
    {
        var nodeId = (string?)body["node_id"] ?? string.Empty;
        if (!Nodes.TryGetValue(nodeId, out var node))
        {
            return Error(401, "unknown_node");
        }

        var challenge = (string?)body["challenge"];
        if (!TakeChallenge(challenge) || !Verify(node.Key, (string?)body["signature"], "token", Origin, nodeId, challenge!))
        {
            return Error(400, "invalid_signature");
        }

        if (node.Status != "approved")
        {
            return (403, new JsonObject { ["status"] = node.Status });
        }

        TokensIssued++;
        return (200, new JsonObject
        {
            ["token"] = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
            ["expires_at"] = Zulu(DateTimeOffset.UtcNow + TokenTtl),
        });
    }

    private (int, JsonNode?) State(JsonObject body)
    {
        States.Enqueue(body.DeepClone());
        return (204, null);
    }

    private (int, JsonNode?) TakeCommands()
    {
        var list = new JsonArray();
        while (Commands.TryDequeue(out var command))
        {
            list.Add(command);
        }

        return (200, new JsonObject { ["commands"] = list });
    }

    private (int, JsonNode?) Result(JsonObject body)
    {
        Results.Enqueue(body.DeepClone());
        return (204, null);
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        foreach (var node in Nodes.Values)
        {
            node.Key.Dispose();
        }

        GC.SuppressFinalize(this);
    }
}

/// <summary>A node of the stub: its public key, name and status (set <see cref="Status"/> to approve or revoke).</summary>
public sealed class StubNode(ECDsa key, string name, string status)
{
    public ECDsa Key { get; } = key;

    public string Name { get; } = name;

    public string Status { get; set; } = status;
}
