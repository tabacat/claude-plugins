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
    private static readonly ConcurrentDictionary<string, int> Majors = new();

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
        var config = PyJson.Read(Path.Combine(AiflowPaths.Home(), "config.json")) as JsonObject;
        var chosen = Py.Str(Py.Or(config?["opencode"], string.Empty)).Trim();
        if (chosen.Length > 0)
        {
            return File.Exists(chosen) ? chosen : which(chosen);
        }

        return Desktop() ?? which("opencode");
    }

    /// <summary>
    /// <c>opencode_major</c>: the major version of opencode (<c>opencode --version</c>: "1.19.5" or "opencode v2.2.0");
    /// 0 when it cannot be told. Cached per program. <paramref name="run"/> replaces the call.
    /// </summary>
    public static int Major(string exe, RunProcess? run = null) => Majors.GetOrAdd(exe, e =>
    {
        try
        {
            var p = (run ?? StartDirect)([e, "--version"], null, 30, null);
            var m = VersionRegex().Match(p.Stdout);
            return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
                ? major
                : 0;
        }
        catch (Exception x) when (x is FileNotFoundException or RunTimeoutException or AiflowError or IOException
            or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    });

    /// <summary>
    /// <c>opencode_private</c>: the flags with which opencode 2 runs its own server. By default it goes through a
    /// shared background service that does not see the reviewer's <c>OPENCODE_CONFIG</c>.
    /// </summary>
    public static IReadOnlyList<string> Private(string exe, RunProcess? run = null) =>
        Major(exe, run) >= 2 ? ["--standalone"] : [];

    /// <summary>Forgets the cached versions (<c>_OPENCODE_MAJOR.clear()</c> of the tests).</summary>
    public static void ForgetMajors() => Majors.Clear();

    private static ProcessResult StartDirect(IReadOnlyList<string> cmd, string? cwd, int timeoutSeconds,
        IReadOnlyDictionary<string, string>? env) => ProcessRunner.Start(cmd, cwd, timeoutSeconds, env);

    [GeneratedRegex(@"([0-9]+)\.[0-9]", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();
}
