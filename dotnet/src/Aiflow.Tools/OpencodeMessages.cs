using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Microsoft.Data.Sqlite;

namespace Aiflow.Tools;

/// <summary>
/// The conversation of an opencode reviewer session, read from opencode's database (<c>opencode_db</c>,
/// <c>opencode_messages</c> of <c>aiflow_usage.py</c>). <c>opencode export</c> does not see every session: it does not
/// find sessions of the new format (<c>session_v2</c>).
/// </summary>
public static class OpencodeMessages
{
    /// <summary><c>opencode_db</c>: <c>$XDG_DATA_HOME/opencode/opencode.db</c>, by default under <c>~/.local/share</c>.</summary>
    public static string Db()
    {
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(data))
        {
            data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }

        return Path.Combine(data, "opencode", "opencode.db");
    }

    /// <summary>
    /// <c>opencode_messages</c>: the session's conversation in the shape of <see cref="Transcripts.Messages"/>, from the
    /// database opened read-only; both schemas (<c>session_message</c>; <c>message</c> with <c>part</c>). → (the last
    /// <paramref name="limit"/> messages, the total, whether the session was found).
    /// </summary>
    public static (List<JsonObject> Messages, int Total, bool Found) Messages(string? sessionId, int limit = 400)
    {
        var db = Db();
        if (string.IsNullOrEmpty(sessionId) || !File.Exists(db))
        {
            return ([], 0, false);
        }

        var output = new List<JsonObject>();
        var found = false;
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = db,
                Mode = SqliteOpenMode.ReadOnly,
                DefaultTimeout = 5,
                Pooling = false,
            };
            using var con = new SqliteConnection(builder.ToString());
            con.Open();
            var tables = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in Query(con, "select name from sqlite_master where type='table'"))
            {
                if (row[0] is string name)
                {
                    tables.Add(name);
                }
            }

            if (tables.Contains("session_message"))
            {
                // the new format: a message with its parts in content
                var rows = Query(con, "select type, time_created, data from session_message where session_id=$s order by seq",
                    ("$s", sessionId));
                found = rows.Count > 0;
                foreach (var row in rows)
                {
                    if (row[0] is not (string kind and ("user" or "assistant")) || Parse(row[2]) is not JsonObject d)
                    {
                        continue;
                    }

                    var at = At(row[1]);
                    var parts = kind == "assistant"
                        ? d["content"] as JsonArray ?? []
                        : [new JsonObject { ["type"] = "text", ["text"] = d["text"]?.DeepClone() }];
                    foreach (var p in parts.OfType<JsonObject>())
                    {
                        Part(output, kind, at, p);
                    }
                }
            }

            if (!found && tables.Contains("message") && tables.Contains("part"))
            {
                // the old format: messages and parts apart
                var messages = Query(con, "select id, time_created, data from message where session_id=$s order by time_created",
                    ("$s", sessionId));
                found = messages.Count > 0;
                foreach (var message in messages)
                {
                    var who = Parse(message[2]) is JsonObject data ? JsonRead.AsString(data["role"]) : null;
                    if (who is not ("user" or "assistant"))
                    {
                        continue;
                    }

                    foreach (var part in Query(con, "select data from part where message_id=$m order by time_created, id",
                        ("$m", message[0])))
                    {
                        if (Parse(part[0]) is JsonObject p)
                        {
                            Part(output, who, At(message[1]), p);
                        }
                    }
                }
            }
        }
        catch (SqliteException)
        {
            return ([], 0, false);
        }

        return (TextTools.Last(output, limit), output.Count, found);
    }

    private static List<object?[]> Query(SqliteConnection con, string sql, params (string Name, object? Value)[] args)
    {
        using var command = con.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in args)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var rows = new List<object?[]>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    // json.loads of a column; text that is not JSON (or not text) is skipped
    private static JsonNode? Parse(object? value) =>
        value is string text && AiflowJson.TryParse(text, out var node) ? node : null;

    // _oc_at: milliseconds → ISO time in UTC, whole seconds; null when it is not a number or out of range
    private static string? At(object? ms)
    {
        long? value = ms switch
        {
            long l => l,
            double d when double.IsFinite(d) && Math.Abs(d) < 9.2e18 => (long)Math.Truncate(d),
            string s when long.TryParse(s.Trim().Replace("_", string.Empty, StringComparison.Ordinal),
                NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
        try
        {
            return value is { } v ? Time.Iso(DateTimeOffset.FromUnixTimeMilliseconds(v)) : null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // _oc_part
    private static void Part(List<JsonObject> output, string who, string? at, JsonObject p)
    {
        var kind = JsonRead.AsString(p["type"]);
        if (kind == "text" && JsonRead.Truthy(p["text"]) && JsonRead.Str(p["text"]).Trim().Length > 0)
        {
            output.Add(new JsonObject { ["who"] = who, ["at"] = at, ["text"] = Transcripts.Cut(JsonRead.Str(p["text"]).Trim()) });
        }
        else if (kind == "tool" && who == "assistant")
        {
            var args = (p["state"] as JsonObject)?["input"] as JsonObject ?? [];
            var name = JsonRead.Str(JsonRead.Or(JsonRead.Or(p["tool"], p["name"]), "?"));
            output.Add(new JsonObject { ["who"] = "tool", ["at"] = at, ["text"] = Transcripts.ToolLine(name, args) });
        }
    }
}
