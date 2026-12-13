namespace Aiflow.Server.Options;

/// <summary>OIDC sign-in settings (Authelia). Authority, ClientId and ClientSecretFile are required at start.</summary>
public sealed class OidcOptions
{
    public const string SectionName = "Oidc";

    public string? Authority { get; set; }

    public string? ClientId { get; set; }

    /// <summary>Path to a file with the client secret (never the secret itself).</summary>
    public string? ClientSecretFile { get; set; }

    /// <summary>Comma-separated group names; a user needs at least one of them.</summary>
    public string AllowedGroups { get; set; } = "aiflow";

    /// <summary>Claim with the user's groups, in the ID token / userinfo and in the session.</summary>
    public string GroupsClaim { get; set; } = "groups";

    /// <summary>The allowed groups as a set: trimmed, empty entries dropped, ordinal comparison.</summary>
    public IReadOnlySet<string> ParseAllowedGroups() =>
        (AllowedGroups ?? string.Empty)
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Checks the settings and reads the client secret from <see cref="ClientSecretFile"/>.
    /// Throws <see cref="InvalidOperationException"/> so that the app does not start with a broken sign-in.
    /// </summary>
    public string ValidateAndReadSecret()
    {
        if (string.IsNullOrWhiteSpace(Authority)
            || !Uri.TryCreate(Authority, UriKind.Absolute, out var authority)
            || authority.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("Oidc:Authority must be set to an absolute https URI.");
        }

        if (string.IsNullOrWhiteSpace(ClientId))
        {
            throw new InvalidOperationException("Oidc:ClientId must be set.");
        }

        if (string.IsNullOrWhiteSpace(GroupsClaim))
        {
            throw new InvalidOperationException("Oidc:GroupsClaim must not be empty.");
        }

        if (ParseAllowedGroups().Count == 0)
        {
            throw new InvalidOperationException("Oidc:AllowedGroups must name at least one group.");
        }

        if (string.IsNullOrWhiteSpace(ClientSecretFile))
        {
            throw new InvalidOperationException("Oidc:ClientSecretFile must be set to a file with the client secret.");
        }

        string secret;
        try
        {
            secret = File.ReadAllText(ClientSecretFile).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidOperationException($"Oidc:ClientSecretFile '{ClientSecretFile}' cannot be read: {e.Message}", e);
        }

        if (secret.Length == 0)
        {
            throw new InvalidOperationException($"Oidc:ClientSecretFile '{ClientSecretFile}' is empty.");
        }

        return secret;
    }
}
