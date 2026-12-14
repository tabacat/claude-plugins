using Aiflow.Core;

namespace Aiflow.Core.Tests;

/// <summary>
/// Interface language: <c>Lang.Current</c>, <c>L</c>, <c>LDict</c> (<c>test_lang.py</c>, class <c>Language</c>).
/// Every test of this class changes process environment variables and the cached language, which every other test
/// reads through <c>L</c>: the class runs alone, after the parallel tests (<see cref="LanguageCollection"/>).
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class LanguageTests : IDisposable
{
    private readonly string? _savedHome = Environment.GetEnvironmentVariable("AIFLOW_HOME");
    private readonly string? _savedLang = Environment.GetEnvironmentVariable("AIFLOW_LANG");
    private readonly string _home = Path.Combine(Path.GetTempPath(), "aiflow-lang-" + Guid.NewGuid().ToString("N"));

    public LanguageTests()
    {
        Directory.CreateDirectory(_home);
        Environment.SetEnvironmentVariable("AIFLOW_HOME", _home);
        Environment.SetEnvironmentVariable("AIFLOW_LANG", null);
        Lang.Forget();
    }

    private string ConfigPath => Path.Combine(_home, "config.json");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("AIFLOW_HOME", _savedHome);
        Environment.SetEnvironmentVariable("AIFLOW_LANG", _savedLang);
        Lang.Forget();
        Directory.Delete(_home, recursive: true);
    }

    [Fact]
    public void EnglishByDefaultAndTheSettingSwitches()
    {
        Assert.Equal("en", Lang.Current);
        Assert.Equal("plan", Lang.L("план", "plan"));

        // set_lang of the service writes the setting and forgets the cache; the service is not ported yet.
        SetLang("ru");
        Assert.Equal("план", Lang.L("план", "plan"));
        SetLang("en");
        Assert.Equal("en", Lang.Current);
    }

    [Fact]
    public void EnvOverrides()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "ru");
        Assert.Equal("план", Lang.L("план", "plan"));

        SetLang("en");
        Environment.SetEnvironmentVariable("AIFLOW_LANG", " RU ");
        Assert.Equal("ru", Lang.Current);
    }

    [Fact]
    public void UnknownOrBrokenSettingIsEnglish()
    {
        SetLang("de");
        Assert.Equal("en", Lang.Current);

        File.WriteAllText(ConfigPath, "{not json");
        Lang.Forget();
        Assert.Equal("en", Lang.Current);

        File.WriteAllText(ConfigPath, "[\"ru\"]");
        Lang.Forget();
        Assert.Equal("en", Lang.Current);

        // An unknown AIFLOW_LANG falls back to the setting.
        SetLang("ru");
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "de");
        Assert.Equal("ru", Lang.Current);
    }

    [Fact]
    public void ChangedFileIsReadAgainWithoutForget()
    {
        SetLang("ru");
        Assert.Equal("ru", Lang.Current);

        // Another process changes the setting: a new size and time.
        File.WriteAllText(ConfigPath, "{\"lang\": \"en\", \"engine\": \"python\"}");
        File.SetLastWriteTimeUtc(ConfigPath, DateTime.UtcNow.AddSeconds(5));
        Assert.Equal("en", Lang.Current);
    }

    [Fact]
    public void ForgetDropsTheCachedLanguage()
    {
        SetLang("ru");
        var stamp = File.GetLastWriteTimeUtc(ConfigPath);
        Assert.Equal("ru", Lang.Current);

        // Same size and time: only Forget() shows the new value.
        File.WriteAllText(ConfigPath, "{\"lang\": \"en\"}");
        File.SetLastWriteTimeUtc(ConfigPath, stamp);
        Assert.Equal("ru", Lang.Current);
        Lang.Forget();
        Assert.Equal("en", Lang.Current);
    }

    [Fact]
    public void LDictGivesTheTextOfTheLanguage()
    {
        var table = new LDict<string> { { "paused", "пауза", "paused" }, { "id", "ID" } };
        Assert.Equal("paused", table["paused"]);
        Assert.Equal("ID", table["id"]);

        SetLang("ru");
        Assert.Equal("пауза", table["paused"]);
        Assert.True(table.TryGetValue("paused", out var text));
        Assert.Equal("пауза", text);
        Assert.False(table.TryGetValue("missing", out _));
        Assert.Equal(["paused", "id"], table.Keys);
        Assert.Equal(["пауза", "ID"], table.Values);
    }

    private void SetLang(string value)
    {
        File.WriteAllText(ConfigPath, $"{{\"lang\": \"{value}\"}}");
        Lang.Forget();
    }
}

/// <summary>Tests that change the process language state: not run in parallel with any other test.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LanguageCollection
{
    public const string Name = "Process language";
}
