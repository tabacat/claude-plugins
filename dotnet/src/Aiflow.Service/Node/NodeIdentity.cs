using System.Buffers.Text;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Aiflow.Core;
using Aiflow.Server.Nodes;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Node;

/// <summary>
/// The key of the node and its signatures (<c>new_key</c>, <c>write_key</c>, <c>_restrict</c>, <c>public_der</c>,
/// <c>public_pem</c>, <c>node_id_of</c>, <c>fingerprint</c>, <c>sign</c> of <c>aiflow_node.py</c>) with
/// <see cref="ECDsa"/> on P-256: no <c>openssl</c> and no <c>icacls</c> process. The key file is PKCS#8 PEM, as
/// <c>openssl genpkey</c> writes it; a key of the Python engine (PKCS#8 or SEC1 <c>EC PRIVATE KEY</c>) is read as is.
/// </summary>
public static class NodeIdentity
{
    /// <summary><c>new_key</c>: a new P-256 key in <c>key.pem</c>.</summary>
    public static void NewKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        WriteKey(key.ExportPkcs8PrivateKeyPem() + "\n");
    }

    /// <summary>
    /// <c>write_key</c>: the key goes to <c>.key.pem.tmp</c>, readable by the owner only from its creation (0600 on
    /// POSIX; on Windows no inherited rights, only the current user), then replaces <c>key.pem</c>.
    /// </summary>
    public static void WriteKey(string pem)
    {
        var path = NodeFiles.KeyPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = Path.Combine(Path.GetDirectoryName(path)!, ".key.pem.tmp");
        File.Delete(tmp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(tmp, options))
        {
            stream.Write(Encoding.ASCII.GetBytes(pem));
        }

        Restrict(tmp);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary><c>_restrict</c>: only the owner reads the key. A failure on Windows is logged, the key stays.</summary>
    public static void Restrict(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return;
        }

        try
        {
            var user = WindowsIdentity.GetCurrent().User!;
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(security);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            Console.Error.WriteLine("node: " + L("права на ключ не ограничены: ", "key permissions were not restricted: ")
                + NodeFiles.Cut(e.Message, 200));
        }
    }

    /// <summary><c>_key_id</c>: the node id of <c>key.pem</c>, or null when there is no key.</summary>
    public static string? KeyId() => File.Exists(NodeFiles.KeyPath()) ? NodeKey.ComputeNodeId(PublicDer()) : null;

    /// <summary><c>public_der</c>: the SPKI DER bytes of the public key.</summary>
    public static byte[] PublicDer()
    {
        using var key = Load();
        return key.ExportSubjectPublicKeyInfo();
    }

    /// <summary><c>public_pem</c>: the <c>PUBLIC KEY</c> PEM with <c>\n</c> line ends and a final <c>\n</c>.</summary>
    public static string PublicPem() => PemEncoding.WriteString("PUBLIC KEY", PublicDer()) + "\n";

    /// <summary><c>fingerprint</c>: the first 20 characters of the node id in groups of 4.</summary>
    public static string Fingerprint(string nodeId) =>
        string.Join(" ", Enumerable.Range(0, 5).Select(i => i * 4).Where(i => i < nodeId.Length)
            .Select(i => nodeId.Substring(i, Math.Min(4, nodeId.Length - i))));

    /// <summary><c>sign</c>: base64url of the DER <c>SEQUENCE{r,s}</c> ECDSA-SHA256 signature of the message.</summary>
    public static string Sign(string message)
    {
        using var key = Load();
        return Base64Url.EncodeToString(
            key.SignData(Encoding.UTF8.GetBytes(message), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    private static ECDsa Load()
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(File.ReadAllText(NodeFiles.KeyPath()));
            return key;
        }
        catch (Exception e) when (e is ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new AiflowError($"key.pem: {e.Message}");
        }
    }
}
