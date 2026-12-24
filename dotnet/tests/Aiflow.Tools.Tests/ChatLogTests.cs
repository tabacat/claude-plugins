using Aiflow.Testing;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>The messages of a session for the search index: their authors, times and numbers.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class ChatLogTests : IDisposable
{
    private const string Hosted = "claude-0a1b2c3d";
    private const string Codex = "codex-0a1b2c3d";
    private const string Uuid = "11111111-2222-3333-4444-555555555555";

    private readonly TempEnv _env = new();

    public void Dispose() => _env.Dispose();

    [Fact]
    public void The_unified_log_names_the_author_of_each_message()
    {
        Log(Hosted,
            """{"v":1,"seq":1,"at":"2026-01-02T10:00:00Z","turn":1,"kind":"user","source":"queue","text":"Write the plan"}""",
            """{"v":1,"seq":2,"at":"2026-01-02T10:00:05Z","turn":1,"kind":"tool","id":"t1","name":"Read","input":"secret.txt"}""",
            """{"v":1,"seq":3,"at":"2026-01-02T10:00:10Z","turn":1,"kind":"text","id":"m1","text":"The export"}""",
            """{"v":1,"seq":4,"at":"2026-01-02T10:00:11Z","turn":1,"kind":"text","id":"m1","text":"The export is ready"}""",
            """{"v":1,"seq":5,"at":"2026-01-02T10:01:00Z","turn":1,"kind":"ask","id":"a1","ask_kind":"question","question":"Which separator?","options":[{"label":"Comma"},{"label":"Tab"}]}""",
            """{"v":1,"seq":6,"at":"2026-01-02T10:02:00Z","turn":1,"kind":"answer","ask_id":"a1","reply":"Tab"}""",
            """{"v":1,"seq":7,"at":"2026-01-02T10:03:00Z","turn":1,"kind":"ask","id":"a2","ask_kind":"permission","question":"Run rm?"}""",
            """{"v":1,"seq":8,"at":"2026-01-02T10:03:01Z","turn":1,"kind":"answer","ask_id":"a2","reply":"allow"}""",
            """{"v":1,"seq":9,"at":"2026-01-02T10:04:00Z","turn":2,"kind":"user","source":"panel","text":"Add a header line"}""");

        Assert.Equal(
            [
                new ChatMessage(1, "2026-01-02T10:00:00Z", ChatAuthor.Queue, "Write the plan"),
                new ChatMessage(3, "2026-01-02T10:00:10Z", ChatAuthor.Agent, "The export is ready"),
                new ChatMessage(5, "2026-01-02T10:01:00Z", ChatAuthor.Agent, "Which separator? [Comma / Tab]"),
                new ChatMessage(6, "2026-01-02T10:02:00Z", ChatAuthor.Person, "Tab"),
                new ChatMessage(9, "2026-01-02T10:04:00Z", ChatAuthor.Person, "Add a header line"),
            ],
            ChatLog.Messages(Hosted));
    }

    [Fact]
    public void In_a_log_without_authors_only_the_first_message_is_of_the_queue()
    {
        _env.Transcript(Uuid + ".jsonl", string.Join('\n',
            """{"type":"user","timestamp":"2026-01-02T10:00:00Z","message":{"content":"Write the plan"}}""",
            """{"type":"assistant","timestamp":"2026-01-02T10:00:10Z","message":{"content":[{"type":"text","text":"Done"},{"type":"tool_use","name":"Bash","input":{"command":"ls"}}]}}""",
            """{"type":"user","isMeta":true,"timestamp":"2026-01-02T10:00:20Z","message":{"content":"meta"}}""",
            """{"type":"assistant","isSidechain":true,"timestamp":"2026-01-02T10:00:21Z","message":{"content":"subagent"}}""",
            """{"type":"user","timestamp":"2026-01-02T10:00:22Z","origin":{"kind":"task-notification"},"message":{"content":"a task ended"}}""",
            """{"type":"user","timestamp":"2026-01-02T10:00:23Z","message":{"content":[{"type":"tool_result","content":"files"}]}}""",
            """{"type":"user","timestamp":"2026-01-02T10:00:24Z","toolUseResult":{"answers":{"Which format?":["CSV","JSON"]}},"message":{"content":[{"type":"tool_result","content":"x"}]}}""",
            """{"type":"user","timestamp":"2026-01-02T10:00:25Z","message":{"content":"<command-name>/amend</command-name><command-args>with a header</command-args>"}}""",
            string.Empty));

        var messages = ChatLog.Messages(Uuid);

        Assert.Equal([(1, ChatAuthor.Queue, "Write the plan"), (2, ChatAuthor.Agent, "Done"), (7, ChatAuthor.Person, "CSV, JSON"), (8, ChatAuthor.Person, "with a header")],
            messages.Select(m => (m.N, m.Author, m.Text)));
        Assert.Equal(ChatAuthor.Person, ChatLog.Messages(Uuid, coordinator: true)[0].Author); // a coordinator chat has no prompt
    }

    [Fact]
    public void A_log_of_an_older_CLI_takes_the_time_of_the_turn()
    {
        Log(Codex,
            """{"aiflow":"turn","prompt":"Write the plan","prompt_at":"2026-01-02T10:00:00+00:00"}""",
            """{"type":"item.completed","item":{"id":"1","type":"agent_message","text":"The plan is ready"}}""",
            """{"aiflow":"turn","prompt":"Add a test","prompt_at":"2026-01-02T11:00:00+00:00"}""",
            """{"type":"item.completed","item":{"id":"2","type":"agent_message","text":"Added"}}""");

        Assert.Equal(
            [
                (ChatAuthor.Queue, "2026-01-02T10:00:00+00:00", "Write the plan"), (ChatAuthor.Agent, "2026-01-02T10:00:00+00:00", "The plan is ready"),
                (ChatAuthor.Person, "2026-01-02T11:00:00+00:00", "Add a test"), (ChatAuthor.Agent, "2026-01-02T11:00:00+00:00", "Added"),
            ],
            ChatLog.Messages(Codex).Select(m => (m.Author, m.At, m.Text)));
    }

    [Fact]
    public void The_key_changes_with_the_log_and_a_missing_log_has_none()
    {
        Assert.Null(ChatLog.State(Hosted));
        Assert.Empty(ChatLog.Messages(Hosted));
        Log(Hosted, """{"v":1,"seq":1,"at":"2026-01-02T10:00:00Z","turn":1,"kind":"text","text":"one"}""");
        var first = ChatLog.State(Hosted)!.Value.Key;

        File.AppendAllText(HostedSessions.EventLog(Hosted), """{"v":1,"seq":2,"at":"2026-01-02T10:00:00Z","turn":1,"kind":"text","text":"two"}""" + "\n");

        Assert.NotEqual(first, ChatLog.State(Hosted)!.Value.Key);
    }

    private static void Log(string sid, params string[] lines)
    {
        var path = HostedSessions.EventLog(sid);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join('\n', lines) + "\n");
    }
}
