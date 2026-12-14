namespace Aiflow.Queue.Tests.Prompts;

/// <summary>
/// Every case of <c>prompt_cases.json</c> in both languages gives the text that the Python engine gives: the golden
/// file <c>golden/&lt;lang&gt;/&lt;case&gt;.txt</c>, written by <c>prompt_goldens.py</c>.
/// <see cref="PromptGoldensFreshTests"/> checks that the goldens are the output of the Python code of today.
/// </summary>
public sealed class PromptGoldenTests : PromptTests
{
    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var lang in Lang.All)
        {
            foreach (var c in PromptScenario.Data["cases"]!.AsArray())
            {
                data.Add(lang, Py.Str(c!["name"]));
            }
        }

        return data;
    }

    /// <summary>The golden text of a case, with LF line ends whatever git did to the file.</summary>
    public static string Golden(string folder, string lang, string name) =>
        File.ReadAllText(Path.Combine(folder, lang, name + ".txt")).Replace("\r\n", "\n", StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(Cases))]
    public void TextIsTheGolden(string lang, string name)
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", lang);
        Lang.Forget();
        using var scenario = new PromptScenario();
        var text = scenario.Run(PromptScenario.Case(name));
        Assert.Equal(Golden(Path.Combine(AppContext.BaseDirectory, "Prompts", "golden"), lang, name), text);
    }
}
