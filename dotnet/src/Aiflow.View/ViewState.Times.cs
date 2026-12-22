using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using static Aiflow.View.ViewNodes;

namespace Aiflow.View;

/// <summary>When work last went on in a task and when something last happened to it.</summary>
public static partial class ViewState
{
    /// <summary>
    /// <c>last_activity</c>: when work last went on in an unfinished task: its session wrote to its transcript or the
    /// review updated its phase. Null: nobody works now.
    /// </summary>
    public static string? LastActivity(Store store, JsonObject t, string? sessionState, TimeProvider? clock = null)
    {
        if (IsIn(t["state"], TaskStates.Terminal))
        {
            return null;
        }

        var marks = new List<string?>();
        if (sessionState == "working")
        {
            foreach (var role in (string[])["worker", "planner"])
            {
                var list = Items(Obj(t["sessions"])?[role]).ToList();
                if (list.Count > 0)
                {
                    marks.Add(Transcripts.WrittenAt(Text((list[^1] as JsonObject)?["session_id"]), clock));
                    break;
                }
            }
        }

        var ph = Phase(store, JsonRead.Str(t["id"]));
        if (ph.Count > 0 && ProcessInfo.OwnerAlive(ph) != 0)
        {
            marks.Add(Text(ph["at"]));
        }

        return Latest(marks);
    }

    /// <summary><c>task_updated_at</c>: when something last happened to the task: a stage change, a session wake, an amendment.</summary>
    public static string? TaskUpdatedAt(JsonObject t)
    {
        var marks = new List<string?> { Text(t["created_at"]), Text(t["state_at"]) };
        marks.AddRange(Items(t["history"]).Select(h => Text((h as JsonObject)?["at"])));
        marks.AddRange(Items(t["amendments"]).Select(a => Text((a as JsonObject)?["at"])));
        return Latest(marks);
    }

    // max((parse_iso(m), m) for m in marks if parse_iso(m)): the latest time, a tie by the text
    private static string? Latest(IEnumerable<string?> marks)
    {
        DateTimeOffset? best = null;
        string? output = null;
        foreach (var m in marks)
        {
            if (Time.ParseIso(m) is not { } d)
            {
                continue;
            }

            if (best is null || d > best || (d == best && string.CompareOrdinal(m, output) > 0))
            {
                best = d;
                output = m;
            }
        }

        return output;
    }
}
