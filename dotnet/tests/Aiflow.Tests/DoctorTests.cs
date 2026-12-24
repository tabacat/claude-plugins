using System.Text.Json.Nodes;
using Aiflow.Commands;
using Aiflow.Core;
using Aiflow.Testing;

namespace Aiflow.Tests;

/// <summary><c>aiflow doctor</c>: the checks, <c>--quick</c>, <c>--hook</c>, the engine line, outside a repository.</summary>
public sealed class DoctorTests : CliCase
{
    public DoctorTests()
    {
        foreach (var tool in (string[])["git", "gh", "claude"])
        {
            Tools[tool] = "/usr/bin/" + tool;
        }

        // opencode from the aiflow home, not from this machine
        Directory.CreateDirectory(Env.AiflowHome);
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "config.json"), new JsonObject { ["opencode"] = "oc" });
        Tools["oc"] = "/opt/oc";
        // no ~/.config/ai-review/token in this home
        Variables["HOME"] = Tmp;
        Variables["USERPROFILE"] = Tmp;
        SetConfig(new() { ["reviewer_model"] = "deepseek/deepseek-chat" });
        OnGitHub = [.. DoctorCommand.LabelNames(Store)];
        BaseBranch = JsonRead.Str(Store.Config()["base_branch"]);
        GhAccount.ForgetTokens();
        Runner.Answer = Answer;
    }

    private List<string> OnGitHub { get; set; } = [];

    private string BaseBranch { get; }

    private bool LsRemoteFinds { get; set; } = true;

    private const string Min = Aiflow.Tools.Sessions.ClaudeHolderCli.MinVersion;

    private string ClaudeVersion { get; set; } = Min + " (Claude Code)\n";

    [Fact]
    public void EverythingInPlacePasses()
    {
        var (code, stdout, stderr) = Run("doctor");
        Assert.Equal(string.Empty, stderr);
        var lines = Lines(stdout);
        Assert.Equal($"✓ движок: dotnet — {CommandLine![^1]} (aiflow {BuildInfo.Current})", lines[0]);
        Assert.Equal(["✓ git", "✓ gh", "✓ claude", "✓ opencode /opt/oc", "✓ .aiflow/config.json", "✓ review_identity: self",
            "✓ reviewer_tool: opencode", "✓ reviewer_model в .aiflow/config.json", "✓ gh авторизован",
            "✓ метки GitHub: " + string.Join(", ", OnGitHub), $"✓ Claude Code {Min} или новее", $"✓ ветка {BaseBranch} на origin"],
            lines[1..13]);
        Assert.DoesNotContain(lines, l => l.Contains("python", StringComparison.OrdinalIgnoreCase));
        Assert.All(lines[13..], l => Assert.StartsWith("• .aiflow/config.json: ", l, StringComparison.Ordinal));
        Assert.Equal(0, code);
    }

    [Theory]
    [InlineData("2.1.3 (Claude Code)\n", "найден 2.1.3")]
    [InlineData("", "claude --version не ответил")]
    public void ClaudeCodeThatIsTooOldForTheHolderFails(string answer, string why)
    {
        ClaudeVersion = answer;
        var (code, stdout, _) = Run("doctor");
        Assert.Equal(1, code);
        Assert.Contains($"✗ Claude Code {Min} или новее — {why}; claude update", Lines(stdout));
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
    public void TheBaseBranchIsLookedUpAsAFullRef()
    {
        Run("doctor");
        Assert.Contains(Runner.Args, a => a.SequenceEqual(["ls-remote", "--heads", "origin", $"refs/heads/{BaseBranch}"]));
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
    public void QuickRunsNoProcess()
    {
        var (code, stdout, _) = Run("doctor", "--quick");
        Assert.Equal(0, code);
        Assert.Empty(Runner.Calls);
        Assert.Equal("✓ reviewer_model в .aiflow/config.json", Lines(stdout)[^1]);
    }

    [Fact]
    public void OpencodeReviewerWithoutAModelRunsItsDefaultAndPasses()
    {
        SetConfig(new() { ["reviewer_model"] = string.Empty });
        var (code, stdout, _) = Run("doctor", "--quick");
        Assert.Equal(0, code);
        Assert.Equal("✓ reviewer_model не задан: ревьюер возьмёт модель OpenCode по умолчанию", Lines(stdout)[^1]);
        Assert.Equal((0, string.Empty, string.Empty), Run("doctor", "--hook"));
    }

    [Fact]
    public void ReviewerOnAnotherCliIsLookedUpAndNeedsNoModel()
    {
        SetConfig(new() { ["reviewer_tool"] = "codex", ["reviewer_model"] = string.Empty });
        var lines = Lines(Run("doctor", "--quick").Out);
        Assert.Contains("✗ reviewer_tool: codex — Codex не найден: поставьте его или выберите другой инструмент ревьюера в настройках проекта", lines);
        Assert.DoesNotContain(lines, l => l.Contains("reviewer_model", StringComparison.Ordinal));

        Tools["codex"] = "/usr/bin/codex";
        var (code, stdout, _) = Run("doctor", "--quick");
        Assert.Equal(0, code);
        Assert.Equal("✓ reviewer_tool: codex", Lines(stdout)[^1]);
        Assert.Empty(Runner.Calls); // a lookup, no process

        SetConfig(new() { ["reviewer_tool"] = "custom-nope" });
        Assert.Contains("✗ reviewer_tool: custom-nope — нет такого CLI: выберите инструмент ревьюера в настройках проекта",
            Lines(Run("doctor", "--quick").Out));
    }

    [Fact]
    public void EngineLineWithoutTheCommandLineAndInEnglish()
    {
        CommandLine = null;
        Assert.Equal($"✓ движок: dotnet — ? (aiflow {BuildInfo.Current})", Lines(Run("doctor", "--quick").Out)[0]);
        CommandLine = ["dotnet", "/opt/aiflow/aiflow.dll"];
        SetLang("en");
        Assert.Equal($"✓ engine: dotnet — /opt/aiflow/aiflow.dll (aiflow {BuildInfo.Current})", Lines(Run("doctor", "--quick").Out)[0]);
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
        Assert.Equal("✗ claude — не найден в PATH", lines[3]);
        Assert.Equal("✗ git-репозиторий — запустите в репозитории", lines[^1]);
        Assert.Equal(6, lines.Count);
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
        SetConfig(new() { ["review_identity"] = "robot" });
        var (code, stdout, stderr) = Run("doctor", "--hook");
        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Equal("{\"systemMessage\": \"aiflow: среда не готова\\n✗ claude — не найден в PATH\\n"
            + "✗ review_identity: robot — ожидается self или bot\"}\n", stdout);
        Assert.Empty(Runner.Calls); // quick: no process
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
        ["gh", "label", "list", ..] => RecordingRunner.Result(call, 0,
            AiflowJson.Dumps(new JsonArray([.. OnGitHub.Select(n => (JsonNode)new JsonObject { ["name"] = n })]))),
        ["claude", "--version"] => RecordingRunner.Result(call, 0, ClaudeVersion),
        ["git", "ls-remote", ..] => RecordingRunner.Result(call, 0, LsRemoteFinds ? $"abc\trefs/heads/{BaseBranch}\n" : string.Empty),
        [_, "auth", "token", ..] => RecordingRunner.Result(call, 1, stderr: "no account\n"),
        _ => RecordingRunner.Result(call),
    };
}
