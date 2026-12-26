using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Tools.Sessions;

namespace Aiflow.Service.Sessions;

/// <summary>
/// The events of the sessions in a holder from their event logs in <c>&lt;home&gt;/sessions/hosted/</c>. The history
/// keeps the last line of each part id (a later line replaces an earlier one); the events after a <c>seq</c> and the tail
/// give every line, so a page replaces a part by its id as the holder writes it again.
/// </summary>
public sealed class SessionFeed(string? home = null) : ISessionFeed
{
    public IReadOnlyList<JsonObject>? Events(string sid, long after)
    {
        if (!HasEvents(sid))
        {
            return null;
        }

        var events = new LogTail(HostedSessions.EventLog(sid, home), after).Next();
        return after == 0 ? HolderEvents.Latest(events) : events;
    }

    public ISessionTail? Tail(string sid, long after) =>
        HasEvents(sid) ? new LogTail(HostedSessions.EventLog(sid, home), after) : null;

    public JsonObject? Status(string sid)
    {
        if (HostedSessions.ToolOf(sid) is null || HostedSessions.Read(sid, home) is not { } record)
        {
            return null;
        }

        var status = new JsonObject();
        foreach (var key in (string[])["status", "waiting_for", "model", "effort", "model_source", "mode", "thread_id", "turn_at", "ended_at", "error", "started_at", "previous"])
        {
            status[key] = record[key]?.DeepClone();
        }

        // the compaction threshold of the session; absent keys: the record is older than the threshold
        status["window"] = JsonRead.Int(record["window"]) is > 0 and var window ? window : JsonRead.Int(record["window_default"]) ?? 0;
        status["window_default"] = JsonRead.Int(record["window_default"]) ?? 0;
        status["window_setting"] = record["window_setting"]?.DeepClone();
        status["compact"] = JsonRead.Truthy(record["compact"]);
        status["compacting"] = JsonRead.Truthy(record["compacting"]);
        status["queued"] = new JsonArray([.. HolderStart.Waiting(record).Select(m => (JsonNode?)new JsonObject { ["id"] = m.Id, ["text"] = m.Text })]);
        // the status is `running` from the claim of a start on, seconds before the log has these messages
        status["arriving"] = new JsonArray([.. HolderStart.Arriving(record).Select(m =>
            (JsonNode?)new JsonObject { ["id"] = m.Id, ["text"] = m.Text, ["source"] = m.Source })]);
        // the usage limit holds those messages back; `at` null: aiflow does not send them by itself any more
        status["limit"] = HolderStart.AtLimit(record) && record["holder"] is not JsonObject && record["starting"] is not JsonObject && HolderStart.AnyWaits(record)
            ? new JsonObject { ["at"] = !HolderStart.GaveUp(record) && HolderStart.SendAt(record, home) is { } at ? Time.Iso(at) : null }
            : null;
        status["live"] = record["holder"] is JsonObject;
        // the stopped turn whose message the user can change; `rewind`: the agent forgets the old message
        status["edit"] = JsonRead.AsString(record["status"]) is not (HostedSessions.Running or HostedSessions.Waiting) && HolderStart.Edit(record) is { } edit
            && !HolderStart.AnotherWaits(record, edit.Turn)
            ? new JsonObject { ["turn"] = edit.Turn, ["rewind"] = edit.Ref is not null }
            : null;
        return status;
    }

    private bool HasEvents(string sid) =>
        HostedSessions.ToolOf(sid) is not null && HostedSessions.Read(sid, home) is { } record && HolderEvents.IsFormat(record);

    /// <summary>
    /// The event log from a position on: a step without new lines reads nothing, a step with some reads only them. The
    /// log only grows; a shorter one is another log and is read from its start, where <c>seq</c> tells what is new.
    /// </summary>
    private sealed class LogTail(string path, long after) : ISessionTail
    {
        // in bytes, always right after a newline
        private long _position;
        private long _after = after;

        public IReadOnlyList<JsonObject> Next()
        {
            byte[] added;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                // the length of the open file: a directory listing can lag behind the holder that writes it
                var length = stream.Length;
                if (length < _position)
                {
                    _position = 0;
                }

                if (length == _position)
                {
                    return [];
                }

                stream.Position = _position;
                added = new byte[length - _position];
                added = added[..stream.ReadAtLeast(added, added.Length, throwOnEndOfStream: false)];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return [];
            }

            // the last piece has no newline yet: the holder is still writing it
            var end = added.AsSpan().LastIndexOf((byte)'\n') + 1;
            _position += end;
            var events = new List<JsonObject>();
            foreach (var line in Encoding.UTF8.GetString(added, 0, end).Split('\n'))
            {
                if (HostedSessions.Parse(line.TrimEnd('\r').TrimStart('\uFEFF')) is { } e && (JsonRead.Int(e["seq"]) ?? 0) > _after)
                {
                    events.Add(e);
                }
            }

            _after = events.Aggregate(_after, (last, e) => Math.Max(last, JsonRead.Int(e["seq"]) ?? 0));
            return events;
        }
    }
}
