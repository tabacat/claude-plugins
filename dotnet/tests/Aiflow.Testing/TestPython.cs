using System.Collections;
using Aiflow.Core;

namespace Aiflow.Testing;

/// <summary>
/// Python for the tests that compare with the Python engine: <c>AIFLOW_PYTHON</c>, <c>python3</c>, <c>python</c> or
/// <c>py -3</c>, version 3.10 or newer. Without it such tests are skipped; with <c>AIFLOW_REQUIRE_PYTHON=1</c> (CI)
/// they fail instead.
/// </summary>
public static class TestPython
{
    /// <summary>The message of a test that fails because Python is missing in CI.</summary>
    public const string MissingInCi =
        "AIFLOW_REQUIRE_PYTHON=1, but no Python 3.10+ was found (AIFLOW_PYTHON, python3, python, py -3)";

    private static readonly Lazy<string[]?> CommandValue = new(Find);

    /// <summary>The command that starts Python; null when there is none.</summary>
    public static string[]? Command => CommandValue.Value;

    /// <summary>A missing Python is a failure, not a skip (<c>AIFLOW_REQUIRE_PYTHON=1</c>).</summary>
    public static bool Required => Environment.GetEnvironmentVariable("AIFLOW_REQUIRE_PYTHON") == "1";

    /// <summary>
    /// The environment of a Python driver: this process's environment, the scripts folder, Russian texts and UTF-8.
    /// </summary>
    public static Dictionary<string, string> DriverEnvironment(string home)
    {
        var env = new Dictionary<string, string>();
        foreach (DictionaryEntry e in System.Environment.GetEnvironmentVariables())
        {
            env[(string)e.Key] = (string?)e.Value ?? string.Empty;
        }

        env["AIFLOW_SCRIPTS"] = RepoPaths.Scripts;
        env["AIFLOW_HOME"] = home;
        env["AIFLOW_LANG"] = "ru";
        env["PYTHONUTF8"] = "1";
        env["PYTHONIOENCODING"] = "utf-8";
        env["PYTHONDONTWRITEBYTECODE"] = "1";
        return env;
    }

    private static string[]? Find()
    {
        var candidates = new List<string[]>();
        if (System.Environment.GetEnvironmentVariable("AIFLOW_PYTHON") is { Length: > 0 } own)
        {
            candidates.Add([own]);
        }

        candidates.AddRange([["python3"], ["python"], ["py", "-3"]]);
        foreach (var candidate in candidates)
        {
            try
            {
                var r = ProcessRunner.RunTree([.. candidate, "-c", "import sys; print(sys.version_info >= (3, 10))"],
                    timeoutSeconds: 30);
                if (r.ExitCode == 0 && r.Stdout.Trim() == "True")
                {
                    return candidate;
                }
            }
            catch (Exception e) when (e is FileNotFoundException or RunTimeoutException)
            {
                // the next candidate
            }
        }

        return null;
    }
}
