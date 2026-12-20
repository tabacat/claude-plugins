using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

/// <summary>The finished tasks: merged, done, cancelled; their sessions and the amendments that did not reach them.</summary>
public partial class Dispatcher
{
    /// <summary>
    /// <c>adv_merged</c>: the usage of the last review round, the amendments that came too late, and the sessions.
    /// The sessions of a finished task are not removed at once: they hold the course of the work and its result (of a
    /// task without a PR, only there), people read them and go on talking in them. claude rm removes the worktree too,
    /// so they are kept for <c>session_keep_days</c> (0: always).
    /// </summary>
    public void AdvMerged(JsonObject t)
    {
        AddReviewerUsage(t); // the last review round ends with the merge: take its usage before the cleanup
        TellLostAmendments(t);
        if (Py.Truthy(t["cleaned"]))
        {
            return;
        }

        Settle(t);
        var days = Number(Cfg["session_keep_days"]);
        var mine = (t["sessions"] as JsonObject ?? [])
            .SelectMany(kv => (kv.Value as JsonArray ?? []).OfType<JsonObject>())
            .Select(e => Py.Str(e["id"]))
            .Where(Sessions.ContainsKey)
            .ToList();
        if (mine.Count == 0)
        {
            t["cleaned"] = true; // the sessions are gone already (removed by hand): nothing to watch any more
        }
        else if (days > 0 && AgeMinutes(t["state_at"]) > days * 24 * 60)
        {
            foreach (var sid in mine)
            {
                Claude.Rm(sid);
            }

            t["cleaned"] = true;
        }
    }

    /// <summary><c>adv_done</c>: a task without a PR; its result is in the event, in report.json and in its session.</summary>
    public void AdvDone(JsonObject t)
    {
        if (!Reopen(t))
        {
            AdvMerged(t);
        }
    }

    /// <summary>
    /// A finished task whose session keeps working (the user went on talking in it) sends a new report: the task goes
    /// back to the stage of that role and reads the report by the normal path. A repeated <c>done</c> does not reopen it.
    /// Returns whether the task was reopened.
    /// </summary>
    private bool Reopen(JsonObject t)
    {
        if (Store.Report(Py.Str(t["id"])) is not JsonObject rep || rep.Count == 0
            || JsonNode.DeepEquals(rep["rid"], t["report_seen"])
            || !Time.After(Py.AsString(rep["at"]), Py.AsString(t["state_at"])))
        {
            return false;
        }

        var role = Py.AsString(rep["role"]) ?? string.Empty;
        var status = Py.AsString(rep["status"]) ?? string.Empty;
        var stage = role switch { "planner" => "planning", "worker" => "in_progress", _ => string.Empty };
        if (stage.Length == 0 || status == "done")
        {
            return false;
        }

        var id = Py.Str(t["id"]);
        SetState(t, stage, Lang.L($"новый отчёт {role}: {status}", $"a new {role} report: {status}"));
        t.Remove("cleaned");
        t.Remove("worktree_dropped"); // dropped again by TickTask when the worktree is not there
        t.Remove("amend_lost_told");
        (Py.Or(t["notified"], null) as JsonArray)?.RemoveAll(x => Py.AsString(x) == "done"); // the next end is told again
        Emit(t, "reopened", Lang.L($"{id}: задача снова в работе — новый отчёт {role}: {status}",
            $"{id}: back in work — a new {role} report: {status}"));
        if (stage == "planning")
        {
            AdvPlanning(t);
        }
        else
        {
            AdvInProgress(t);
        }

        return true;
    }

    /// <summary><c>adv_cancelled</c>.</summary>
    public void AdvCancelled(JsonObject t)
    {
        TellLostAmendments(t);
        ReleaseLock(t);
        t["cleaned"] = true;
    }

    /// <summary>
    /// <c>tell_lost_amendments</c>: the task finished before its amendments reached it: one event with their texts,
    /// so that they do not get lost silently.
    /// </summary>
    public void TellLostAmendments(JsonObject t)
    {
        var lost = Amendments.Active(t).Where(a => !Py.Truthy(a["delivered_at"])).ToList();
        if (lost.Count == 0 || Py.Truthy(t["amend_lost_told"]))
        {
            return;
        }

        t["amend_lost_told"] = true;
        var id = Py.Str(t["id"]);
        var ru = string.Join(", ", lost.Select(a => "№" + Py.Str(a["n"])));
        var en = string.Join(", ", lost.Select(a => "#" + Py.Str(a["n"])));
        Emit(t, "amend_lost", Lang.L($"{id}: задача закончилась раньше, чем дошли дополнения {ru} — поставьте их новой задачей",
                $"{id}: finished before additions {en} reached it — add them as a new task")
            + " | " + string.Join(" | ", lost.Select(a =>
                $"№{Py.Str(a["n"])}: {HumanCodes.ShortReason(Py.AsString(Py.Or(a["text"], null)) ?? string.Empty, 300)}")));
    }
}
