namespace Aiflow.Server.Options;

public sealed class AiflowOptions
{
    public const string SectionName = "Aiflow";

    /// <summary>Public origin, <c>https://host</c> without path or trailing slash.</summary>
    public string? PublicOrigin { get; set; }

    /// <summary>Comma-separated IPs or CIDRs of trusted reverse proxies.</summary>
    public string? KnownProxies { get; set; }

    /// <summary>Folder with the SQLite file and the DataProtection keys.</summary>
    public string? DataDir { get; set; }

    /// <summary>
    /// Test sign-in for the end-to-end test (<c>POST /e2e/login</c>) instead of OIDC. Honoured only in the
    /// <c>E2E</c> environment; anywhere else the start fails.
    /// </summary>
    public bool TestAuth { get; set; }

    public const string DefaultLang = "en";

    /// <summary>Language of the panel, reported as <c>lang</c> by <c>GET /api/state</c>; never taken from a node.</summary>
    public string Lang { get; set; } = DefaultLang;

    /// <summary>The configured language, or the default when blank.</summary>
    public static string EffectiveLang(string? lang) => string.IsNullOrWhiteSpace(lang) ? DefaultLang : lang;

    /// <summary>Accepts <c>ru</c> and <c>en</c> (a blank value means the default).</summary>
    public static void ValidateLang(string? lang)
    {
        var effective = EffectiveLang(lang);
        if (effective is not ("ru" or "en"))
        {
            throw new InvalidOperationException($"Aiflow:Lang '{lang}' must be 'ru' or 'en'.");
        }
    }

    public static void ValidatePublicOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || origin.EndsWith('/')
            || uri.PathAndQuery != "/"
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException(
                $"Aiflow:PublicOrigin '{origin}' must be an absolute http(s) URI without path or trailing '/'.");
        }
    }
}
