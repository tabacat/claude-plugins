using System.Text.RegularExpressions;

namespace Aiflow.Tools;

/// <summary>
/// Why a build failed, when it was not the code: <paramref name="Kind"/> is <c>runner</c> (a job failed without a failed
/// step) or <c>network</c> (the failed steps of every failed job ended with a network error). An empty kind with
/// <paramref name="LogMissing"/> means the jobs had failed steps and their log could not be read.
/// </summary>
public sealed record CiInfra(string Kind, string Text, IReadOnlyList<string> Jobs, bool LogMissing = false);

/// <summary>Network errors in the log of failed CI steps: GitHub itself was out of reach, not the code at fault.</summary>
public static partial class CiNetworkFailure
{
    private const int LineLimit = 200;

    /// <summary>Whether a log line is a network error.</summary>
    public static bool IsNetworkLine(string line) => NetworkRegex().IsMatch(line);

    /// <summary>
    /// The first network line of each job in the raw output of <c>gh run view --log-failed</c> (rows are
    /// <c>job TAB step TAB time message</c>); jobs without such a line are not in the result.
    /// </summary>
    public static Dictionary<string, string> Lines(string rawLog)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rawLog.Split('\n'))
        {
            var parts = row.TrimEnd('\r').Split('\t', 3);
            if (parts.Length < 3)
            {
                continue;
            }

            var message = TimeRegex().Replace(parts[2], string.Empty, 1).Trim();
            if (!found.ContainsKey(parts[0]) && IsNetworkLine(message))
            {
                found[parts[0]] = message.Length > LineLimit ? message[..LineLimit] : message;
            }
        }

        return found;
    }

    [GeneratedRegex(
        @"Failed to connect to .* port \d+|Could not resolve host|unable to access 'https?://|Connection timed out"
        + @"|Connection reset by peer|Network is unreachable|The remote end hung up unexpectedly|RPC failed"
        + @"|The requested URL returned error: 5\d\d|TLS handshake timeout|ETIMEDOUT|ECONNRESET|ECONNREFUSED|EAI_AGAIN",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NetworkRegex();

    [GeneratedRegex(@"^\d{4}-\d\d-\d\dT[\d:.]+Z ?", RegexOptions.CultureInvariant)]
    private static partial Regex TimeRegex();
}
