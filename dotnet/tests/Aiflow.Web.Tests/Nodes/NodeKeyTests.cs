using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Aiflow.Server.Nodes;

namespace Aiflow.Server.Tests.Nodes;

public sealed class NodeKeyTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "openssl");

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(FixtureDir, name));

    private static string FixtureSignature(string name) =>
        Base64Url.EncodeToString(File.ReadAllBytes(Path.Combine(FixtureDir, name)));

    [Fact]
    public void Openssl_fixture_signature_verifies_and_node_id_matches_openssl()
    {
        Assert.True(NodeKey.TryParsePublicKey(Fixture("public.pem"), out var key, out var nodeId));
        using (key)
        {
            Assert.Equal(Fixture("node_id.txt"), nodeId);
            Assert.True(NodeKey.Verify(
                key, FixtureSignature("token.sig.der"), NodeKey.PurposeToken, Fixture("origin.txt"), nodeId, Fixture("challenge.txt")));
        }
    }

    [Fact]
    public void Openssl_signature_over_another_origin_is_refused()
    {
        Assert.True(NodeKey.TryParsePublicKey(Fixture("public.pem"), out var key, out var nodeId));
        using (key)
        {
            var signature = FixtureSignature("other-origin.sig.der");
            Assert.False(NodeKey.Verify(key, signature, NodeKey.PurposeToken, Fixture("origin.txt"), nodeId, Fixture("challenge.txt")));

            // The same signature is valid for the origin it was made for: only the origin differs.
            Assert.True(NodeKey.Verify(key, signature, NodeKey.PurposeToken, "https://evil.example.com", nodeId, Fixture("challenge.txt")));
        }
    }

    [Fact]
    public void Openssl_signature_with_another_purpose_or_challenge_is_refused()
    {
        Assert.True(NodeKey.TryParsePublicKey(Fixture("public.pem"), out var key, out var nodeId));
        using (key)
        {
            var signature = FixtureSignature("token.sig.der");
            Assert.False(NodeKey.Verify(key, signature, NodeKey.PurposeEnroll, Fixture("origin.txt"), nodeId, Fixture("challenge.txt")));
            Assert.False(NodeKey.Verify(key, signature, NodeKey.PurposeToken, Fixture("origin.txt"), nodeId, NodeKey.NewSecret()));
        }
    }

    [Fact]
    public void Signature_by_another_key_is_refused()
    {
        using var other = new TestNode();
        Assert.True(NodeKey.TryParsePublicKey(Fixture("public.pem"), out var key, out var nodeId));
        using (key)
        {
            var challenge = Fixture("challenge.txt");
            var signature = other.Sign(NodeKey.PurposeToken, challenge, Fixture("origin.txt"), nodeId);
            Assert.False(NodeKey.Verify(key, signature, NodeKey.PurposeToken, Fixture("origin.txt"), nodeId, challenge));
        }
    }

    [Fact]
    public void Plugin_test_vector_verifies()
    {
        var vector = JsonDocument.Parse(File.ReadAllText(Path.Combine(ProtocolSchemas.ExamplesDir, "signature", "vector.json"))).RootElement;
        string Get(string name) => vector.GetProperty(name).GetString()!;

        Assert.True(NodeKey.TryParsePublicKey(Get("public_key"), out var key, out var nodeId));
        using (key)
        {
            Assert.Equal(Get("node_id"), nodeId);
            Assert.Equal(Get("message"), NodeKey.SigningString(Get("purpose"), Get("origin"), nodeId, Get("challenge")));
            Assert.True(NodeKey.Verify(key, Get("signature"), Get("purpose"), Get("origin"), nodeId, Get("challenge")));
        }

        Assert.True(NodeKey.TryParsePublicKey(File.ReadAllText(Path.Combine(ProtocolSchemas.ExamplesDir, "signature", "public.pem")), out var pemKey, out var pemId));
        pemKey.Dispose();
        Assert.Equal(Get("node_id"), pemId);
    }

    [Fact]
    public void Node_id_is_43_base64url_chars_of_sha256_over_spki()
    {
        using var node = new TestNode();
        Assert.Matches("^[A-Za-z0-9_-]{43}$", node.NodeId);
        Assert.True(NodeKey.TryParsePublicKey(node.Pem, out var key, out var nodeId));
        key.Dispose();
        Assert.Equal(node.NodeId, nodeId);
    }

    public static TheoryData<string> BadKeys()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rsa = RSA.Create(2048);
        var p256Public = p256.ExportSubjectPublicKeyInfoPem();
        return
        [
            p384.ExportSubjectPublicKeyInfoPem(),
            p256.ExportPkcs8PrivateKeyPem(),
            p256.ExportECPrivateKeyPem(),
            rsa.ExportSubjectPublicKeyInfoPem(),
            p256Public.Replace("PUBLIC KEY", "CERTIFICATE"),
            p256Public + "\n" + p256Public,
            "garbage text",
            "-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----\n",
            string.Empty,
        ];
    }

    [Theory]
    [MemberData(nameof(BadKeys))]
    public void Other_curves_private_keys_and_garbage_are_refused(string pem)
    {
        Assert.False(NodeKey.TryParsePublicKey(pem, out _, out _));
    }

    [Fact]
    public void Token_hash_is_lowercase_hex_sha256()
    {
        var hash = NodeKey.HashToken("abc");
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash);
    }
}
