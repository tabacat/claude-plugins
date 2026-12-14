namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// Every case of <c>dispatch_cases.json</c> in both languages gives the record that the Python Dispatcher gives: the
/// events, the launches and the texts of the wakes (nudge, resume, rejected report) of each pass and the end state of
/// the tasks, as in the golden file <c>golden/&lt;lang&gt;/&lt;case&gt;.txt</c> written by <c>dispatcher_goldens.py</c>.
/// <see cref="DispatcherGoldensFreshTests"/> checks that the goldens are the output of the Python code of today.
/// </summary>
public sealed class DispatcherGoldenTests : PromptTests
{
    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var lang in Lang.All)
        {
            foreach (var c in DispatchScenario.Data["cases"]!.AsArray())
            {
                data.Add(lang, Py.Str(c!["name"]));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void RecordIsTheGolden(string lang, string name)
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", lang);
        Lang.Forget();
        var text = DispatchScenario.Run(name);
        Assert.Equal(Prompts.PromptGoldenTests.Golden(Path.Combine(AppContext.BaseDirectory, "Dispatch", "golden"), lang, name), text);
    }
}
