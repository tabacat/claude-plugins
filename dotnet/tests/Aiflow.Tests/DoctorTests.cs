using System.Text.Json.Nodes;
using Aiflow.Commands;
using Aiflow.Core;
using Aiflow.Testing;

namespace Aiflow.Tests;

/// <summary><c>aiflow doctor</c>: the checks, <c>--quick</c>, <c>--hook</c>, the engine line, outside a repository.</summary>
public sealed class DoctorTests : CliCase
{
    private const string PythonPath = "/usr/bin/python3";

    public DoctorTests()
    {
        foreach (var tool in (string[])["git", "gh", "claude"])
        {
            Tools[tool] = "/usr/bin/" + tool;
        }

        Tools["python3"] = PythonPath;
        // opencode from the aiflow home, not from this machine
        Directory.CreateDirectory(Env.AiflowHome);
        PyJson.Write(Path.Combine(Env.AiflowHome, "config.json"), new JsonObject { ["opencode"] = "oc" });
        Tools["oc"] = "/opt/oc";
        // no ~/.config/ai-review/token in this home
        Variables["HOME"] = Tmp;
        Variables["USERPROFILE"] = Tmp;
        SetConfig(new() { ["reviewer_model"] = "deepseek/deepseek-chat" });
        OnGitHub = [.. DoctorCommand.LabelNames(Store)];
        BaseBranch = Py.Str(Store.Config()["base_branch"]);
        GhAccount.ForgetTokens();
        Runner.Answer = Answer;
    }

    private List<string> OnGitHub { get; set; } = [];

    private string BaseBranch { get; }

    private string PythonVersion { get; set; } = "Python 3.12.1";

    private bool LsRemoteFinds { get; set; } = true;

    [Fact]
    public void EverythingInPlacePasses()
    {
        var (code, stdout, stderr) = Run("doctor");
        Assert.Equal(string.Empty, stderr);
        var lines = Lines(stdout);
        Assert.Equal("✓ python 3.12.1", lines[0]);
        Assert.Equal($"✓ движок: dotnet — {CommandLine![^1]} (aiflow {BuildInfo.Current})", lines[1]);
        Assert.Equal(["✓ git", "✓ gh", "✓ claude", "✓ opencode /opt/oc", "✓ .aiflow/config.json", "✓ review_identity: self",
            "✓ reviewer_model в .aiflow/config.json", "✓ gh авторизован", "✓ метки GitHub: " + string.Join(", ", OnGitHub),
            "✓ agent view (claude agents --json)", $"✓ ветка {BaseBranch} на origin"], lines[2..13]);
        Assert.All(lines[13..], l => Assert.StartsWith("• .aiflow/config.json: ", l, StringComparison.Ordinal));
        Assert.Equal(0, code);
        Assert.Contains(Runner.Calls, c => c.Cmd is ["claude", "agents", "--json", "--cwd", var r] && r == Root);
    }

    [Fact]
    public void MissingLabelsAndBranchFail()
    {
        OnGitHub = [OnGitHub[0]];
        LsRemoteFinds = false;
        var (code, stdout, _) = Run("doctor");
        Assert.Equal(1, code);
        var all = DoctorCommand.LabelNames(Store);
        Assert.Contains("✗ метки GitHub: " + string.Join(", ", all) + " — нет в репозитории: " + string.Join(", ", all.Skip(1))
            + " — aiflow init создаст их", Lines(stdout));
        Assert.Contains($"✗ ветка {BaseBranch} на origin — git push origin {BaseBranch} или поправьте base_branch в .aiflow/config.json", Lines(stdout));
    }

    [Fact]
    public void UnreadableLabelsSayWhy()
    {
        Runner.Answer = call => call.Cmd is ["gh", "label", ..]
            ? RecordingRunner.Result(call, 1, stderr: "HTTP 401: Bad credentials\n")
            : Answer(call);
        var lines = Lines(Run("doctor").Out);
        Assert.Contains("✗ метки GitHub: " + string.Join(", ", OnGitHub) + " — список меток не прочитан: HTTP 401: Bad credentials", lines);
    }

    [Fact]
    public void QuickRunsOnlyPython()
    {
        var (code, stdout, _) = Run("doctor", "--quick");
        Assert.Equal(0, code);
        Assert.Equal(["--version"], Assert.Single(Runner.Args));
        Assert.Equal(PythonPath, Runner.Calls[0].Cmd[0]);
        Assert.Equal("✓ reviewer_model в .aiflow/config.json", Lines(stdout)[^1]);
    }

    [Fact]
    public void PythonMissingOrOld()
    {
        Tools.Remove("python3");
        Tools["py"] = "C:/Windows/py.exe";
        Assert.Equal("✓ python 3.12.1", Lines(Run("doctor", "--quick").Out)[0]);
        Assert.Equal("C:/Windows/py.exe", Runner.Calls[^1].Cmd[0]);
        PythonVersion = "Python 3.9.7";
        var (code, stdout, _) = Run("doctor", "--quick");
        Assert.Equal(1, code);
        Assert.Equal("✗ python 3.9.7 — нужен 3.10+", Lines(stdout)[0]);
        Tools.Remove("py");
        Assert.Equal("✗ python — не найден в PATH", Lines(Run("doctor", "--quick").Out)[0]);
        SetLang("en");
        Assert.Equal("✗ python — not found in PATH", Lines(Run("doctor", "--quick").Out)[0]);
    }

    [Fact]
    public void EngineLineWithoutTheCommandLineAndInEnglish()
    {
        CommandLine = null;
        Assert.Equal($"✓ движок: dotnet — ? (aiflow {BuildInfo.Current})", Lines(Run("doctor", "--quick").Out)[1]);
        CommandLine = ["dotnet", "/opt/aiflow/aiflow.dll"];
        SetLang("en");
        Assert.Equal($"✓ engine: dotnet — /opt/aiflow/aiflow.dll (aiflow {BuildInfo.Current})", Lines(Run("doctor", "--quick").Out)[1]);
    }

    [Fact]
    public void OutsideARepository()
    {
        RepoRoot = () => throw new AiflowError("not a git repository");
        Tools.Remove("claude");
        var (code, stdout, stderr) = Run("doctor");
        Assert.Equal(1, code);
        Assert.Equal(string.Empty, stderr);
        var lines = Lines(stdout);
        Assert.Equal("✗ claude — не найден в PATH", lines[4]);
        Assert.Equal("✗ git-репозиторий — запустите в репозитории", lines[^1]);
        Assert.Equal(7, lines.Count);
    }

    [Fact]
    public void BotIdentityNeedsAToken()
    {
        SetConfig(new() { ["review_identity"] = "bot" });
        Assert.Contains("✗ токен бота — REVIEW_BOT_TOKEN или ~/.config/ai-review/token", Lines(Run("doctor", "--quick").Out));
        Variables["REVIEW_BOT_TOKEN"] = "x";
        Assert.Contains("✓ токен бота", Lines(Run("doctor", "--quick").Out));
        Variables.Remove("REVIEW_BOT_TOKEN");
        Directory.CreateDirectory(Path.Combine(Tmp, ".config", "ai-review"));
        File.WriteAllText(Path.Combine(Tmp, ".config", "ai-review", "token"), "t");
        Assert.Contains("✓ токен бота", Lines(Run("doctor", "--quick").Out));
        SetConfig(new() { ["review_identity"] = "robot" });
        Assert.Contains("✗ review_identity: robot — ожидается self или bot", Lines(Run("doctor", "--quick").Out));
    }

    [Fact]
    public void GhAccountIsSignedInOnlyInTheFullRun()
    {
        SetConfig(new() { ["gh_account"] = "anon-cat" });
        Assert.Contains("✓ gh_account: anon-cat", Lines(Run("doctor", "--quick").Out));
        Assert.Contains("✗ gh_account: anon-cat — gh auth login под anon-cat, затем gh auth switch обратно на прежний аккаунт",
            Lines(Run("doctor").Out));
        SetConfig(new() { ["gh_account"] = "bad login" });
        Assert.Contains("✗ gh_account: bad login — gh auth login под bad login, затем gh auth switch обратно на прежний аккаунт",
            Lines(Run("doctor", "--quick").Out));
    }

    [Fact]
    public void HookPrintsTheFailedQuickChecksAsOneJsonLine()
    {
        Tools.Remove("claude");
        SetConfig(new() { ["reviewer_model"] = string.Empty });
        var (code, stdout, stderr) = Run("doctor", "--hook");
        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Equal("{\"systemMessage\": \"aiflow: среда не готова\\n✗ claude — не найден в PATH\\n"
            + "✗ reviewer_model в .aiflow/config.json — впишите id модели из opencode models\"}\n", stdout);
        Assert.DoesNotContain(Runner.Args, a => a is not ["--version"]); // quick: only the Python check
    }

    [Fact]
    public void HookIsSilentWhenAllIsWellOrTheProjectIsNotSetUp()
    {
        Assert.Equal((0, string.Empty, string.Empty), Run("doctor", "--hook"));
        Tools.Remove("claude");
        File.Delete(Path.Combine(Root, ".aiflow", "config.json"));
        Assert.Equal((0, string.Empty, string.Empty), Run("doctor", "--hook"));
        RepoRoot = () => throw new AiflowError("not a git repository");
        Assert.Equal((0, string.Empty, string.Empty), Run("doctor", "--hook"));
    }

    [Fact]
    public void NotSetUpProjectSaysRunInit()
    {
        File.Delete(Path.Combine(Root, ".aiflow", "config.json"));
        var (code, stdout, _) = Run("doctor");
        Assert.Equal(1, code);
        var lines = Lines(stdout);
        Assert.Contains("✗ .aiflow/config.json — выполните aiflow init", lines);
        Assert.DoesNotContain(lines, l => l.Contains("reviewer_model", StringComparison.Ordinal) || l.Contains("метки", StringComparison.Ordinal));
    }

    private static List<string> Lines(string stdout) => [.. stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)];

    private ProcessResult Answer(RecordedCall call) => call.Cmd switch
    {
        [_, "--version"] => RecordingRunner.Result(call, 0, PythonVersion + "\n"),
        ["gh", "label", "list", ..] => RecordingRunner.Result(call, 0,
            PyJson.Dumps(new JsonArray([.. OnGitHub.Select(n => (JsonNode)new JsonObject { ["name"] = n })]))),
        ["claude", "agents", ..] => RecordingRunner.Result(call, 0, "[]\n"),
        ["git", "ls-remote", ..] => RecordingRunner.Result(call, 0, LsRemoteFinds ? $"abc\trefs/heads/{BaseBranch}\n" : string.Empty),
        [_, "auth", "token", ..] => RecordingRunner.Result(call, 1, stderr: "no account\n"),
        _ => RecordingRunner.Result(call),
    };
}
