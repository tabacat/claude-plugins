using Aiflow.Commands;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary><c>aiflow chat</c>, <c>aiflow intake-rules</c> and <c>aiflow status --intake-rules</c>.</summary>
public sealed class ChatAndIntakeTests : CliCase
{
    [Fact]
    public void ChatStartsTheCoordinatorAndAttaches()
    {
        AttachCode = 7;
        var (code, stdout, stderr) = Run("chat");
        Assert.Equal((7, string.Empty), (code, stderr));
        Assert.Equal("Запустил координатора.\n\u001b]0;repo\u0007", stdout);
        var (argv, cwd, env) = Assert.Single(Attached);
        Assert.Single(Claude.Launched);
        var sid = Assert.Single(Claude.Sessions).Key;
        Assert.Equal(["claude", "attach", sid], argv.ToArray());
        Assert.Equal(Root, cwd);
        Assert.Equal("1", env["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"]);
        Assert.Contains(env.Keys, k => k.Equals("PATH", StringComparison.OrdinalIgnoreCase));

        AttachCode = 0;
        (code, stdout, _) = Run("chat");
        Assert.Equal(0, code);
        Assert.Equal("Подключаюсь к координатору.\n\u001b]0;repo\u0007", stdout);
        Assert.Single(Claude.Launched); // the same coordinator
        Assert.Equal(sid, Attached[^1].Argv[^1]);
    }

    [Fact]
    public void ChatOnCodexAttachesTheConsoleOfTheHostedSession()
    {
        var codex = new FakeCodex(Root);
        Hosted = codex.Seams;
        Store.SetConfig("coordinator_tool", "codex");

        var (code, _, stderr) = Run("chat");

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Empty(Claude.Launched);
        var (argv, cwd, _) = Assert.Single(Attached);
        var sid = argv[^1];
        Assert.Equal("codex", Aiflow.Tools.Sessions.HostedSessions.ToolOf(sid));
        Assert.Equal(["aiflow", "session-view", sid], argv.ToArray());
        Assert.Equal(Root, cwd);
        Assert.Single(codex.Turns);

        (code, _, _) = Run("chat");
        Assert.Equal(0, code);
        Assert.Single(codex.Turns); // the same chat: no new session
        Assert.Equal(sid, Attached[^1].Argv[^1]);
    }

    [Fact]
    public void SessionViewOpensTheConversationOfCodexAfterTheTurn()
    {
        var codex = new FakeCodex(Root);
        Hosted = codex.Seams;
        var (sid, _) = codex.Cli.Launch(new Aiflow.Tools.Sessions.LaunchSpec { Name = "x", Prompt = "go" });

        var (code, stdout, stderr) = Run("session-view", sid!);

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Contains("done", stdout); // the turn that ran, then the conversation
        var (argv, cwd, env) = Assert.Single(Attached);
        Assert.Equal(["/fake/bin/codex", "resume", $"thread-{sid}", "-C", Root], argv.Take(5));
        Assert.Equal((Root, sid), (cwd, env["AIFLOW_SESSION"]));
        Assert.False(File.Exists(Aiflow.Tools.Sessions.HostedSessions.ViewMarker(sid!)));
    }

    [Fact]
    public void SessionViewOpensTheConversationOfQwenWithItsSettingsAfterTheTurn()
    {
        var qwen = new FakeAgentCli(Aiflow.Core.CliTools.CliCatalog.Qwen, Root);
        Hosted = qwen.Seams;
        var (sid, _) = qwen.Cli.Launch(new Aiflow.Tools.Sessions.LaunchSpec { Name = "x", Prompt = "go" });

        var (code, stdout, stderr) = Run("session-view", sid!);

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Contains("done", stdout);
        var (argv, cwd, env) = Assert.Single(Attached);
        var args = argv.ToList();
        Assert.EndsWith("qwen", args[0]);
        Assert.DoesNotContain("-p", args); // the interactive conversation, not a turn
        Assert.Equal($"thread-{sid}", args[args.IndexOf("--resume") + 1]);
        Assert.Equal((Root, sid), (cwd, env["AIFLOW_SESSION"]));
        Assert.Equal(Path.Combine(Aiflow.Tools.Sessions.HostedSessions.JobDir(sid!), "settings.json"),
            env[Aiflow.Tools.Sessions.QwenCli.SettingsVariable]);
    }

    [Fact]
    public void SessionViewPrintsTheChunkedReplyOfAntigravityAndOpensItsConversation()
    {
        var agy = new FakeAgentCli(Aiflow.Core.CliTools.CliCatalog.Antigravity, Root) { Reply = "готово целиком" };
        Hosted = agy.Seams;
        var (sid, _) = agy.Cli.Launch(new Aiflow.Tools.Sessions.LaunchSpec { Name = "x", Prompt = "go" });

        var (code, stdout, stderr) = Run("session-view", sid!);

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Contains("готово целиком", stdout); // the chunks of one step make one message
        var (argv, cwd, env) = Assert.Single(Attached);
        var args = argv.ToList();
        Assert.Equal("/fake/bin/agy", args[0]);
        Assert.DoesNotContain("-p", args);
        Assert.Equal($"thread-{sid}", args[args.IndexOf("--conversation") + 1]);
        Assert.Equal((Root, sid), (cwd, env["AIFLOW_SESSION"]));
    }

    [Fact]
    public void SessionViewOfASessionWithoutAThreadSaysSoAndOpensNothing()
    {
        Hosted = new FakeCodex(Root).Seams;
        const string Sid = "codex-0a1b2c3d";
        Aiflow.Tools.Sessions.HostedSessions.Write(new System.Text.Json.Nodes.JsonObject
        {
            ["sid"] = Sid,
            ["tool"] = "codex",
            ["root"] = Root,
            ["cwd"] = Root,
            ["status"] = "idle",
        });

        var (code, stdout, _) = Run("session-view", Sid);

        Assert.Equal(1, code);
        Assert.Contains("ещё нет разговора", stdout);
        Assert.Empty(Attached);
    }

    [Fact]
    public void ChatNeedsAnInitializedRepository()
    {
        File.Delete(Path.Combine(Root, ".aiflow", "config.json"));
        Assert.Equal((1, string.Empty, "aiflow: репозиторий не инициализирован: aiflow init\n"), Run("chat"));
        Assert.Empty(Attached);
        RepoRoot = () => throw new AiflowError("not a git repository");
        Assert.Equal((1, string.Empty, "aiflow: запустите aiflow внутри git-репозитория\n"), Run("chat"));
    }

    [Fact]
    public void IntakeRulesWithoutTheFrontMatter()
    {
        var skill = "---\r\nname: intake\r\ndescription: x\r\n---\r\nЗадачи:\r\n\r\n$ARGUMENTS\r\n---\r\nконец\r\n";
        Assert.Equal("Задачи:\n\n(the user's last message in this chat)\n---\nконец\n", IntakeRulesCommand.Text(skill));
    }

    [Fact]
    public void IntakeRulesRunOutsideARepositoryAndStatusNeedsOne()
    {
        var skill = File.ReadAllText(Path.Combine(RepoPaths.Root, "plugins", "aiflow", "skills", "intake", "SKILL.md"));
        Assert.StartsWith("---", skill, StringComparison.Ordinal);
        Assert.Contains("$ARGUMENTS", skill, StringComparison.Ordinal);
        RepoRoot = () => throw new AiflowError("not a git repository");
        var (code, stdout, stderr) = Run("intake-rules");
        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Equal(IntakeRulesCommand.Text(skill), stdout); // the built-in text is the plugin's skill
        Assert.False(stdout.StartsWith("---", StringComparison.Ordinal));
        Assert.DoesNotContain("$ARGUMENTS", stdout, StringComparison.Ordinal);
        Assert.Contains("(the user's last message in this chat)", stdout, StringComparison.Ordinal);
        Assert.Equal((1, string.Empty, "aiflow: запустите aiflow внутри git-репозитория\n"), Run("status", "--intake-rules"));
    }
}
