using System.Diagnostics;
using System.Text;
using Aiflow.Commands;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>
/// <c>aiflow gh-env --hook</c> (<c>SessionHook</c> of <c>test_gh_account.py</c>): background sessions do not inherit the
/// environment of aiflow, the SessionStart hook sets up gh in them.
/// </summary>
public sealed class GhEnvTests : CliCase
{
    private readonly string _envFile;

    public GhEnvTests()
    {
        Directory.CreateDirectory(Path.Combine(Root, ".claude", "worktrees", "t"));
        _envFile = Path.Combine(Tmp, "env.sh");
        File.WriteAllText(_envFile, "export A=1\n", new UTF8Encoding(false));
        Variables["CLAUDE_ENV_FILE"] = _envFile;
    }

    [Fact]
    public void SessionOfAProjectWithAnAccountGetsAGhWrapper()
    {
        SetConfig(new() { ["gh_account"] = "anon-cat" });
        var text = Hook(Path.Combine(Root, ".claude", "worktrees", "t"));
        Assert.StartsWith("export A=1\n", text, StringComparison.Ordinal); // the other lines of the file stay
        Assert.Contains("--user anon-cat", text, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-", text, StringComparison.Ordinal); // no token in the file: gh gives it at the call
        Assert.Equal("export A=1\n" + GhEnvCommand.Line("anon-cat"), text);
    }

    [Fact]
    public void ProjectWithoutAnAccountIsLeftAlone()
    {
        SetConfig(new() { ["gh_account"] = string.Empty });
        Assert.Equal("export A=1\n", Hook(Root));
    }

    [Fact]
    public void InputThatIsNotAnObjectAndATerminalUseTheCurrentFolder()
    {
        SetConfig(new() { ["gh_account"] = "anon-cat" });
        // the current folder of the runs is the temporary folder above the project: no account there
        Assert.Equal(0, RunWithInput("[\"" + Root.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"]", "gh-env", "--hook").Code);
        Assert.Equal(0, RunWithInput("not json", "gh-env", "--hook").Code);
        StdinIsTerminal = true;
        Assert.Equal(0, RunWithInput(Input(Root), "gh-env", "--hook").Code);
        Assert.Equal("export A=1\n", File.ReadAllText(_envFile));
    }

    [Fact]
    public void WithoutTheEnvFileNothingIsWritten()
    {
        SetConfig(new() { ["gh_account"] = "anon-cat" });
        Variables.Remove("CLAUDE_ENV_FILE");
        var (code, stdout, stderr) = RunWithInput(Input(Root), "gh-env", "--hook");
        Assert.Equal((0, string.Empty, string.Empty), (code, stdout, stderr));
        Assert.Equal("export A=1\n", File.ReadAllText(_envFile));
    }

    [Fact]
    public void WorksOutsideARepository()
    {
        RepoRoot = () => throw new AiflowError("not a git repository");
        SetConfig(new() { ["gh_account"] = "anon-cat" });
        Assert.Contains("--user anon-cat", Hook(Root), StringComparison.Ordinal);
    }

    [Fact]
    public void LineIsTheBashFunction()
    {
        Assert.Equal(
            "gh() { local _t; _t=\"$(command gh auth token --hostname github.com --user anon-cat 2>/dev/null)\" "
            + "&& [ -n \"$_t\" ] || { echo 'aiflow: аккаунт gh anon-cat (gh_account проекта) не авторизован: gh auth login' >&2; "
            + "return 1; }; GH_TOKEN=\"$_t\" command gh \"$@\"; }; export -f gh 2>/dev/null || true\n",
            GhEnvCommand.Line("anon-cat"));
        SetLang("en");
        Assert.Contains("echo 'aiflow: the gh account anon-cat (gh_account of the project) is not signed in: gh auth login' >&2",
            GhEnvCommand.Line("anon-cat"), StringComparison.Ordinal);
    }

    [SkippableFact]
    public void WrapperRefusesToRunGhWhenTheAccountIsNotSignedIn()
    {
        var bash = ProcessRunner.Which("bash");
        Skip.If(bash is null, "bash is needed");
        // a fake gh: auth token of an unknown account fails, any other call prints GH_TOKEN
        var fake = Path.Combine(Tmp, "bin");
        Directory.CreateDirectory(fake);
        var gh = Path.Combine(fake, "gh");
        File.WriteAllBytes(gh, Encoding.UTF8.GetBytes(
            "#!/bin/sh\nif [ \"$1\" = auth ]; then [ \"$6\" = good ] && echo tok-good && exit 0; exit 1; fi\necho \"token=$GH_TOKEN\"\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var path = fake.Replace('\\', '/');
        if (OperatingSystem.IsWindows() && path.Length > 1 && path[1] == ':')
        {
            path = "/" + char.ToLowerInvariant(path[0]) + path[2..];
        }

        foreach (var (login, wantCode, want) in new[] { ("good", 0, "token=tok-good"), ("bad", 1, string.Empty) })
        {
            var script = $"export PATH=\"{path}:$PATH\"\n" + GhEnvCommand.Line(login) + "gh pr list\n";
            var info = new ProcessStartInfo(bash!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(script);
            using var p = Process.Start(info)!;
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(wantCode == p.ExitCode, stderr);
            Assert.Equal(want, stdout.Trim());
        }
    }

    private static string Input(string cwd) =>
        AiflowJson.Dumps(new System.Text.Json.Nodes.JsonObject { ["cwd"] = cwd, ["hook_event_name"] = "SessionStart" });

    private string Hook(string cwd)
    {
        var (code, stdout, stderr) = RunWithInput(Input(cwd), "gh-env", "--hook");
        Assert.Equal((0, string.Empty, string.Empty), (code, stdout, stderr));
        return File.ReadAllText(_envFile, Encoding.UTF8);
    }
}
