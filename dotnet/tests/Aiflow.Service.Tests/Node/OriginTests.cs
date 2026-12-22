using System.Net.Security;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Node;
using Aiflow.Testing;

namespace Aiflow.Service.Tests.Node;

/// <summary>The server address and the HTTP and TLS rules of the node.</summary>
public sealed class OriginTests : ServiceCase
{
    [Theory]
    [InlineData("https://Hub.Example.COM", "https://hub.example.com")]
    [InlineData("  https://hub.example.com/  ", "https://hub.example.com")]
    [InlineData("https://hub.example.com:443/path?q=1", "https://hub.example.com")]
    [InlineData("https://hub.example.com:8443", "https://hub.example.com:8443")]
    [InlineData("HTTPS://hub.example.com", "https://hub.example.com")]
    [InlineData("http://localhost:8080", "http://localhost:8080")]
    [InlineData("http://127.0.0.1:80", "http://127.0.0.1")]
    [InlineData("http://[::1]:9000", "http://[::1]:9000")]
    [InlineData("https://[2001:DB8::1]", "https://[2001:db8::1]")]
    public void Origin_is_normalized(string text, string origin) => Assert.Equal(origin, NodeHttp.NormalizeOrigin(text));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("hub.example.com")]
    [InlineData("ftp://hub.example.com")]
    [InlineData("https://")]
    [InlineData("https:///path")]
    [InlineData("http://hub.example.com")]
    [InlineData("http://10.0.0.5:8080")]
    public void Bad_origin_is_refused(string? text)
    {
        var e = Assert.Throws<AiflowError>(() => NodeHttp.NormalizeOrigin(text));
        Assert.StartsWith("адрес сервера: ", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Loopback_is_localhost_and_the_loopback_addresses()
    {
        Assert.True(NodeHttp.Loopback("localhost"));
        Assert.True(NodeHttp.Loopback("127.0.0.2"));
        Assert.True(NodeHttp.Loopback("::1"));
        Assert.False(NodeHttp.Loopback("10.0.0.1"));
        Assert.False(NodeHttp.Loopback("localhost.example"));
    }

    [Fact]
    public void Error_text_names_the_status_the_error_and_the_detail()
    {
        Assert.Equal("HTTP 502", NodeHttp.ErrorText(502, null));
        Assert.Equal("HTTP 400: invalid_challenge expired", NodeHttp.ErrorText(400, Json("""{"error": "invalid_challenge", "message": "expired"}""")));
        Assert.Equal("HTTP 500:  <html>", NodeHttp.ErrorText(500, Json("""{"raw": "<html>"}""")));
        Assert.Equal("HTTP 403:", NodeHttp.ErrorText(403, Json("""{"status": "revoked"}""")));
    }

    [Fact]
    public async Task Requests_carry_the_protocol_and_the_body_as_json()
    {
        await using var stub = await NodeServerStub.StartAsync();

        var (code, data) = NodeHttp.Request("POST", stub.Origin, "/node/v1/challenge", new JsonObject { ["node_id"] = "n" });
        var (missing, raw) = NodeHttp.Request("GET", stub.Origin, "/nope", token: "t0k");

        Assert.Equal(200, code);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", JsonRead.Str(data!["challenge"]));
        Assert.Equal(404, missing);
        Assert.Equal("not_found", JsonRead.Str(raw!["error"]));
        var requests = stub.Requests.ToList();
        Assert.All(requests, r => Assert.Equal("1", r.Headers["x-aiflow-protocol"]));
        Assert.All(requests, r => Assert.StartsWith("aiflow/", r.Headers["user-agent"], StringComparison.Ordinal));
        Assert.Equal("""{"node_id": "n"}""", requests[0].Body);
        Assert.Equal("application/json", requests[0].Headers["content-type"]);
        Assert.Equal("Bearer t0k", requests[1].Headers["authorization"]);
    }

    [Fact]
    public void Unreachable_server_is_a_net_error()
    {
        Assert.Throws<NetError>(() => NodeHttp.Request("POST", "http://127.0.0.1:1", "/node/v1/challenge", new JsonObject(), timeout: 10));
    }

    [Theory]
    [InlineData("http://[::1")]
    [InlineData("hub.example")]
    public void Broken_address_of_a_hand_edited_node_file_is_a_net_error(string origin)
    {
        Assert.Throws<NetError>(() => NodeHttp.Request("GET", origin, "/node/v1/ping", timeout: 10));
    }

    [Fact]
    public void Host_name_mismatch_is_never_accepted()
    {
        using var cert = NodeServerStub.SelfSignedCertificate();
        var roots = new System.Security.Cryptography.X509Certificates.X509Certificate2Collection(cert);

        Assert.True(NodeHttp.CertificateOk(cert, SslPolicyErrors.None, []));
        Assert.True(NodeHttp.CertificateOk(cert, SslPolicyErrors.RemoteCertificateChainErrors, roots));
        Assert.False(NodeHttp.CertificateOk(cert, SslPolicyErrors.RemoteCertificateChainErrors, []));
        Assert.False(NodeHttp.CertificateOk(cert, SslPolicyErrors.RemoteCertificateNameMismatch, roots));
        Assert.False(NodeHttp.CertificateOk(cert,
            SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch, roots));
    }

    private static JsonObject Json(string json) => (JsonObject)JsonNode.Parse(json)!;
}

/// <summary>A server with a private certificate: refused without <c>SSL_CERT_FILE</c>, accepted with it.</summary>
public sealed class TlsTests : ServiceCase
{
    private readonly string? _file = Environment.GetEnvironmentVariable("SSL_CERT_FILE");
    private readonly string? _dir = Environment.GetEnvironmentVariable("SSL_CERT_DIR");

    [Fact]
    public async Task Self_signed_server_needs_its_certificate_in_ssl_cert_file()
    {
        using var cert = NodeServerStub.SelfSignedCertificate();
        await using var stub = await NodeServerStub.StartAsync(cert);
        Environment.SetEnvironmentVariable("SSL_CERT_FILE", null);
        Environment.SetEnvironmentVariable("SSL_CERT_DIR", null);
        Assert.StartsWith("https://127.0.0.1:", stub.Origin, StringComparison.Ordinal);

        Assert.Throws<NetError>(() => NodeHttp.Request("POST", stub.Origin, "/node/v1/challenge", new JsonObject()));

        var pem = Path.Combine(Project.Tmp, "root.pem");
        File.WriteAllText(pem, cert.ExportCertificatePem() + "\n");
        Environment.SetEnvironmentVariable("SSL_CERT_FILE", pem);
        Assert.Equal(200, NodeHttp.Request("POST", stub.Origin, "/node/v1/challenge", new JsonObject()).Code);

        Environment.SetEnvironmentVariable("SSL_CERT_FILE", null);
        Environment.SetEnvironmentVariable("SSL_CERT_DIR", Path.GetDirectoryName(pem));
        Assert.Equal(200, NodeHttp.Request("POST", stub.Origin, "/node/v1/challenge", new JsonObject()).Code);
    }

    public override void Dispose()
    {
        Environment.SetEnvironmentVariable("SSL_CERT_FILE", _file);
        Environment.SetEnvironmentVariable("SSL_CERT_DIR", _dir);
        base.Dispose();
    }
}
