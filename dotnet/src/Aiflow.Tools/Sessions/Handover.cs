using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// The conversation of a session that the user moved to another CLI, for the new session: no CLI reads the conversation
/// of another one, so it goes as text. <c>conversation.md</c> in the job folder of the new session has all of it; its
/// record names the file in <c>handover</c>, <c>{ from, path }</c>, and the first message carries the end of the text as
/// its note. The field goes when the agent has answered: until then each start of a holder carries the note again.
/// </summary>
public static class Handover
{
    public const string Field = "handover";

    public const string FileName = "conversation.md";

    /// <summary>The characters of the conversation that the first message carries; the agent reads the rest in the file.</summary>
    public const int NoteChars = 60_000;

    private const int TitleChars = 300;

    // the note begins with it: a message that waits since a start that failed has it already
    private const string Head = "[aiflow] Another agent led this chat before you.";

    /// <summary>
    /// Writes the conversation of the session of <paramref name="old"/> into the job folder of <paramref name="sid"/>;
    /// returns the field of its record, null when there is nothing to tell.
    /// </summary>
    public static JsonObject? Write(JsonObject old, string sid, string? home)
    {
        var from = JsonRead.Str(old["sid"]);
        // the old session was itself a moved one: its file has what was said before it
        var before = Read(Path.Combine(HostedSessions.JobDir(from, home), FileName)) ?? string.Empty;
        var own = Text(old, HostedSessions.Events(from, home));
        var text = string.Join("\n\n", new[] { before.Trim(), own }.Where(t => t.Length > 0));
        if (text.Length == 0)
        {
            return null;
        }

        var folder = HostedSessions.JobDir(sid, home);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName);
        File.WriteAllText(path, text + "\n");
        return new JsonObject { ["from"] = from, ["path"] = path };
    }

    /// <summary>
    /// The messages of the user and of the queue, the texts of the agent, the questions with their answers, the plan and
    /// one line for each tool call, without its output. What the agent was made to forget is left out. Empty: nobody has
    /// said anything.
    /// </summary>
    public static string Text(JsonObject record, IEnumerable<JsonObject> events)
    {
        var log = HolderEvents.Latest(events);
        var forgotten = Forgotten(log);
        var parts = new List<(string Who, string Text)>();
        void Add(string who, string? text)
        {
            if (text?.Trim() is { Length: > 0 } said)
            {
                parts.Add((who, said));
            }
        }

        // the lines from before the holder are in the format of the CLI
        var legacy = HostedEvents.For(JsonRead.AsString(record["tool"]), JsonRead.AsString(record["session_re"]));
        void Old(IEnumerable<HostedLine> lines)
        {
            foreach (var line in lines)
            {
                Add(line.Who == "user" ? "User" : "Agent", line.Who == "tool" && line.Talk is { } call ? "- " + OneLine(call) : line.Talk);
            }
        }

        foreach (var e in log)
        {
            if (!MixedEvents.Unified(e))
            {
                Old(legacy.Feed(e));
                continue;
            }

            Old(legacy.Flush());
            if (JsonRead.Int(e["turn"]) is { } turn && forgotten.Contains(turn))
            {
                continue;
            }

            switch (JsonRead.AsString(e["kind"]))
            {
                case "user":
                    Add(JsonRead.AsString(e["source"]) == "queue" ? "Queue" : "User", JsonRead.AsString(e["text"]));
                    break;
                case "text":
                    Add("Agent", JsonRead.AsString(e["text"]));
                    break;
                case "tool":
                    Add("Agent", Tool(e));
                    break;
                case "ask":
                    Add("Agent", Ask(e));
                    break;
                case "answer":
                    Add("User", Answer(e));
                    break;
                case "plan":
                    Add("Agent", Plan(e));
                    break;
            }
        }

        Old(legacy.Flush());
        if (parts.Count == 0)
        {
            return string.Empty;
        }

        var tool = JsonRead.Str(record["tool"]);
        var output = new StringBuilder($"# {CliCatalog.Find(tool)?.Name ?? tool}, session {JsonRead.Str(record["sid"])}");
        string? last = null;
        var list = false;
        foreach (var (who, text) in parts)
        {
            var line = text.StartsWith("- ", StringComparison.Ordinal) && !text.Contains('\n');
            if (who != last)
            {
                output.Append("\n\n## ").Append(who);
            }

            output.Append(who == last && list && line ? "\n" : "\n\n").Append(text);
            (last, list) = (who, line);
        }

        return output.ToString();
    }

    /// <summary>
    /// Before a start of a holder: the first of its <paramref name="messages"/> takes the conversation along while the
    /// agent does not know it. Once it has answered, the field goes from the record.
    /// </summary>
    public static void Attach(JsonObject record, List<PendingMessage> messages, string? home)
    {
        if (record[Field] is not JsonObject handover || messages.Count == 0)
        {
            return;
        }

        if (!Due(record, home, messages.Select(m => m.Edits).FirstOrDefault(e => e?.Ref is not null)?.Turn))
        {
            record.Remove(Field);
            return;
        }

        if (messages.Exists(m => m.Note?.Contains(Head, StringComparison.Ordinal) == true)
            || JsonRead.AsString(handover["path"]) is not { } path || Read(path) is not { } text)
        {
            return;
        }

        var note = Note(JsonRead.Str(handover["from"]), path, text.Trim());
        messages[0] = messages[0] with { Note = messages[0].Note is { } own ? note + "\n\n" + own : note };
    }

    /// <summary>
    /// The agent has not answered yet, so it does not know the conversation that the session of <paramref name="record"/>
    /// goes on with. <paramref name="replaced"/>: the turn that the next message makes it forget, with all after it.
    /// </summary>
    public static bool Due(JsonObject record, string? home, long? replaced = null)
    {
        if (record[Field] is not JsonObject)
        {
            return false;
        }

        var log = HostedSessions.Events(JsonRead.Str(record["sid"]), home).ToList();
        var forgotten = Forgotten(log);
        return !log.Exists(e => JsonRead.AsString(e["kind"]) is "text" or "tool"
            && JsonRead.Int(e["turn"]) is { } turn && !forgotten.Contains(turn) && (replaced is null || turn < replaced));
    }

    // the turns that the agent was made to forget: each one from the replaced turn up to the turn in its place
    private static HashSet<long> Forgotten(IEnumerable<JsonObject> events)
    {
        var turns = new HashSet<long>();
        foreach (var e in events)
        {
            if (JsonRead.AsString(e["kind"]) == "turn_start" && JsonRead.Truthy(e["rewound"])
                && JsonRead.Int(e["replaces"]) is { } from && JsonRead.Int(e["turn"]) is { } to)
            {
                for (var turn = from; turn < to; turn++)
                {
                    turns.Add(turn);
                }
            }
        }

        return turns;
    }

    private static string Note(string from, string path, string text)
    {
        var tool = HostedSessions.ToolOf(from);
        var name = CliCatalog.Find(tool ?? string.Empty)?.Name ?? tool;
        var cut = text.Length > NoteChars;
        if (cut)
        {
            text = text[^NoteChars..];
            text = text[(text.IndexOf('\n') + 1)..]; // from the start of a line
        }

        return $"{Head} It was {name}; the user moved the chat to you, and the message above is the first one for you. "
            + "Go on from where the chat stands: do not greet and do not do again what is done. The files and the git state are as that "
            + "agent left them. The output of its commands and the contents of the files that it read are not here: read again what you need.\n"
            + (cut ? $"The end of the conversation is below; all of it is in {path}." : $"The conversation is below, and in {path}.")
            + $"\n\n<conversation>\n{text}\n</conversation>";
    }

    private static string Tool(JsonObject e)
    {
        var name = JsonRead.Str(e["name"]);
        var title = OneLine(JsonRead.AsString(e["title"]) ?? string.Empty);
        var status = JsonRead.AsString(e["status"]) switch
        {
            "done" => "done",
            "error" => "failed",
            _ => "not finished",
        };
        return $"- {name}{(title.Length > 0 && title != name ? ": " + title : string.Empty)} ({status})";
    }

    private static string Ask(JsonObject e)
    {
        var questions = (e["questions"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (questions.Count == 0)
        {
            questions.Add(e);
        }

        var what = JsonRead.AsString(e["ask_kind"]) == "permission" ? "Asked for a permission" : "Asked the user";
        return string.Join("\n", questions.Select(q =>
        {
            var options = string.Join(" | ", (q["options"] as JsonArray ?? []).Select(JsonRead.Str));
            return $"{what}: {JsonRead.Str(q["text"]).Trim()}{(options.Length > 0 ? $" [{options}]" : string.Empty)}";
        }));
    }

    private static string? Answer(JsonObject e)
    {
        var reply = e["reply"] is JsonArray many ? string.Join("; ", many.Select(JsonRead.Str)) : JsonRead.AsString(e["reply"]);
        var said = string.Join("; ", new[] { reply, JsonRead.AsString(e["text"]) }.Where(t => !string.IsNullOrWhiteSpace(t)));
        return said.Length > 0 ? "Answered: " + said : null;
    }

    private static string? Plan(JsonObject e)
    {
        var steps = (e["entries"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(s => $"- {OneLine(JsonRead.Str(s["content"]))} ({JsonRead.Str(s["status"])})").ToList();
        var words = JsonRead.AsString(e["text"])?.Trim();
        return steps.Count == 0 && string.IsNullOrEmpty(words) ? null
            : string.Join("\n", new[] { "Its plan:", words }.Concat(steps).Where(l => !string.IsNullOrEmpty(l)));
    }

    private static string OneLine(string text) =>
        Transcripts.Head(string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), TitleChars);

    private static string? Read(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
