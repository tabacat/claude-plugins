namespace Aiflow.Core.Tests;

/// <summary>The Python of the launchers, <c>repr</c> and <c>str.format</c> of their templates, the <c>aiflow://</c> command.</summary>
public sealed class PythonLauncherTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("aiflow-py-").FullName;

    [Theory]
    [InlineData("C:\\Users\\a b", "'C:\\\\Users\\\\a b'")]
    [InlineData("it's", "\"it's\"")]
    [InlineData("it's \"x\"", "'it\\'s \"x\"'")]
    [InlineData("a\nb\tc\rd", "'a\\nb\\tc\\rd'")]
    [InlineData("\u0001\u00a0\u200b", "'\\x01\\xa0\\u200b'")]
    [InlineData("Пользователь/日本", "'Пользователь/日本'")]
    public void Repr_quotes_and_escapes_like_python(string value, string expected) =>
        Assert.Equal(expected, PythonLauncher.Repr(value));

    [Fact]
    public void Repr_escapes_characters_outside_the_basic_plane_that_do_not_print()
    {
        Assert.Equal("'\\U000f0000'", PythonLauncher.Repr(char.ConvertFromUtf32(0xF0000)));
        Assert.Equal("'😀'", PythonLauncher.Repr("😀"));
    }

    [Fact]
    public void Format_fills_fields_and_keeps_doubled_braces()
    {
        var text = PythonLauncher.Format("x = {a!r}; f\"{{y}}\" {b}", new Dictionary<string, string> { ["a"] = "q'", ["b"] = "raw" });

        Assert.Equal("x = \"q'\"; f\"{y}\" raw", text);
    }

    [Fact]
    public void Format_without_a_value_or_with_a_lone_brace_throws()
    {
        Assert.Throws<KeyNotFoundException>(() => PythonLauncher.Format("{missing}", new Dictionary<string, string>()));
        Assert.Throws<FormatException>(() => PythonLauncher.Format("a } b", new Dictionary<string, string>()));
        Assert.Throws<FormatException>(() => PythonLauncher.Format("a { b", new Dictionary<string, string>()));
    }

    [Fact]
    public void Find_takes_the_first_candidate_that_prints_an_existing_interpreter()
    {
        var python = Path.Combine(_dir, "python.exe");
        File.WriteAllText(python, string.Empty);
        var ran = new List<IReadOnlyList<string>>();
        RunProcess run = (cmd, _, _, _) =>
        {
            ran.Add(cmd);
            // py -3 is too old (prints nothing), python is fine
            return new ProcessResult(cmd, 0, cmd[0] == "/bin/py" ? "\n" : python + "\n", string.Empty);
        };

        var found = PythonLauncher.Find(run, name => "/bin/" + name, windows: true);

        Assert.Equal(python, found);
        Assert.Equal(["/bin/py", "-3", "-c"], ran[0].Take(3));
        Assert.Equal("/bin/python", ran[1][0]);
    }

    [Fact]
    public void Find_skips_missing_and_failing_candidates()
    {
        // the real runner reports a program that does not start or does not end as AiflowError
        RunProcess run = (cmd, _, _, _) => throw new AiflowError("cannot run " + cmd[0]);
        var python = Path.Combine(_dir, "python");
        File.WriteAllText(python, string.Empty);
        RunProcess firstFails = (cmd, _, _, _) => cmd[0] == "/bin/python3"
            ? throw new AiflowError("timeout")
            : new ProcessResult(cmd, 0, python + "\n", string.Empty);

        Assert.Null(PythonLauncher.Find(run, name => name == "python3" ? "/usr/bin/python3" : null, windows: false));
        Assert.Equal(python, PythonLauncher.Find(firstFails, name => "/bin/" + name, windows: false));
        Assert.Null(PythonLauncher.Find((cmd, _, _, _) => new ProcessResult(cmd, 0, Path.Combine(_dir, "gone"), string.Empty),
            name => "/bin/" + name, windows: false));
    }

    [Fact]
    public void Windowless_and_console_pick_the_neighbour_only_when_it_exists()
    {
        var python = Path.Combine(_dir, "python.exe");
        var pythonw = Path.Combine(_dir, "pythonw.exe");
        File.WriteAllText(python, string.Empty);

        Assert.Equal(python, PythonLauncher.Windowless(python, windows: true));
        File.WriteAllText(pythonw, string.Empty);
        Assert.Equal(pythonw, PythonLauncher.Windowless(python, windows: true));
        Assert.Equal(python, PythonLauncher.Windowless(python, windows: false));
        Assert.Equal(python, PythonLauncher.Console(pythonw));
        Assert.Equal(python, PythonLauncher.Console(python));
    }

    [Fact]
    public void Protocol_command_runs_the_launcher_of_the_home_with_the_address()
    {
        var python = Path.Combine(_dir, "python.exe");
        File.WriteAllText(python, string.Empty);

        Assert.Equal($"\"{python}\" \"{Path.Combine(_dir, "launcher.py")}\" url \"%1\"", PanelLinks.ProtocolCommand(python, _dir));
    }

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }
}
