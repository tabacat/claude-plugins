using System.Text.RegularExpressions;

namespace Aiflow.Server.Nodes;

/// <summary>
/// Request and response bodies of protocol v1. Requests are checked by <c>Validate</c>, which mirrors the
/// plugin's JSON schemas (<c>plugins/aiflow/protocol/</c>) (the schemas themselves are enforced in tests). Unknown request fields are ignored.
/// </summary>
public static partial class NodeDtos
{
    public const int MaxNameLength = 64;

    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial Regex Secret43();

    [GeneratedRegex("^[A-Za-z0-9_-]{11,96}$")]
    private static partial Regex SignatureFormat();

    [GeneratedRegex("^[0-9]+\\.[0-9]+\\.[0-9]+$")]
    private static partial Regex VersionFormat();

    /// <summary>A node id, challenge or token: base64url without padding of 32 bytes.</summary>
    public static bool IsId43(string? value) => value is not null && Secret43().IsMatch(value);

    public static bool IsSignature(string? value) => value is not null && SignatureFormat().IsMatch(value);

    public static bool IsPluginVersion(string? value) => value is not null && value.Length <= 32 && VersionFormat().IsMatch(value);

    /// <summary>Trims the name; 1–64 chars, no control characters.</summary>
    public static string? NormalizeName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxNameLength || trimmed.Any(char.IsControl))
        {
            return null;
        }

        return trimmed;
    }

    public sealed class ChallengeRequest
    {
        public string? NodeId { get; set; }

        public string? Validate() => IsId43(NodeId) ? null : "node_id must be 43 base64url characters.";
    }

    public sealed class EnrollRequest
    {
        public string? PublicKey { get; set; }

        public string? Name { get; set; }

        public string? PluginVersion { get; set; }

        public string? Challenge { get; set; }

        public string? Signature { get; set; }

        public string? Validate()
        {
            if (string.IsNullOrWhiteSpace(PublicKey))
            {
                return "public_key is required.";
            }

            if (NormalizeName(Name) is null)
            {
                return $"name must have 1–{MaxNameLength} characters without control characters.";
            }

            if (!IsPluginVersion(PluginVersion))
            {
                return "plugin_version must be MAJOR.MINOR.PATCH.";
            }

            if (!IsId43(Challenge))
            {
                return "challenge must be 43 base64url characters.";
            }

            return IsSignature(Signature) ? null : "signature must be 11–96 base64url characters.";
        }
    }

    public sealed class TokenRequest
    {
        public string? NodeId { get; set; }

        public string? Challenge { get; set; }

        public string? Signature { get; set; }

        public string? Validate()
        {
            if (!IsId43(NodeId))
            {
                return "node_id must be 43 base64url characters.";
            }

            if (!IsId43(Challenge))
            {
                return "challenge must be 43 base64url characters.";
            }

            return IsSignature(Signature) ? null : "signature must be 11–96 base64url characters.";
        }
    }

    public sealed record ChallengeResponse(string Challenge, string ExpiresAt);

    public sealed record EnrollResponse(string NodeId, string Status);

    public sealed record TokenResponse(string Token, string ExpiresAt);
}
