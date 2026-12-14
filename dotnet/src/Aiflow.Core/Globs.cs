using System.Text;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>Path patterns of <c>protected_paths</c> (<c>glob_to_re</c>, <c>path_matches</c> of <c>aiflow_core.py</c>).</summary>
public static class Globs
{
    /// <summary>
    /// <c>**/</c> is any number of folders, <c>**</c> anything, <c>*</c> anything inside one folder, <c>?</c> one
    /// character but <c>/</c>. Case is ignored: on Windows and macOS <c>Migrations/</c> and <c>migrations/</c> are one
    /// folder, and the protection fails closed.
    /// </summary>
    public static Regex ToRegex(string pattern)
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*')
            {
                if (string.CompareOrdinal(pattern, i, "**/", 0, 3) == 0)
                {
                    sb.Append("(?:.*/)?");
                    i += 2;
                    continue;
                }

                if (string.CompareOrdinal(pattern, i, "**", 0, 2) == 0)
                {
                    sb.Append(".*");
                    i += 1;
                    continue;
                }

                sb.Append("[^/]*");
            }
            else if (c == '?')
            {
                sb.Append("[^/]");
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }

        return new Regex(sb.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>The path (with <c>\</c> or <c>/</c>, leading <c>./</c> dropped) matches one of the patterns.</summary>
    public static bool PathMatches(string path, IEnumerable<string> patterns)
    {
        path = path.Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        return patterns.Any(p => ToRegex(p).IsMatch(path));
    }
}
