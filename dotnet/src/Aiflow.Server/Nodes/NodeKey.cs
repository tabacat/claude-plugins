using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Aiflow.Server.Nodes;

/// <summary>Node keys, ids and signatures (protocol v1, section 4.1).</summary>
public static class NodeKey
{
    public const string P256Oid = "1.2.840.10045.3.1.7";

    public const string PurposeEnroll = "enroll";

    public const string PurposeToken = "token";

    /// <summary>
    /// Parses a PEM <c>PUBLIC KEY</c> (SPKI) of a P-256 key. Returns the key and the node id computed over
    /// the DER bytes exactly as they appear in the PEM. Other labels (private keys), other curves and
    /// trailing data are refused.
    /// </summary>
    public static bool TryParsePublicKey(
        string? pem, [NotNullWhen(true)] out ECDsa? key, [NotNullWhen(true)] out string? nodeId)
    {
        key = null;
        nodeId = null;
        if (string.IsNullOrWhiteSpace(pem) || pem.Length > 4096)
        {
            return false;
        }

        if (!PemEncoding.TryFind(pem, out var fields)
            || pem.AsSpan()[fields.Label].ToString() != "PUBLIC KEY"
            || !string.IsNullOrWhiteSpace(pem[fields.Location.End..])
            || !string.IsNullOrWhiteSpace(pem[..fields.Location.Start]))
        {
            return false;
        }

        var der = new byte[fields.DecodedDataLength];
        if (!Convert.TryFromBase64Chars(pem.AsSpan()[fields.Base64Data], der, out var written) || written != der.Length)
        {
            return false;
        }

        var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportSubjectPublicKeyInfo(der, out var read);
            if (read != der.Length || ecdsa.ExportParameters(false).Curve.Oid.Value != P256Oid)
            {
                ecdsa.Dispose();
                return false;
            }
        }
        catch (CryptographicException)
        {
            ecdsa.Dispose();
            return false;
        }

        key = ecdsa;
        nodeId = ComputeNodeId(der);
        return true;
    }

    /// <summary>base64url without padding of SHA-256 over the SPKI DER bytes.</summary>
    public static string ComputeNodeId(ReadOnlySpan<byte> spkiDer) => Base64Url.EncodeToString(SHA256.HashData(spkiDer));

    public static string SigningString(string purpose, string origin, string nodeId, string challenge) =>
        $"aiflow-node-v1\n{purpose}\n{origin}\n{nodeId}\n{challenge}";

    /// <summary>Verifies a base64url DER <c>SEQUENCE{r,s}</c> signature over the signing string.</summary>
    public static bool Verify(
        ECDsa key, string signature, string purpose, string origin, string nodeId, string challenge)
    {
        byte[] der;
        try
        {
            der = Base64Url.DecodeFromChars(signature);
        }
        catch (FormatException)
        {
            return false;
        }

        var message = Encoding.UTF8.GetBytes(SigningString(purpose, origin, nodeId, challenge));
        try
        {
            return key.VerifyData(message, der, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>32 random bytes, base64url without padding (43 chars).</summary>
    public static string NewSecret() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    /// <summary>SHA-256 of the token, lowercase hex: the only form of a token the server stores.</summary>
    public static string HashToken(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
