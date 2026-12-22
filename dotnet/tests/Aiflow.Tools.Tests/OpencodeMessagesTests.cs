using Microsoft.Data.Sqlite;

namespace Aiflow.Tools.Tests;

/// <summary><c>test_session_list.OpencodeMessages</c>: the reviewer's conversation from opencode's database, both schemas.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class OpencodeMessagesTests : IDisposable
{
    private readonly TempEnv _env = new();

    public void Dispose() => _env.Dispose();

    [Fact]
    public void NewFormat()
    {
        Exec(
            "create table session_message (session_id text, seq integer, type text, time_created integer, data text)",
            ("ses_1", "user", """{"text": "Review PR #1"}"""),
            ("ses_1", "assistant", """
                {"content": [{"type": "reasoning", "text": "secret"},
                             {"type": "tool", "tool": "execute", "state": {"input": {"code": "tools.shell({command: 'gh pr diff 1'})"}}},
                             {"type": "text", "text": "{\"verdict\": \"ok\"}"}]}
                """),
            ("ses_1", "idle", "{}"));
        var (messages, total, found) = OpencodeMessages.Messages("ses_1");
        Assert.True(found);
        Assert.Equal(["user", "tool", "assistant"], messages.Select(m => (string)m["who"]!));
        Assert.Contains("gh pr diff 1", (string)messages[1]["text"]!);
        Assert.Equal(3, total);
        Assert.Equal("2026-12-08T17:01:24+00:00", (string)messages[0]["at"]!);
    }

    [Fact]
    public void OldFormat()
    {
        using (var con = Open())
        {
            Run(con, "create table message (id text, session_id text, time_created integer, data text)");
            Run(con, "create table part (id text, message_id text, time_created integer, data text)");
            Run(con, """insert into message values ('m1', 'ses_2', 1, '{"role": "user"}'), ('m2', 'ses_2', 2, '{"role": "assistant"}')""");
            Run(con, """
                insert into part values ('p1', 'm1', 1, '{"type": "text", "text": "Review"}'),
                ('p2', 'm2', 2, '{"type": "tool", "tool": "bash", "state": {"input": {"command": "gh pr view 35"}}}')
                """);
        }

        var (messages, total, found) = OpencodeMessages.Messages("ses_2");
        Assert.True(found);
        Assert.Equal(2, total);
        Assert.Equal([("user", "Review"), ("tool", "bash: gh pr view 35")],
            messages.Select(m => ((string)m["who"]!, (string)m["text"]!)));
    }

    [Fact]
    public void UnknownSession()
    {
        Assert.Equal(([], 0, false), Unpack(OpencodeMessages.Messages("ses_none")));
        Exec("create table session_message (session_id text, seq integer, type text, time_created integer, data text)");
        Assert.Equal(([], 0, false), Unpack(OpencodeMessages.Messages("ses_none")));
    }

    private static (string[], int, bool) Unpack((List<System.Text.Json.Nodes.JsonObject> Messages, int Total, bool Found) r) =>
        ([.. r.Messages.Select(m => AiflowJson.Line(m))], r.Total, r.Found);

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OpencodeMessages.Db())!);
        var con = new SqliteConnection($"Data Source={OpencodeMessages.Db()};Pooling=False");
        con.Open();
        return con;
    }

    private void Exec(string create, params (string Session, string Type, string Data)[] rows)
    {
        using var con = Open();
        Run(con, create);
        for (var i = 0; i < rows.Length; i++)
        {
            using var insert = con.CreateCommand();
            insert.CommandText = "insert into session_message values ($s, $n, $t, $at, $d)";
            insert.Parameters.AddWithValue("$s", rows[i].Session);
            insert.Parameters.AddWithValue("$n", i);
            insert.Parameters.AddWithValue("$t", rows[i].Type);
            insert.Parameters.AddWithValue("$at", 1796749284988L + i);
            insert.Parameters.AddWithValue("$d", rows[i].Data);
            insert.ExecuteNonQuery();
        }
    }

    private static void Run(SqliteConnection con, string sql)
    {
        using var command = con.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
