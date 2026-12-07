namespace Aiflow.Server.Options;

/// <summary>OIDC settings. Only bound in S1; sign-in is implemented later.</summary>
public sealed class OidcOptions
{
    public const string SectionName = "Oidc";

    public string? Authority { get; set; }

    public string? ClientId { get; set; }

    /// <summary>Path to a file with the client secret (never the secret itself).</summary>
    public string? ClientSecretFile { get; set; }

    /// <summary>Comma-separated group names.</summary>
    public string AllowedGroups { get; set; } = "aiflow";
}
