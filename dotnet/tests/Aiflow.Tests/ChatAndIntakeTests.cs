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
        Assert.Equal(["aiflow", "session-events", sid, "--chat"], argv.ToArray());
        Assert.Equal(Root, cwd);
        Assert.Equal("1", env["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"]);
        Assert.Contains(env.Keys, k => k.Equals("PATH", StringComparison.OrdinalIgnoreCase));

        AttachCode = 0;
        (code, stdout, _) = Run("chat");
        Assert.Equal(0, code);
        Assert.Equal("Подключаюсь к координатору.\n\u001b]0;repo\u0007", stdout);
        Assert.Single(Claude.Launched); // the same coordinator
        Assert.Equal(sid, Attached[^1].Argv[2]);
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
        var sid = argv[2];
        Assert.Equal("codex", Aiflow.Tools.Sessions.HostedSessions.ToolOf(sid));
        Assert.Equal(["aiflow", "session-events", sid, "--chat"], argv.ToArray());
        Assert.Equal(Root, cwd);
        Assert.Single(codex.Turns);

        (code, _, _) = Run("chat");
        Assert.Equal(0, code);
        Assert.Single(codex.Turns); // the same chat: no new session
        Assert.Equal(sid, Attached[^1].Argv[2]);
    }

    [Fact]
    public void SessionEventsPrintTheTurnOfCodexAndOpenNoConversationOfTheCli()
    {
        var codex = new FakeCodex(Root);
        Hosted = codex.Seams;
        var (sid, _) = codex.Cli.Launch(new Aiflow.Tools.Sessions.LaunchSpec { Name = "x", Prompt = "go" });

        var (code, stdout, stderr) = Run("session-events", sid!);

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Contains("> go", stdout);
        Assert.Contains("done", stdout);
        Assert.Empty(Attached); // a holder session has no codex console: the events only
    }

    // a session in a fake holder that stays up after its turn; ask: its first turn waits at this ask
    private (FakeAgentCli Fake, string Sid) HolderSession(string? ask = null, string[]? options = null, System.Text.Json.Nodes.JsonArray? questions = null)
    {
        var fake = new FakeAgentCli(Aiflow.Core.CliTools.CliCatalog.Opencode, Root) { KeepHolder = true, AskNext = ask, AskQuestions = questions };
        fake.AskOptions.AddRange(options ?? []);
        Hosted = fake.Seams;
        var (sid, output) = fake.Cli.Launch(new Aiflow.Tools.Sessions.LaunchSpec { Name = "x", Prompt = "go" });
        Assert.Equal(string.Empty, output);
        return (fake, sid!);
    }

    private static System.Text.Json.Nodes.JsonObject Question(string text, bool multiple, params string[] options) => new()
    {
        ["key"] = text,
        ["header"] = string.Empty,
        ["text"] = text,
        ["options"] = new System.Text.Json.Nodes.JsonArray([.. options.Select(o => (System.Text.Json.Nodes.JsonNode?)o)]),
        ["multiple"] = multiple,
        ["custom"] = true,
    };

    private static string Sent(FakeAgentCli fake) =>
        string.Join('\n', fake.Channel.Select(c => string.Join(' ',
            ((string[])["cmd", "text", "reply"]).Select(k => c[k] is { } v ? AiflowJson.Line(v) : null).OfType<string>())));

    [Fact]
    public void Chat_sends_each_line_and_leaves_the_session_open_at_the_end_of_the_input()
    {
        var (fake, sid) = HolderSession();
        fake.Reply = "второй ответ";

        var (code, stdout, stderr) = RunWithInput("и ещё это\n\n/stop\n", "session-events", sid, "--chat");

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Contains("> go", stdout);
        Assert.Contains("> и ещё это", stdout);
        Assert.Contains("второй ответ", stdout);
        Assert.Equal("\"send\" \"и ещё это\"\n\"interrupt\"", Sent(fake)); // the empty line is nothing
        Assert.True(((Aiflow.Tools.Sessions.HolderCli)fake.Cli).Live(Aiflow.Tools.Sessions.HostedSessions.Read(sid)!));
    }

    [Fact]
    public void Chat_starts_a_closed_session_again_with_the_next_message()
    {
        var (fake, sid) = HolderSession();
        fake.Cli.Stop(sid);
        var turns = fake.Turns.Count;

        var (code, _, _) = RunWithInput("дальше\n", "session-events", sid, "--chat");

        Assert.Equal(0, code);
        Assert.Equal("дальше", JsonRead.AsString(fake.Turns[^1]["prompt"]));
        Assert.Equal(turns + 1, fake.Turns.Count);
    }

    [Theory]
    [InlineData("2", "\"always\"")]
    [InlineData("Once", "\"once\"")]
    [InlineData("сначала тесты", "\"сначала тесты\" \"reject\"")]
    [InlineData("7", "\"7\" \"reject\"")]
    public void Chat_answers_a_permission_by_number_by_name_or_declines_it_with_the_text(string line, string answer)
    {
        var (fake, sid) = HolderSession("permission", ["once", "always", "reject"]);

        var (_, stdout, _) = RunWithInput(line + "\n", "session-events", sid, "--chat");

        Assert.Contains("? rm -rf build\n  1. once\n  2. always\n  3. reject\n", stdout);
        Assert.Equal("\"answer\" " + answer, Sent(fake));
    }

    [Fact]
    public void Chat_asks_several_questions_in_turn_and_sends_the_answers_together()
    {
        var (fake, sid) = HolderSession("question", questions: [Question("База?", false, "Postgres", "SQLite"), Question("Цвет?", false, "red", "blue")]);

        var (_, stdout, _) = RunWithInput("2\nзелёный\n", "session-events", sid, "--chat");

        Assert.Contains("? (1/2) База?\n  1. Postgres\n  2. SQLite\n", stdout);
        Assert.Contains("? (2/2) Цвет?\n  1. red\n  2. blue\n", stdout);
        Assert.Equal("\"answer\" [\"SQLite\", \"зелёный\"]", Sent(fake));
    }

    [Theory]
    [InlineData("1, 3", "\"answer\" [\"a\", \"c\"]")]
    [InlineData("a, другое", "\"answer\" \"a, другое\" []")]
    public void Chat_takes_several_options_of_a_question_that_allows_them(string line, string sent)
    {
        var (fake, sid) = HolderSession("question", questions: [Question("Что?", true, "a", "b", "c")]);

        RunWithInput(line + "\n", "session-events", sid, "--chat");

        Assert.Equal(sent, Sent(fake));
    }

    [Fact]
    public void Chat_after_an_answered_ask_sends_messages_again()
    {
        var (fake, sid) = HolderSession("question", ["a", "b"]);

        RunWithInput("1\n2\n", "session-events", sid, "--chat");

        Assert.Equal("\"answer\" [\"a\"]\n\"send\" \"2\"", Sent(fake));
    }

    [Fact]
    public void Chat_with_a_reviewer_is_refused_and_its_view_stays_read_only()
    {
        var (fake, sid) = HolderSession();
        Aiflow.Tools.Sessions.HostedSessions.Update(sid, r => r["launch_fixed"] = true);

        var (code, _, stderr) = RunWithInput("привет\n", "session-events", sid, "--chat");

        Assert.Equal(1, code);
        Assert.Contains("--follow", stderr);
        Assert.Empty(fake.Channel);
    }

    [Fact]
    public void SessionViewOfAnOlderQwenSessionShowsItsLogAndOpensNoConversationOfTheCli()
    {
        Hosted = new FakeAgentCli(Aiflow.Core.CliTools.CliCatalog.Qwen, Root).Seams;
        const string Sid = "qwen-0a1b2c3d";
        Aiflow.Tools.Sessions.HostedSessions.Write(new System.Text.Json.Nodes.JsonObject
        {
            ["sid"] = Sid,
            ["tool"] = "qwen",
            ["root"] = Root,
            ["cwd"] = Root,
            ["status"] = "idle",
            ["thread_id"] = "chat-1",
        });
        File.WriteAllText(Aiflow.Tools.Sessions.HostedSessions.EventLog(Sid),
            """{"type":"assistant","message":{"content":[{"type":"text","text":"old answer"}]}}""" + "\n");

        var (code, stdout, _) = Run("session-view", Sid);

        Assert.Equal(1, code);
        Assert.Contains("old answer", stdout);
        Assert.Contains("Разговор CLI открыть нельзя", stdout);
        Assert.Empty(Attached);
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
        Assert.Contains("aiflow search", stdout, StringComparison.Ordinal); // a question about past work is not a task
        Assert.Equal((1, string.Empty, "aiflow: запустите aiflow внутри git-репозитория\n"), Run("status", "--intake-rules"));
    }
}
