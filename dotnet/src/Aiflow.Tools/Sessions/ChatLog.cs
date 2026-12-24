using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tools.Sessions;

/// <summary>Who wrote a message of a session: the user, the agent, or aiflow itself (a prompt or a wake of the queue).</summary>
public enum ChatAuthor
{
    Person,
    Agent,
    Queue,
}

/// <summary>
/// One message of a session. <paramref name="N"/>: its number, the line of the log where it begins; a log only grows, so the
/// number stays. <paramref name="At"/>: its own time as the log has it, null when the log has none.
/// </summary>
public sealed record ChatMessage(int N, string? At, ChatAuthor Author, string Text);

/// <summary>
/// The words of a session for the search index: every message with its time, number and author, the answers of the user to
/// the questions of the agent among them. No tool calls, no tool output, no subagents.
/// <c>Transcripts.Messages</c> is the reader for the panel: it has the tool lines and no authors.
/// </summary>
public static partial class ChatLog
{
    /// <summary>
    /// The key of the log (its path, write time and size: it changes with the log) and when it was written; null without a
    /// log. Nothing is read.
    /// </summary>
    public static (string Key, DateTimeOffset Written)? State(string sessionId)
    {
        if (FileOf(sessionId) is not { } path)
        {
            return null;
        }

        var info = new FileInfo(path);
        return info.Exists ? ($"{path}:{info.LastWriteTimeUtc.Ticks}:{info.Length}", new DateTimeOffset(info.LastWriteTimeUtc)) : null;
    }

    /// <summary>
    /// The messages of the session in the order of the log; empty without a log. <paramref name="coordinator"/>: the chat of
    /// a coordinator. A log of an older aiflow or of Claude Code does not name the author: there the first message of the
    /// user is the prompt of the queue, except in a coordinator chat, and the others count as the user's. Throws when the log
    /// cannot be read.
    /// </summary>
    public static List<ChatMessage> Messages(string sessionId, bool coordinator = false, CancellationToken stop = default)
    {
        if (FileOf(sessionId) is not { } path)
        {
            return [];
        }

        var log = new Reading(coordinator);
        var claude = HostedSessions.ToolOf(sessionId) is null;
        var record = claude ? null : HostedSessions.Read(sessionId);
        // the lines of the older formats go through the reader of the CLI
        var cli = claude ? null : HostedEvents.For(HostedSessions.ToolOf(sessionId), JsonRead.AsString(record?["session_re"]));
        var n = 0;
        foreach (var line in Transcripts.ReadLines(path))
        {
            stop.ThrowIfCancellationRequested();
            n++;
            if (HostedSessions.Parse(line) is not { } e)
            {
                continue;
            }

            if (cli is null)
            {
                log.Claude(n, e);
            }
            else if (MixedEvents.Unified(e))
            {
                log.Older(n, cli.Flush(), null);
                log.Unified(n, e);
            }
            else
            {
                log.Older(n, cli.Feed(e), JsonRead.AsString(e["aiflow"]) == "turn" ? e : null);
            }
        }

        if (cli is not null)
        {
            log.Older(n + 1, cli.Flush(), null);
        }

        return log.Output;
    }

    // of several logs of one id the one written last
    private static string? FileOf(string sessionId)
    {
        if (HostedSessions.ToolOf(sessionId) is not null)
        {
            var log = HostedSessions.EventLog(sessionId);
            return File.Exists(log) ? log : null;
        }

        var files = Transcripts.TranscriptFiles(sessionId, null);
        return files.Count <= 1 ? files.FirstOrDefault() : files.MaxBy(File.GetLastWriteTimeUtc);
    }

    // one pass over a log
    private sealed class Reading(bool coordinator)
    {
        private readonly Dictionary<string, int> _byId = new(StringComparer.Ordinal);
        private readonly HashSet<string> _questions = new(StringComparer.Ordinal);
        private bool _named = coordinator;
        private string? _turnAt;

        public List<ChatMessage> Output { get; } = [];

        // aiflow-events/1: a line with an id replaces the earlier one and keeps its number
        public void Unified(int n, JsonObject e)
        {
            var at = JsonRead.AsString(e["at"]);
            var text = JsonRead.AsString(e["text"]);
            var id = JsonRead.AsString(e["id"]);
            switch (JsonRead.AsString(e["kind"]))
            {
                case "user":
                    Add(n, at, JsonRead.AsString(e["source"]) switch
                    {
                        "queue" => ChatAuthor.Queue,
                        null => Unnamed(text),
                        _ => ChatAuthor.Person,
                    }, text, id);
                    break;
                case "text":
                    Add(n, at, ChatAuthor.Agent, text, id);
                    break;
                case "ask" when JsonRead.AsString(e["ask_kind"]) != "permission":
                    _questions.Add(id ?? string.Empty);
                    var questions = (e["questions"] as JsonArray ?? []).OfType<JsonObject>().ToList();
                    Add(n, at, ChatAuthor.Agent, questions.Count > 1 ? string.Join("\n", questions.Select(Question)) : Question(e), id);
                    break;
                case "answer":
                    // the user's own words have a line of their own before this one; here are the labels of the options
                    if (_questions.Contains(JsonRead.AsString(e["ask_id"]) ?? string.Empty)
                        && JsonRead.AsString(e["reply"]) is { } reply && reply is not ("cancel" or "custom"))
                    {
                        Add(n, at, ChatAuthor.Person, reply);
                    }

                    if (text is not null && Output.LastOrDefault(m => m.Author == ChatAuthor.Person && m.N < n)?.Text != Clean(text))
                    {
                        Add(n, at, ChatAuthor.Person, text);
                    }

                    break;
            }
        }

        // the lines of the reader of a CLI; they have the time of their turn
        public void Older(int n, IEnumerable<HostedLine> lines, JsonObject? turn)
        {
            foreach (var line in lines)
            {
                if (line.Who == "user")
                {
                    _turnAt = JsonRead.AsString(turn?["prompt_at"]);
                    Add(n, _turnAt, Unnamed(line.Talk), line.Talk);
                }
                else if (line.Who == "assistant")
                {
                    Add(n, _turnAt, ChatAuthor.Agent, line.Talk);
                }
            }
        }

        // a line of a Claude Code log: its texts are one message
        public void Claude(int n, JsonObject e)
        {
            var type = JsonRead.AsString(e["type"]);
            if (type is not ("user" or "assistant") || JsonRead.Truthy(e["isMeta"]) || JsonRead.Truthy(e["isSidechain"])
                || JsonRead.Truthy(e["isCompactSummary"]) || e["message"] is not JsonObject message)
            {
                return;
            }

            var at = JsonRead.AsString(e["timestamp"]);
            var parts = JsonRead.AsString(message["content"]) is { } said
                ? [new JsonObject { ["type"] = "text", ["text"] = said }]
                : (message["content"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            var texts = parts.Where(p => JsonRead.AsString(p["type"]) == "text").Select(p => JsonRead.AsString(p["text"]) ?? string.Empty);
            if (type == "assistant")
            {
                var asked = parts.Where(p => JsonRead.AsString(p["type"]) == "tool_use" && JsonRead.AsString(p["name"]) == "AskUserQuestion")
                    .SelectMany(p => (p["input"] as JsonObject)?["questions"] as JsonArray ?? []).OfType<JsonObject>().Select(Question);
                Add(n, at, ChatAuthor.Agent, Join([.. texts, .. asked]));
                return;
            }

            if ((e["toolUseResult"] as JsonObject)?["answers"] is JsonObject answers)
            {
                Add(n, at, ChatAuthor.Person, Join(answers.Select(a => a.Value is JsonArray list
                    ? string.Join(", ", list.Select(v => JsonRead.Str(v)))
                    : JsonRead.AsString(a.Value) ?? string.Empty)));
                return;
            }

            // the end of a background task and the like: Claude Code wrote it, not a person
            if (JsonRead.AsString((e["origin"] as JsonObject)?["kind"]) is { } origin && origin != "human")
            {
                return;
            }

            var text = Join(texts.Select(Words));
            if (text.Length > 0)
            {
                Add(n, at, Unnamed(text), text);
            }
        }

        private void Add(int n, string? at, ChatAuthor author, string? text, string? id = null)
        {
            var clean = Clean(text);
            if (clean.Length == 0)
            {
                return;
            }

            if (id is { Length: > 0 } && _byId.TryGetValue(id, out var index))
            {
                Output[index] = Output[index] with { Text = clean };
                return;
            }

            if (id is { Length: > 0 })
            {
                _byId[id] = Output.Count;
            }

            // two messages of one line: the second takes the next number
            Output.Add(new ChatMessage(Output.Count > 0 ? Math.Max(n, Output[^1].N + 1) : n, at, author, clean));
        }

        // the first message of the user in a log without authors is the prompt of the queue
        private ChatAuthor Unnamed(string? text)
        {
            if (_named || string.IsNullOrWhiteSpace(text))
            {
                return ChatAuthor.Person;
            }

            _named = true;
            return ChatAuthor.Queue;
        }

        private static string Clean(string? text) => Transcripts.Cut((text ?? string.Empty).Trim());

        private static string Join(IEnumerable<string> texts) => string.Join("\n\n", texts.Where(t => !string.IsNullOrWhiteSpace(t)));

        // the question with the labels of its options
        private static string Question(JsonObject q)
        {
            var options = (q["options"] as JsonArray ?? []).Select(o => o is JsonObject x ? JsonRead.Str(x["label"]) : JsonRead.Str(o))
                .Where(o => o.Length > 0).ToList();
            return (JsonRead.AsString(q["question"]) ?? JsonRead.AsString(q["text"]) ?? string.Empty)
                + (options.Count > 0 ? " [" + string.Join(" / ", options) + "]" : string.Empty);
        }

        // the words of the user: of a slash command its arguments, nothing of a line that Claude Code wrote itself
        private static string Words(string text) =>
            CommandArgs().Match(text) is { Success: true } m ? m.Groups[1].Value : Technical().IsMatch(text) ? string.Empty : text;
    }

    [GeneratedRegex(@"^\s*<command-(?:message|name)>.*<command-args>(.*)</command-args>", RegexOptions.Singleline)]
    private static partial Regex CommandArgs();

    [GeneratedRegex(@"^\s*(?:<(?:command-|local-command-|bash-|task-notification|system-reminder)|\[Request interrupted by )")]
    private static partial Regex Technical();
}
