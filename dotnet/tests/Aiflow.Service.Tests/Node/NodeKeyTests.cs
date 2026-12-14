using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Nodes;
using Aiflow.Service.Node;
using Aiflow.Testing;

namespace Aiflow.Service.Tests.Node;

/// <summary>The key of the node and its signatures, as the server checks them.</summary>
public sealed class NodeKeyTests : ServiceCase
{
    private static ECDsa PublicKey()
    {
        var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(NodeIdentity.PublicDer(), out _);
        return key;
    }

    [Fact]
    public void New_key_signs_what_the_server_verifies()
    {
        Assert.Null(NodeIdentity.KeyId());

        NodeIdentity.NewKey();

        var nid = NodeIdentity.KeyId()!;
        Assert.Matches("^[A-Za-z0-9_-]{43}$", nid);
        var signature = NodeIdentity.Sign(NodeKey.SigningString(NodeKey.PurposeToken, "https://hub.example", nid, "c1"));
        using var key = PublicKey();
        Assert.True(NodeKey.Verify(key, signature, NodeKey.PurposeToken, "https://hub.example", nid, "c1"));
        Assert.False(NodeKey.Verify(key, signature, NodeKey.PurposeEnroll, "https://hub.example", nid, "c1"));
        Assert.False(NodeKey.Verify(key, signature, NodeKey.PurposeToken, "https://other.example", nid, "c1"));
    }

    [Fact]
    public void Public_pem_der_and_node_id_belong_together()
    {
        NodeIdentity.NewKey();

        var pem = NodeIdentity.PublicPem();
        Assert.StartsWith("-----BEGIN PUBLIC KEY-----\n", pem, StringComparison.Ordinal);
        Assert.EndsWith("-----END PUBLIC KEY-----\n", pem, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', pem);
        Assert.True(NodeKey.TryParsePublicKey(pem, out var key, out var nodeId));
        key.Dispose();
        Assert.Equal(NodeIdentity.KeyId(), nodeId);
        Assert.Equal(NodeKey.ComputeNodeId(NodeIdentity.PublicDer()), nodeId);
        Assert.StartsWith("-----BEGIN PRIVATE KEY-----\n", File.ReadAllText(NodeFiles.KeyPath()), StringComparison.Ordinal);
    }

    [Fact]
    public void New_key_replaces_the_old_one()
    {
        NodeIdentity.NewKey();
        var first = NodeIdentity.KeyId();

        NodeIdentity.NewKey();

        Assert.NotEqual(first, NodeIdentity.KeyId());
        Assert.False(File.Exists(Path.Combine(NodeFiles.Dir(), ".key.pem.tmp")));
    }

    [Fact]
    public void Signing_vector_of_the_protocol_goes_through_the_client_helpers()
    {
        var dir = Path.Combine(RepoPaths.Root, "plugins", "aiflow", "protocol", "examples", "signature");
        var vector = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "vector.json")))!;
        string Get(string name) => Py.Str(vector[name]);

        Assert.True(NodeKey.TryParsePublicKey(Get("public_key"), out var key, out _));
        key.Dispose();
        var der = Convert.FromBase64String(string.Concat(Get("public_key").Split('\n').Where(l => !l.StartsWith("-----", StringComparison.Ordinal))));
        Assert.Equal(Get("node_id"), NodeKey.ComputeNodeId(der));
        Assert.Equal(Get("message"), NodeKey.SigningString(Get("purpose"), Get("origin"), Get("node_id"), Get("challenge")));
    }

    [Fact]
    public void Fingerprint_is_the_start_of_the_node_id_in_groups_of_four()
    {
        Assert.Equal("abcd efgh ijkl mnop qrst", NodeIdentity.Fingerprint("abcdefghijklmnopqrstuvwxyz"));
        Assert.Equal("abcd ef", NodeIdentity.Fingerprint("abcdef"));
    }

    [Fact]
    public void Only_the_owner_can_read_the_key()
    {
        NodeIdentity.NewKey();
        var path = NodeFiles.KeyPath();

        if (OperatingSystem.IsWindows())
        {
            var security = new FileInfo(path).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
            var rule = Assert.Single(rules);
            Assert.Equal(WindowsIdentity.GetCurrent().User, rule.IdentityReference);
            Assert.False(rule.IsInherited);
        }
        else
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    [Fact]
    public void Broken_key_is_an_aiflow_error()
    {
        Directory.CreateDirectory(NodeFiles.Dir());
        File.WriteAllText(NodeFiles.KeyPath(), "not a key\n");

        var e = Assert.Throws<AiflowError>(() => NodeIdentity.Sign("x"));
        Assert.StartsWith("key.pem: ", e.Message, StringComparison.Ordinal);
    }
}
