namespace Aiflow.Tools.Tests;

/// <summary><c>test_dispatcher.FailedBuildLog</c>: the end of the log of a failed build for the fixing task.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class FailedBuildLogTests : RussianTests
{
    private static readonly string Log = string.Join("\n", new[]
    {
        "Passed!  - Failed:     0, Passed:    29, Skipped:     0, Total:    29 - A.Tests.dll",
        "[xUnit.net 00:00:21.03]     Api.Tests.RateLimitTests.Login_is_limited [FAIL]",
        "  Failed Api.Tests.RateLimitTests.Login_is_limited [15 s]",
        "  Error Message:",
        "   Shouldly.ShouldAssertException : response.StatusCode",
        "    should be",
        "HttpStatusCode.TooManyRequests",
        "Passed!  - Failed:     0, Passed:   277, Skipped:     0, Total:   277 - B.Tests.dll",
        "Failed!  - Failed:     1, Passed:   585, Skipped:     0, Total:   586 - Api.Tests.dll",
        "Passed!  - Failed:     0, Passed:   516, Skipped:     0, Total:   516 - C.Tests.dll",
        "##[error]Process completed with exit code 1.",
    }.Select((text, i) => $"backend\tRun dotnet test\t2026-11-21T15:52:{i:00}.7085983Z {text}"));

    // a unittest log of two OSes: thread noise before the summary, the block of the failed test, "FAILED (errors=1)"
    private static readonly string Unittest = string.Join("\n",
        from os in new[] { "windows-latest", "ubuntu-latest" }
        from row in UnittestRows(os).Select((text, i) => (text, i))
        select $"test ({os})\tRun python -m unittest\t2026-12-12T10:30:{row.i:00}.0127700Z {row.text}");

    [Fact]
    public void TheFailedTestIsTakenNotTheSummariesOfThePassed()
    {
        var log = Gh(Log).FailedLog(7);
        Assert.Contains("Login_is_limited [FAIL]", log, StringComparison.Ordinal);
        Assert.Contains("HttpStatusCode.TooManyRequests", log, StringComparison.Ordinal);
        Assert.Contains("Failed:     1", log, StringComparison.Ordinal);
        Assert.DoesNotContain("A.Tests.dll", log, StringComparison.Ordinal); // passed test assemblies take no room
        Assert.DoesNotContain("backend", log, StringComparison.Ordinal); // nor the job and step on each row
        Assert.DoesNotContain("2026-11-21T", log, StringComparison.Ordinal);
    }

    [Fact]
    public void LogWithoutKnownMarksGivesItsEnd() =>
        Assert.Equal("one\ntwo", Gh("job\tstep\t2026-11-21T15:52:21.1Z one\njob\tstep\t2026-11-21T15:52:22.1Z two").FailedLog(7));

    [Fact]
    public void LogThatGhDidNotGive() => Assert.Equal(string.Empty, Gh(string.Empty, 1).FailedLog(7));

    [Fact]
    public void FailedTestsAreNamedShortly()
    {
        var log = Gh(Log).FailedLog(7);
        Assert.Equal("тест RateLimitTests.Login_is_limited (ShouldAssertException)", FailedTests.Of(log));
        var timeout = "  Failed Acme.Services.Graph.Tests.CycleTests.Two_calls_close_a_cycle [38 s]\n  Error Message:\n"
            + "   System.TimeoutException : Condition was not met in time.";
        Assert.Equal("тест CycleTests.Two_calls_close_a_cycle (TimeoutException)", FailedTests.Of(timeout));
        var many = "FAILED tests/test_a.py::test_one - AssertionError\nFAILED tests/test_a.py::test_two\n FAIL  src/x.test.ts > x";
        Assert.Equal("3 теста: tests/test_a.py::test_one, tests/test_a.py::test_two и ещё 1", FailedTests.Of(many));
        Assert.Equal(string.Empty, FailedTests.Of("Passed!  - Failed:     0\nFailed!  - Failed: 1"));
        Assert.Equal(string.Empty, FailedTests.Of(string.Empty));
    }

    [Fact]
    public void UnittestSummaryIsNotATestName()
    {
        var log = Gh(Unittest).FailedLog(7);
        Assert.Equal("тест AttachTests.test_attach_copies_the_file (AiflowError)", FailedTests.Of(log));
        Assert.Equal(string.Empty, FailedTests.Of("FAILED (errors=1, skipped=6)"));
        var old = "FAIL: test_one (pkg.test_mod.Cases)\nERROR: test_two (pkg.test_mod.Cases.test_two)"; // before and after 3.11
        Assert.Equal("2 теста: Cases.test_one, Cases.test_two", FailedTests.Of(old));
    }

    [Fact]
    public void UnittestFailureGoesFirstWithItsTraceback()
    {
        var log = Gh(Unittest).FailedLog(7);
        Assert.StartsWith("ERROR: test_attach_copies_the_file", log, StringComparison.Ordinal);
        Assert.Contains("AiflowError: 'claude' не найден в PATH", log, StringComparison.Ordinal);
        // the same test on the second OS: once
        Assert.Single(log.Split("ERROR: test_attach_copies_the_file").Skip(1));
        Assert.True(log.IndexOf("AiflowError", StringComparison.Ordinal) < log.IndexOf("Exception in thread", StringComparison.Ordinal));
        var rows = new List<string> { "ERROR: test_x (m.C.test_x)" };
        rows.AddRange(Enumerable.Range(0, 200).Select(i => $"  frame {i}"));
        rows.AddRange(["ValueError: the cause", "Ran 1 test in 0.1s"]);
        var cut = FailedTests.Excerpt(rows);
        Assert.Contains("ValueError: the cause", cut, StringComparison.Ordinal); // the cause is at the end of the traceback
        Assert.DoesNotContain("frame 100", cut, StringComparison.Ordinal);
    }

    [Fact]
    public void MoreTestsUseThePluralOfFive()
    {
        var five = string.Join("\n", Enumerable.Range(1, 5).Select(i => $"FAILED t.py::test_{i}"));
        Assert.Equal("5 тестов: t.py::test_1, t.py::test_2 и ещё 3", FailedTests.Of(five));
        var twelve = string.Join("\n", Enumerable.Range(1, 12).Select(i => $"FAILED t.py::t{i}"));
        Assert.StartsWith("12 тестов: ", FailedTests.Of(twelve), StringComparison.Ordinal);
        var longName = "FAILED " + new string('x', 120);
        Assert.Equal("тест " + new string('x', 100) + "…", FailedTests.Of(longName));
    }

    [Fact]
    public void ExcerptKeepsTheBudget()
    {
        var rows = Enumerable.Range(0, 500).Select(i => $"error {i}").ToList();
        Assert.Equal(100, FailedTests.Excerpt(rows, 100).Length);
        Assert.StartsWith("error 0", FailedTests.Excerpt(rows, 100), StringComparison.Ordinal);
        var plain = Enumerable.Range(0, 500).Select(i => $"row {i}").ToList();
        Assert.EndsWith("row 499", FailedTests.Excerpt(plain, 50), StringComparison.Ordinal);
    }

    private static GH Gh(string stdout, int code = 0) =>
        new(".", "gh", new RecordingRunner(call => RecordingRunner.Result(call, code, stdout)), _ => { });

    private static string[] UnittestRows(string os) =>
    [
        "..........Exception in thread aiflow-ui:",
        "..Traceback (most recent call last):",
        "    self.run()",
        "======================================================================",
        "ERROR: test_attach_copies_the_file (test_dispatcher.AttachTests.test_attach_copies_the_file)",
        "----------------------------------------------------------------------",
        "Traceback (most recent call last):",
        $"  File \"{os}/tests/test_dispatcher.py\", line 5551, in test_attach_copies_the_file",
        "    code = aiflow.cmd_attach(args, self.root)",
        "aiflow_core.AiflowError: 'claude' не найден в PATH",
        string.Empty,
        "----------------------------------------------------------------------",
        "Ran 867 tests in 96.412s",
        string.Empty,
        "FAILED (errors=1, skipped=6)",
        "##[error]Process completed with exit code 1.",
    ];
}
