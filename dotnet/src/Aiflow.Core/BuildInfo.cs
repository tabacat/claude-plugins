using System.Reflection;

namespace Aiflow.Core;

/// <summary>
/// The version of the app: <c>MAJOR.MINOR.PATCH</c> (SemVer). <c>MAJOR.MINOR</c> is <c>AppVersionPrefix</c> of
/// <c>Directory.Build.props</c>, <c>PATCH</c> the commits since the prefix changed (CI); a local build is <c>0.0.0-dev</c>.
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

    /// <summary>A version with a pre-release part (<c>-dev</c>) or the zero version is a development build.</summary>
    public static bool IsDevVersion(string version) => version.Contains('-', StringComparison.Ordinal) || Numeric(version) == "0.0.0";
}
