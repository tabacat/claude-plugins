using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>
/// Which opencode aiflow runs and how (<c>desktop_opencode</c>, <c>opencode_exe</c>, <c>opencode_major</c>,
/// <c>opencode_private</c> of <c>aiflow_core.py</c>).
/// </summary>
public static partial class Opencode
{
    private static readonly ConcurrentDictionary<string, string> Versions = new();

    private static readonly ConcurrentDictionary<string, bool> Variants = new();

    /// <summary>
    /// <c>desktop_opencode</c>: the CLI that OpenCode Desktop installs next to itself (Windows only); the app keeps it
    /// up to date.
    /// </summary>
    public static string? Desktop()
    {
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(local))
        {
            return null;
        }

        var p = Path.Combine(local, "Programs", "@opencode-aidesktop", "resources", "opencode-cli.exe");
        return File.Exists(p) ? p : null;
    }

    /// <summary>
    /// <c>opencode_exe</c>: the path of <c>opencode</c> in <c>~/.aiflow/config.json</c>, else the CLI of OpenCode
    /// Desktop, else <c>opencode</c> on PATH. Desktop goes before PATH: an old opencode on PATH fails on the session
    /// database that a newer Desktop migrated. <paramref name="which"/> replaces <see cref="ProcessRunner.Which"/>.
    /// </summary>
    public static string? Exe(Func<string, string?>? which = null)
    {
        which ??= ProcessRunner.Which;
        var config = AiflowJson.Read(Path.Combine(AiflowPaths.Home(), "config.json")) as JsonObject;
        var chosen = JsonRead.Str(JsonRead.Or(config?["opencode"], string.Empty)).Trim();
        if (chosen.Length > 0)
        {
            return File.Exists(chosen) ? chosen : which(chosen);
        }

        return Desktop() ?? which("opencode");
    }

    /// <summary>
    /// <c>opencode_major</c>: the major version of opencode (<c>opencode --version</c>: "1.19.5" or "opencode v2.2.0");
    /// 0 when it cannot be told. Cached per program and its file time, so an update in place (1 → 2) is asked again; a
    /// version that cannot be told is not cached. <paramref name="run"/> replaces the call.
    /// </summary>
    public static int Major(string exe, RunProcess? run = null) =>
        Version(exe, run) is { } version
            && int.TryParse(version.AsSpan(0, version.IndexOf('.')), NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            ? major
            : 0;

    /// <summary>The full version ("1.19.5"), null when it cannot be told; cached as <see cref="Major"/> says.</summary>
    public static string? Version(string exe, RunProcess? run = null)
    {
        var key = VariantKey(exe);
        if (Versions.TryGetValue(key, out var known))
        {
            return known;
        }

        var version = ReadVersion(exe, run);
        if (version is not null)
        {
            Versions[key] = version;
        }

        return version;
    }

    private static string? ReadVersion(string exe, RunProcess? run)
    {
        try
        {
            var p = (run ?? StartDirect)([exe, "--version"], null, 30, null);
            var m = VersionRegex().Match(p.Stdout);
            return m.Success ? m.Value : null;
        }
        catch (Exception x) when (x is FileNotFoundException or RunTimeoutException or AiflowError or IOException
            or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// <c>opencode_private</c>: the flags with which opencode 2 runs its own server. By default it goes through a
    /// shared background service that does not see the reviewer's <c>OPENCODE_CONFIG</c>.
    /// </summary>
    public static IReadOnlyList<string> Private(string exe, RunProcess? run = null) =>
        Major(exe, run) >= 2 ? ["--standalone"] : [];

    /// <summary>
    /// Whether <c>opencode run</c> of this program takes <c>--variant</c> (the reasoning variant of the model, the
    /// effort of the reviewer row): its help names the flag. False when it cannot be told: an effort flag the CLI does
    /// not take would fail the run. Cached per program and its file time, so an update in place is asked again; the
    /// detector's probe also stores its answer here (<see cref="RememberVariant"/>). <paramref name="run"/> replaces the call.
    /// </summary>
    public static bool TakesVariant(string exe, RunProcess? run = null) => Variants.GetOrAdd(VariantKey(exe), _ =>
    {
        try
        {
            var p = (run ?? StartDirect)([exe, "run", "--help"], null, 30, null);
            return HelpNamesVariant(p.Stdout + "\n" + p.Stderr);
        }
        catch (Exception x) when (x is FileNotFoundException or RunTimeoutException or AiflowError or IOException
            or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    });

    /// <summary>Stores what a fresh probe found out about <c>--variant</c>, so the reviewer and the panel agree.</summary>
    public static void RememberVariant(string exe, bool takes) => Variants[VariantKey(exe)] = takes;

    // the program and the time of its file: a new version in the same place is another key
    private static string VariantKey(string exe)
    {
        try
        {
            return File.Exists(exe) ? $"{exe}|{File.GetLastWriteTimeUtc(exe).Ticks}" : exe;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return exe;
        }
    }

    /// <summary>The help text of <c>opencode run</c> names the <c>--variant</c> flag.</summary>
    public static bool HelpNamesVariant(string help) => VariantRegex().IsMatch(help);

    /// <summary>Forgets the cached versions and flags (<c>_OPENCODE_MAJOR.clear()</c> of the tests).</summary>
    public static void ForgetMajors()
    {
        Versions.Clear();
        Variants.Clear();
    }

    private static ProcessResult StartDirect(IReadOnlyList<string> cmd, string? cwd, int timeoutSeconds,
        IReadOnlyDictionary<string, string>? env) => ProcessRunner.Start(cmd, cwd, timeoutSeconds, env);

    [GeneratedRegex(@"[0-9]+\.[0-9][0-9A-Za-z.+-]*", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"(?<![\w-])--variant\b", RegexOptions.CultureInvariant)]
    private static partial Regex VariantRegex();
}
