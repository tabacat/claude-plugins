using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Tools;

namespace Aiflow.View.Tests;

/// <summary>
/// The panel state, <c>status</c>, <c>stats</c> and the daily statistics are the same as the Python engine gives on the
/// fixtures of <c>dotnet/tests/fixtures/view</c>: byte for byte, in both languages. The expected files come from
/// <c>make_expected.py</c>; both sides use the same fixed inputs (the time, a UTC local zone, the version, the panel
/// links and the last-write time of the transcripts).
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed partial class ViewParityTests : IDisposable
{
    private const string Version = "0.0.0-parity";
    private static readonly string[] EnvNames = ["AIFLOW_HOME", "CLAUDE_CONFIG_DIR", "XDG_DATA_HOME", "AIFLOW_LANG"];
    private static readonly string[] Outputs = ["state.json", "status.txt", "stats.txt", "daily.json"];
    private static readonly DateTime TranscriptTime = new(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc);
    private readonly Dictionary<string, string?> _old = EnvNames.ToDictionary(n => n, Environment.GetEnvironmentVariable);

    private static string Root => Path.Combine(RepoPaths.Fixtures, "view");

    private static string Expected => Path.Combine(Root, "expected");

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var dir in Directory.GetDirectories(Root).Order(StringComparer.Ordinal))
        {
            if (File.Exists(Path.Combine(dir, "input.json")))
            {
                foreach (var lang in (string[])["ru", "en"])
                {
                    data.Add(Path.GetFileName(dir), lang);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Matches_expected(string name, string lang)
    {
        foreach (var (file, text) in Build(name, lang))
        {
            var path = Path.Combine(Expected, $"{name}.{lang}.{file}");
            Assert.True(File.Exists(path), $"no expected file {path}: run make_expected.py");
            AssertSame(File.ReadAllText(path, Encoding.UTF8), text, $"{name}.{lang}.{file}");
        }
    }

    [SkippableFact]
    public void Expected_files_are_fresh()
    {
        var python = TestPython.Command;
        if (python is null && TestPython.Required)
        {
            Assert.Fail(TestPython.MissingInCi);
        }

        Skip.If(python is null, "no Python 3.10+: the freshness test runs make_expected.py");
        var dir = Path.Combine(Path.GetTempPath(), "aiflow-parity-" + Guid.NewGuid().ToString("N"));
        try
        {
            var env = TestPython.DriverEnvironment(Path.Combine(dir, "home"));
            var r = ProcessRunner.RunTree([.. python!, Path.Combine(Root, "make_expected.py"), "--check", Path.Combine(dir, "out")],
                timeoutSeconds: 300, env: env);
            Assert.True(r.ExitCode == 0, $"make_expected.py --check: exit {r.ExitCode}\n{r.Stderr}");
            var fresh = Directory.GetFiles(Path.Combine(dir, "out")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
            var committed = Directory.GetFiles(Expected).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(committed, fresh);
            foreach (var file in fresh)
            {
                Assert.True(File.ReadAllBytes(Path.Combine(dir, "out", file!)).SequenceEqual(File.ReadAllBytes(Path.Combine(Expected, file!))),
                    $"expected/{file} is stale: run make_expected.py");
            }
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    public void Dispose()
    {
        foreach (var (name, value) in _old)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        Lang.Forget();
        Transcripts.ForgetCaches();
    }

    /// <summary>The four outputs of a case in a language, normalized as <c>make_expected.py</c> does.</summary>
    private static IEnumerable<(string File, string Text)> Build(string name, string lang)
    {
        var dir = Path.Combine(Root, name);
        Environment.SetEnvironmentVariable("AIFLOW_HOME", Path.Combine(dir, "home"));
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.Combine(dir, "claude"));
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(dir, "xdg"));
        Environment.SetEnvironmentVariable("AIFLOW_LANG", lang);
        Lang.Forget();
        Transcripts.ForgetCaches();
        foreach (var file in Directory.GetFiles(Path.Combine(dir, "claude"), "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, TranscriptTime);
        }

        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-14T09:00:00Z", CultureInfo.InvariantCulture), TimeZoneInfo.Utc);
        var input = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "input.json")))!;
        var store = new Store(Path.Combine(dir, "project"), clock);
        var state = ViewState.BuildState(store, input["sessions"] as JsonObject, (string?)input["repo_url"] ?? string.Empty,
            clock, new FixedPanel(), Version);
        var texts = new[]
        {
            PyJson.Text(state),
            Status.Text(state, clock),
            Stats.Text("project", Stats.Build(store, 30, clock: clock)),
            PyJson.Text(Daily.Build(store, 30, clock: clock)),
        };
        return Outputs.Zip(texts, (file, text) => (file, Normalize(text, dir)));
    }

    /// <summary>The case folder → <c>&lt;CASE&gt;</c>, the project key of <c>open_url</c> → <c>&lt;KEY&gt;</c>.</summary>
    private static string Normalize(string text, string dir)
    {
        foreach (var form in (string[])[dir.Replace("\\", "\\\\", StringComparison.Ordinal), dir, dir.Replace('\\', '/')])
        {
            text = text.Replace(form, "<CASE>", StringComparison.Ordinal);
        }

        return ProjectKey().Replace(text, "project=<KEY>");
    }

    private static void AssertSame(string expected, string actual, string what)
    {
        if (expected == actual)
        {
            return;
        }

        var e = expected.Split('\n');
        var a = actual.Split('\n');
        var i = 0;
        while (i < e.Length && i < a.Length && e[i] == a[i])
        {
            i++;
        }

        Assert.Fail($"{what}: line {i + 1} differs\nexpected: {(i < e.Length ? e[i] : "<end>")}\nactual:   {(i < a.Length ? a[i] : "<end>")}");
    }

    [GeneratedRegex("project=[0-9a-f]{10}")]
    private static partial Regex ProjectKey();

    /// <summary>The panel of a running service at a fixed address; <c>aiflow://</c> is not registered.</summary>
    private sealed class FixedPanel : IPanelLinks
    {
        public string PanelUrl() => "http://127.0.0.1:7777/";

        public bool ProtocolRegistered() => false;
    }
}
