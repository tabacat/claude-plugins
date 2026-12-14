using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary>The newest plugin version (<c>latest_commit</c>, <c>update_plugin</c> of <c>aiflow_tools.py</c>).</summary>
public static partial class PluginUpdate
{
    /// <summary>
    /// <c>latest_commit</c>: the full SHA of the head of a GitHub repository (<c>git ls-remote</c>, no sign-in).
    /// Throws <see cref="AiflowError"/> when it fails. <paramref name="run"/> and <paramref name="need"/> replace
    /// <see cref="ProcessRunner.Default"/> and <see cref="ProcessRunner.Need"/>.
    /// </summary>
    public static string LatestCommit(string repo, RunProcess? run = null, Func<string, string>? need = null)
    {
        var env = GhAccount.CurrentEnvironment();
        env["GIT_TERMINAL_PROMPT"] = "0";
        var p = (run ?? ProcessRunner.Default)([(need ?? ProcessRunner.Need)("git"), "ls-remote", $"https://github.com/{repo}.git", "HEAD"],
            null, 60, env);
        var m = LsRemoteRegex().Match(p.Stdout.Trim());
        if (p.ExitCode != 0 || !m.Success)
        {
            var text = Claude.Head(Claude.Or(p.Stderr, p.Stdout).Trim(), 300);
            throw new AiflowError(text.Length > 0 ? text : $"git ls-remote: exit {p.ExitCode}");
        }

        return m.Groups[1].Value;
    }

    /// <summary>
    /// <c>update_plugin</c>: installs the newest plugin version with the two commands of <c>tools/release-local.py</c>.
    /// Returns the output of claude (last 1500 characters); throws <see cref="AiflowError"/> with it when a command fails.
    /// </summary>
    public static string UpdatePlugin(string marketplace, string plugin = "aiflow", RunProcess? run = null,
        Func<string, string>? need = null)
    {
        var exe = (need ?? ProcessRunner.Need)("claude");
        run ??= ProcessRunner.Default;
        var output = new List<string>();
        foreach (string[] args in (string[][])[["plugin", "marketplace", "update", marketplace], ["plugin", "update", $"{plugin}@{marketplace}"]])
        {
            var p = run([exe, .. args], null, 180, ClaudeEnv.Env());
            output.Add((p.Stdout + p.Stderr).Trim());
            if (p.ExitCode != 0)
            {
                var text = Tail(string.Join("\n", output.Where(x => x.Length > 0)), 1500);
                throw new AiflowError(text.Length > 0 ? text : $"claude {string.Join(' ', args)}: exit {p.ExitCode}");
            }
        }

        return Tail(string.Join("\n", output.Where(x => x.Length > 0)), 1500);
    }

    private static string Tail(string s, int n) => s.Length <= n ? s : s[^n..];

    [GeneratedRegex(@"^([0-9a-f]{40})\s+HEAD", RegexOptions.CultureInvariant)]
    private static partial Regex LsRemoteRegex();
}
