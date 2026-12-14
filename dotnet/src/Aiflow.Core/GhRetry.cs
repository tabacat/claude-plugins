using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>
/// Retries of gh after network failures of GitHub (<c>GH_NET_SAFE</c>, <c>GH_NET_ANY</c>, <c>GH_RETRY_DELAYS</c>,
/// <c>gh_is_read</c>, <c>gh_with_retry</c> of <c>aiflow_core.py</c>): one network failure must not send a task to
/// "needs a human".
/// </summary>
public static partial class GhRetry
{
    /// <summary><c>GH_RETRY_DELAYS</c>: seconds before the 2nd, 3rd and 4th attempt.</summary>
    public static readonly IReadOnlyList<int> Delays = [3, 10, 30];

    /// <summary><c>GH_NET_SAFE</c>: a network failure before the request was sent; a retry is always safe.</summary>
    [GeneratedRegex("TLS handshake timeout|dial tcp|no such host|connection refused|could not resolve|network is unreachable",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex NetSafe();

    /// <summary><c>GH_NET_ANY</c>: a failure after sending; the request may have arrived, so only reads are retried.</summary>
    [GeneratedRegex(@"i/o timeout|connection reset|unexpected EOF|\bEOF\b|context deadline exceeded|timeout awaiting|HTTP 50[0234]|HTTP 429|was submitted too quickly|secondary rate limit",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex NetAny();

    /// <summary><c>gh_is_read</c>: the gh command only reads (an <c>api</c> GET or query, <c>pr view</c>, <c>run list</c>…).</summary>
    public static bool IsRead(IReadOnlyList<string> args)
    {
        if (args.Count > 0 && args[0] == "api")
        {
            var i = IndexOf(args, "--method");
            if (i < 0)
            {
                i = IndexOf(args, "-X");
            }

            if (i >= 0)
            {
                return i + 1 < args.Count && args[i + 1].ToUpperInvariant() == "GET";
            }

            return !args.Any(x => x.StartsWith("query=", StringComparison.Ordinal)
                && (x.TrimStart().StartsWith("query=mutation", StringComparison.Ordinal)
                    || x.Split('{', 2)[0].Contains("mutation", StringComparison.Ordinal)));
        }

        if (args.Count < 2)
        {
            return false;
        }

        return (args[0], args[1]) is ("pr", "view") or ("pr", "diff") or ("pr", "checks") or ("pr", "list")
            or ("run", "view") or ("run", "list") or ("repo", "view");
    }

    /// <summary>
    /// <c>gh_with_retry</c>: runs <paramref name="call"/> again after a network failure of GitHub, waiting
    /// <see cref="Delays"/> (<paramref name="sleep"/> replaces the wait in tests). A read that hangs (an
    /// <see cref="AiflowError"/> about a timeout) is run again at once, one time; a second hang is the error.
    /// </summary>
    public static ProcessResult WithRetry(Func<ProcessResult> call, IReadOnlyList<string> args, Action<TimeSpan>? sleep = null)
    {
        var retried = false;
        var read = IsRead(args);

        ProcessResult Attempt()
        {
            try
            {
                return call();
            }
            catch (AiflowError e) when (!retried && read && TimeoutRegex().IsMatch(e.Message))
            {
                retried = true;
                return call();
            }
        }

        var p = Attempt();
        foreach (var delay in Delays)
        {
            var output = p.Stderr + p.Stdout;
            if (p.ExitCode == 0 || !(NetSafe().IsMatch(output) || (read && NetAny().IsMatch(output))))
            {
                return p;
            }

            (sleep ?? Thread.Sleep)(TimeSpan.FromSeconds(delay));
            p = Attempt();
        }

        return p;
    }

    private static int IndexOf(IReadOnlyList<string> args, string value)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == value)
            {
                return i;
            }
        }

        return -1;
    }

    [GeneratedRegex("таймаут|timeout", RegexOptions.CultureInvariant)]
    private static partial Regex TimeoutRegex();
}
