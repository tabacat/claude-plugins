using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary>
/// What failed in a CI build (<c>failed_tests</c>, <c>failed_excerpt</c>, <c>unittest_name</c> and their regexes of
/// <c>aiflow_tools.py</c>).
/// </summary>
public static partial class FailedTests
{
    /// <summary><c>UNITTEST_BLOCK_ROWS</c>: rows of one failed unittest block in the excerpt (header and traceback).</summary>
    public const int UnittestBlockRows = 40;

    /// <summary>
    /// <c>FAILED_LOG_RE</c>: rows of a build log that show a failure. Case-sensitive: "Passed! - Failed: 0" is not one.
    /// </summary>
    [GeneratedRegex(@"\[FAIL\]|\bFAIL\b|\bFAILED\b|Failed!|^\s*Failed \S|Error Message|[Ee]xception|[Aa]ssert|##\[error\]|✗|✕|\b[Ee]rror\b",
        RegexOptions.CultureInvariant)]
    public static partial Regex FailedLogRegex();

    /// <summary><c>UNITTEST_FAILED_RE</c>: "ERROR: test_x (pkg.mod.Class.test_x)", before Python 3.11 "FAIL: test_x (pkg.mod.Class)".</summary>
    [GeneratedRegex(@"^(?:ERROR|FAIL): (\w+) \(([\w.]+)\)", RegexOptions.CultureInvariant)]
    public static partial Regex UnittestFailedRegex();

    /// <summary><c>UNITTEST_END_RE</c>: the end of a unittest block.</summary>
    [GeneratedRegex(@"^(?:={20,}|Ran \d+ tests? in |FAILED \(|OK\b)", RegexOptions.CultureInvariant)]
    public static partial Regex UnittestEndRegex();

    /// <summary><c>EXCEPTION_RE</c>.</summary>
    [GeneratedRegex(@"\b([A-Z]\w*(?:Exception|Error))\b\s*:", RegexOptions.CultureInvariant)]
    public static partial Regex ExceptionRegex();

    /// <summary>
    /// <c>FAILED_TEST_RES</c>: the name of a failed test of dotnet test ("  Failed Ns.Class.Method [38 s]"), pytest
    /// ("FAILED tests/x.py::test - …"), vitest and jest ("FAIL  src/a.test.ts > group > test"). The unittest summary
    /// "FAILED (errors=1)" is not a name.
    /// </summary>
    public static IReadOnlyList<Regex> FailedTestRegexes { get; } = [DotnetFailed(), PytestFailed(), JestFailed()];

    /// <summary>
    /// <c>failed_tests</c>: in short, what failed: "тест CycleTests.Two_calls… (TimeoutException)", "3 теста: A, B и ещё 1".
    /// Empty when the log names no test. Of a full dotnet name the class and the method stay.
    /// </summary>
    public static string Of(string? log)
    {
        log ??= string.Empty;
        var names = new List<string>();
        foreach (var row in TextTools.SplitLines(log))
        {
            var u = UnittestFailedRegex().Match(row);
            if (u.Success)
            {
                var unittest = UnittestName(u);
                if (!names.Contains(unittest))
                {
                    names.Add(unittest);
                }

                continue;
            }

            foreach (var rx in FailedTestRegexes)
            {
                var m = rx.Match(row);
                if (!m.Success)
                {
                    continue;
                }

                var name = m.Groups[1].Value;
                if (!name.Contains('/', StringComparison.Ordinal) && !name.Contains("::", StringComparison.Ordinal)
                    && !name.Contains(' ', StringComparison.Ordinal))
                {
                    name = string.Join('.', TextTools.Last(name.Split('.'), 2));
                }

                name = name.Length > 100 ? name[..100] + "…" : name;
                if (!names.Contains(name))
                {
                    names.Add(name);
                }

                break;
            }
        }

        if (names.Count == 0)
        {
            return string.Empty;
        }

        var exc = ExceptionRegex().Match(log);
        if (names.Count == 1)
        {
            return Lang.L("тест ", "test ") + names[0] + (exc.Success ? $" ({exc.Groups[1].Value})" : string.Empty);
        }

        var n = names.Count;
        var word = n % 10 is 2 or 3 or 4 && n % 100 is not (12 or 13 or 14) ? "теста" : "тестов";
        var more = n > 2 ? Lang.L($" и ещё {n - 2}", $" and {n - 2} more") : string.Empty;
        return Lang.L($"{n} {word}: ", $"{n} tests: ") + string.Join(", ", names.Take(2)) + more;
    }

    /// <summary>
    /// <c>failed_excerpt</c>: an excerpt of the log of the failed jobs, at most <paramref name="budget"/> characters.
    /// First the blocks of failed unittest tests (the header and the traceback to its end; the same test of another
    /// OS once), then the rows with failures and three rows after each; with neither, the end of the log.
    /// </summary>
    public static string Excerpt(IReadOnlyList<string> rows, int budget = 3000)
    {
        var blocks = new List<string>();
        var blockKeys = new HashSet<string>(StringComparer.Ordinal);
        var used = new HashSet<int>();
        var i = 0;
        while (i < rows.Count)
        {
            if (!UnittestFailedRegex().IsMatch(rows[i]))
            {
                i++;
                continue;
            }

            var end = i + 1;
            while (end < rows.Count && !UnittestEndRegex().IsMatch(rows[end]) && !UnittestFailedRegex().IsMatch(rows[end]))
            {
                end++;
            }

            for (var j = i; j < end; j++)
            {
                used.Add(j);
            }

            var body = rows.Skip(i).Take(end - i).Where(r => r.Trim().Length > 0 && !DashesRegex().IsMatch(r)).ToList();
            if (body.Count > UnittestBlockRows)
            {
                // the cause is at the end of the traceback: the middle of a long one is left out
                body = [.. body.Take(3), "…", .. TextTools.Last(body, UnittestBlockRows - 4)];
            }

            if (blockKeys.Add(rows[i]))
            {
                blocks.Add(string.Join("\n", body));
            }

            i = end;
        }

        var keep = new SortedSet<int>();
        for (var r = 0; r < rows.Count; r++)
        {
            if (!used.Contains(r) && FailedLogRegex().IsMatch(rows[r]))
            {
                for (var j = r; j < Math.Min(r + 4, rows.Count); j++)
                {
                    if (!used.Contains(j))
                    {
                        keep.Add(j);
                    }
                }
            }
        }

        var picked = blocks.Concat(keep.Select(k => rows[k])).ToList();
        if (picked.Count > 0)
        {
            var text = string.Join("\n", picked);
            return text.Length <= budget ? text : text[..budget];
        }

        var all = string.Join("\n", rows);
        return all.Length <= budget ? all : all[^budget..];
    }

    /// <summary><c>unittest_name</c>: "Class.test_x" of a unittest block header.</summary>
    private static string UnittestName(Match m)
    {
        var method = m.Groups[1].Value;
        var parts = m.Groups[2].Value.Split('.').ToList();
        if (parts[^1] == method)
        {
            parts.RemoveAt(parts.Count - 1);
        }

        return $"{parts[^1]}.{method}";
    }

    [GeneratedRegex(@"^\s*Failed\s+(\S+)\s+\[\d", RegexOptions.CultureInvariant)]
    private static partial Regex DotnetFailed();

    [GeneratedRegex(@"^\s*FAILED\s+(?!\()(\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex PytestFailed();

    [GeneratedRegex(@"^\s*FAIL\s+(\S.*?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex JestFailed();

    [GeneratedRegex(@"^-{20,}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DashesRegex();
}
