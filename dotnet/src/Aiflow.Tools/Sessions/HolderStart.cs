using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// A message for the agent; <paramref name="Source"/>: <c>queue</c>, <c>panel</c> or <c>answer</c>.
/// <paramref name="Note"/>: words for the agent only, after the text. <paramref name="Edits"/>: the stopped turn whose place
/// the message takes.
/// </summary>
public sealed record PendingMessage(string Id, string Text, string Source, string? Note = null, MessageEdit? Edits = null);

/// <summary>
/// The stopped turn number <paramref name="Turn"/> of the log, as the user can change it. <paramref name="Ref"/> is the
/// agent's own id of the message that began it: the agent forgets that message and all after it. Null: the agent keeps
/// it, and the new text goes to it as a correction.
/// </summary>
public sealed record MessageEdit(long Turn, string? Ref)
{
    /// <summary>The edit of a JSON <c>{ turn, ref }</c>; null when it is not one.</summary>
    public static MessageEdit? From(JsonNode? json) => json is JsonObject o && JsonRead.Int(o["turn"]) is { } turn
        ? new MessageEdit(turn, JsonRead.AsString(o["ref"]) is { Length: > 0 } r ? r : null)
        : null;
}

/// <summary>
/// The start of a holder in the record of its session. <c>starting</c>, <c>{ id, pid, at }</c>, is the claim of a start:
/// while it is valid, no other holder is started. <c>pending</c>, a list of <c>{ id, text, source, note?, edits? }</c>, has
/// the messages the agent has not accepted yet: the service adds them, the holder sends and removes them. An older aiflow
/// wrote one message as <c>pending_prompt</c> and <c>pending_source</c>. <c>edit</c>, <c>{ turn, ref }</c>, is written by
/// the holder when the user has stopped the last turn.
/// </summary>
public static class HolderStart
{
    /// <summary>A start that takes longer than this is given up: the next message starts another holder.</summary>
    public const double LimitMinutes = 15;

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Writes the claim of this process.</summary>
    public static void Claim(JsonObject record, string id) => record["starting"] = new JsonObject
    {
        ["id"] = id,
        ["pid"] = Environment.ProcessId,
        ["at"] = Time.Iso(),
    };

    /// <summary>The claim in the record is <paramref name="id"/>.</summary>
    public static bool Is(JsonObject record, string id) => JsonRead.AsString((record["starting"] as JsonObject)?["id"]) == id;

    /// <summary>The process of the claim, dead or alive; null without a claim.</summary>
    public static long? Pid(JsonObject record) => JsonRead.Int((record["starting"] as JsonObject)?["pid"]);

    /// <summary>A start is in progress: its process lives and it is not too old.</summary>
    public static bool Valid(JsonObject record, Func<long, bool> alive) =>
        Pid(record) is { } pid && (pid == Environment.ProcessId || alive(pid))
        && Time.AgeMinutes(JsonRead.AsString(record["starting"]!["at"])) < LimitMinutes;

    /// <summary>
    /// The messages of the user that he can still take back: those that wait in the holder for a pause of the agent
    /// (<c>queued</c>), and without a holder and a start also those that no agent has accepted.
    /// </summary>
    public static List<PendingMessage> Waiting(JsonObject record)
    {
        var all = Messages(record["queued"]);
        if (record["holder"] is not JsonObject && record["starting"] is not JsonObject)
        {
            all = all.Concat(Pending(record));
        }

        return [.. all.Where(m => m.Source == "panel")];
    }

    /// <summary>
    /// The messages of any source that a start in progress is about to give the agent. The holder writes one to the log
    /// (a <c>user</c> line with its id in <c>messages</c>) before it leaves this list.
    /// </summary>
    public static List<PendingMessage> Arriving(JsonObject record) => record["starting"] is JsonObject ? Pending(record) : [];

    /// <summary>Removes a message from <see cref="Waiting"/>; null when it is not there.</summary>
    public static PendingMessage? Remove(JsonObject record, string id)
    {
        if (Waiting(record).Find(m => m.Id == id) is not { } message)
        {
            return null;
        }

        record["queued"] = Array(Messages(record["queued"]).Where(m => m.Id != id));
        SetPending(record, Pending(record).Where(m => m.Id != id));
        return message;
    }

    /// <summary>The last turn, when the user stopped it and can change its message; null: there is nothing to change.</summary>
    public static MessageEdit? Edit(JsonObject record) => MessageEdit.From(record["edit"]);

    /// <summary>
    /// A message waits for the next turn that is not itself an edit of the turn number <paramref name="turn"/>. That turn
    /// cannot be changed then: the next holder would send both as one message in the place of the old one.
    /// </summary>
    public static bool AnotherWaits(JsonObject record, long turn) =>
        Messages(record["queued"]).Concat(Pending(record)).Any(m => m.Edits?.Turn != turn);

    /// <summary>A message of any source is not with the agent yet.</summary>
    public static bool AnyWaits(JsonObject record) => Messages(record["queued"]).Any() || Pending(record).Count > 0;

    /// <summary>The messages the agent has not accepted, the oldest first.</summary>
    public static List<PendingMessage> Pending(JsonObject record)
    {
        var messages = Messages(record["pending"]);
        return JsonRead.AsString(record["pending_prompt"]) is { Length: > 0 } old
            ? [new PendingMessage("pending_prompt", old, JsonRead.AsString(record["pending_source"]) ?? "queue"), .. messages]
            : [.. messages];
    }

    public static void SetPending(JsonObject record, IEnumerable<PendingMessage> messages)
    {
        record["pending"] = Array(messages);
        record.Remove("pending_prompt");
        record.Remove("pending_source");
    }

    /// <summary>Drops the claim and the messages: the holder of that start ends without a turn.</summary>
    public static void Clear(JsonObject record)
    {
        record["starting"] = null;
        record["queued"] = new JsonArray();
        SetPending(record, []);
    }

    private static IEnumerable<PendingMessage> Messages(JsonNode? list) => (list as JsonArray ?? []).OfType<JsonObject>()
        .Select(m => new PendingMessage(JsonRead.Str(m["id"]), JsonRead.Str(m["text"]), JsonRead.AsString(m["source"]) ?? "queue",
            JsonRead.AsString(m["note"]), MessageEdit.From(m["edits"])));

    private static JsonArray Array(IEnumerable<PendingMessage> messages) => [.. messages.Select(m =>
    {
        var json = new JsonObject { ["id"] = m.Id, ["text"] = m.Text, ["source"] = m.Source };
        if (m.Note is not null)
        {
            json["note"] = m.Note;
        }

        if (m.Edits is { } edits)
        {
            json["edits"] = new JsonObject { ["turn"] = edits.Turn, ["ref"] = edits.Ref };
        }

        return (JsonNode?)json;
    })];
}
