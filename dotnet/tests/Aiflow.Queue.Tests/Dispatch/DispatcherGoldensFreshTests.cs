using Aiflow.Queue.Tests.Prompts;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// The goldens are what <c>aiflow_dispatcher.py</c> does today: <c>dispatcher_goldens.py</c> runs again into a
/// temporary folder and its files are compared with the committed ones. Without Python the test is skipped; with
/// <c>AIFLOW_REQUIRE_PYTHON=1</c> (CI) it fails instead.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class DispatcherGoldensFreshTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "aiflow-dispatch-goldens-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tmp, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    [SkippableFact]
    public void GoldensAreTheOutputOfThePythonCode()
    {
        if (TestPython.Command is null)
        {
            Assert.False(TestPython.Required, TestPython.MissingInCi);
            Skip.If(true, "no Python 3.10+");
        }

        var here = Path.Combine(AppContext.BaseDirectory, "Dispatch");
        var output = Path.Combine(_tmp, "out");
        var scenario = Path.Combine(_tmp, "scenario");
        Directory.CreateDirectory(scenario);
        var r = ProcessRunner.RunTree([.. TestPython.Command!, Path.Combine(here, "dispatcher_goldens.py"), output, scenario],
            timeoutSeconds: 120, env: TestPython.DriverEnvironment(Path.Combine(_tmp, "home")));
        Assert.True(r.ExitCode == 0, r.Stderr);
        var golden = Path.Combine(here, "golden");
        foreach (var lang in Lang.All)
        {
            var fresh = Names(Path.Combine(output, lang));
            Assert.Equal(fresh, Names(Path.Combine(golden, lang)));
            foreach (var name in fresh)
            {
                Assert.Equal(lang + "/" + name + ":\n" + PromptGoldenTests.Golden(output, lang, name),
                    lang + "/" + name + ":\n" + PromptGoldenTests.Golden(golden, lang, name));
            }
        }
    }

    private static List<string> Names(string folder) =>
        Py.Sorted(Directory.EnumerateFiles(folder, "*.txt").Select(Path.GetFileNameWithoutExtension).OfType<string>());
}
