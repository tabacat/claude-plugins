using System.Text;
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
        var install = Path.Combine(Tmp, "cache", "aiflow", "1.2.3");
        Directory.CreateDirectory(Path.Combine(install, "skills", "intake"));
        File.WriteAllText(Path.Combine(install, "skills", "intake", "SKILL.md"),
            "---\r\nname: intake\r\ndescription: x\r\n---\r\nЗадачи:\r\n\r\n$ARGUMENTS\r\n---\r\nконец\r\n", new UTF8Encoding(false));
        Assert.Equal("Задачи:\n\n(the user's last message in this chat)\n---\nконец\n",
            IntakeRulesCommand.Text(Path.Combine(install, "scripts", "aiflow.py")));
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
        Assert.False(stdout.StartsWith("---", StringComparison.Ordinal));
        Assert.DoesNotContain("$ARGUMENTS", stdout, StringComparison.Ordinal);
        Assert.Contains("(the user's last message in this chat)", stdout, StringComparison.Ordinal);
        Assert.Equal((1, string.Empty, "aiflow: запустите aiflow внутри git-репозитория\n"), Run("status", "--intake-rules"));
    }
}
