using System.Reflection;

namespace Aiflow.Core;

/// <summary>
/// The version of the app (SemVer): a stable release <c>MAJOR.MINOR.PATCH</c>, a pre-release of master
/// <c>MAJOR.MINOR.PATCH-&lt;n&gt;.g&lt;sha7&gt;</c> (<c>.github/scripts/app-version.sh</c>); a local build is <c>0.0.0-dev</c>.
/// </summary>
public static class BuildInfo
{
    /// <summary>The version of a build that is not released (a local or test build).</summary>
    public const string DevVersion = "0.0.0-dev";

    private static readonly Lazy<string> CurrentVersion = new(() =>
        Of(typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion));

    /// <summary>The version to show: <c>1.0.57</c>, or <c>0.0.0-dev</c> for a development build.</summary>
    public static string Current => CurrentVersion.Value;

    /// <summary>The numeric part of <see cref="Current"/> (<c>0.0.0</c> for a development build): service, panel, node.</summary>
    public static string Version => Numeric(Current);

    /// <summary>This is a development build: it never warns about versions and is never outdated.</summary>
    public static bool IsDev => IsDevVersion(Current);

    /// <summary>
    /// The version of an informational version: the build metadata after <c>+</c> is dropped; nothing is
    /// <see cref="DevVersion"/>.
    /// </summary>
    public static string Of(string? informational)
    {
        var text = (informational ?? string.Empty).Trim();
        var plus = text.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            text = text[..plus];
        }

        return text.Length > 0 ? text : DevVersion;
    }

    /// <summary>The numeric part of a version: <c>1.0.57-dev</c> → <c>1.0.57</c>.</summary>
    public static string Numeric(string version)
    {
        var cut = version.IndexOfAny(['-', '+']);
        return cut >= 0 ? version[..cut] : version;
    }

    /// <summary>
    /// The pre-release part of a version, between <c>-</c> and <c>+</c>: <c>2.3.0-12.gabc1234</c> → <c>12.gabc1234</c>;
    /// null when there is none.
    /// </summary>
    public static string? PrereleasePart(string version)
    {
        var dash = version.IndexOf('-', StringComparison.Ordinal);
        if (dash < 0)
        {
            return null;
        }

        var plus = version.IndexOf('+', dash);
        return plus >= 0 ? version[(dash + 1)..plus] : version[(dash + 1)..];
    }

    /// <summary>
    /// A development build: the zero version (<c>0.0.0</c>) or the pre-release part <c>dev</c> (<c>1.0.3-dev</c>). A
    /// released pre-release (<c>2.3.0-12.gabc1234</c>) is not.
    /// </summary>
    public static bool IsDevVersion(string version) =>
        Numeric(version) == "0.0.0" || PrereleasePart(version) is { } pre && (pre == "dev" || pre.StartsWith("dev.", StringComparison.Ordinal));

    /// <summary>A released pre-release (<c>2.3.0-12.gabc1234</c>): a pre-release part that is not a development build.</summary>
    public static bool IsPrerelease(string version) => PrereleasePart(version) is not null && !IsDevVersion(version);
}
