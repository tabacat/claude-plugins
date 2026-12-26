using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

/// <summary>The finished tasks: merged, done, cancelled; their sessions and the amendments that did not reach them.</summary>
public partial class Dispatcher
{
    /// <summary>
    /// The usage of the last review round, the amendments that came too late, and the sessions. The sessions of a
    /// finished task are not removed at once: they hold the course of the work and its result (of a task without a PR,
    /// only there), people read them and go on talking in them: they are kept for <c>session_keep_days</c> (0: always)
    /// after the end of the task and of the last talk in them.
    /// </summary>
    public void AdvMerged(JsonObject t)
    {
        AddReviewerUsage(t); // the last review round ends with the merge: take its usage before the cleanup
        TellLostAmendments(t);
        if (JsonRead.Truthy(t["cleaned"]))
        {
            return;
        }

        Settle(t);
        var days = Number(Cfg["session_keep_days"]);
        var mine = (t["sessions"] as JsonObject ?? [])
            .SelectMany(kv => (kv.Value as JsonArray ?? []).OfType<JsonObject>())
            .Select(e => JsonRead.Str(e["id"]))
            .Where(Sessions.ContainsKey)
            .ToList();
        if (mine.Count == 0)
        {
            t["cleaned"] = true; // the sessions are gone already (removed by hand): nothing to watch any more
        }
        else if (days > 0 && AgeMinutes(t["state_at"]) > days * 24 * 60)
        {
            var old = mine.Where(sid => !InTalk(t, Sessions[sid], days)).ToList();
            foreach (var sid in old)
            {
                Clis.Of(sid).Rm(sid);
            }

            if (old.Count == mine.Count)
            {
                t["cleaned"] = true;
            }
        }
    }

    // The user still talks in the session of a finished task: it asks them something, works on their answer, or did so
    // less than `days` ago. Without the last two the next pass would remove the session with the reply to that answer.
    private bool InTalk(JsonObject t, JsonObject session, double days) =>
        AsksUser(t, session) || JsonRead.AsString(session["state"]) == "working"
        || (JsonRead.Truthy(session["updatedAt"]) && AgeMinutes(session["updatedAt"]) < days * 24 * 60);

    /// <summary>A task without a PR; its result is in the event, in report.json and in its session.</summary>
    public void AdvDone(JsonObject t)
    {
        if (!Reopen(t))
        {
            AdvMerged(t);
        }
    }

    /// <summary>
    /// The new report that reopens a <c>done</c> task and the stage it goes back to; null when there is none. Peeks at
    /// the report without reading it.
    /// </summary>
    internal (JsonObject Report, string Stage)? PendingReopen(JsonObject t)
    {
        if (JsonRead.AsString(t["state"]) != "done" || Store.Report(JsonRead.Str(t["id"])) is not JsonObject rep || rep.Count == 0
            || JsonNode.DeepEquals(rep["rid"], t["report_seen"])
            || !Time.After(JsonRead.AsString(rep["at"]), JsonRead.AsString(t["state_at"])))
        {
            return null;
        }

        var stage = JsonRead.AsString(rep["role"]) switch { "planner" => "planning", "worker" => "in_progress", _ => string.Empty };
        return stage.Length == 0 || JsonRead.AsString(rep["status"]) == "done" ? null : (rep, stage);
    }

    /// <summary>
    /// A finished task whose session keeps working (the user went on talking in it) sends a new report: the task goes
    /// back to the stage of that role and reads the report by the normal path. A repeated <c>done</c> does not reopen it.
    /// Returns whether the task was reopened.
    /// </summary>
    private bool Reopen(JsonObject t)
    {
        if (PendingReopen(t) is not var (rep, stage))
        {
            return false;
        }

        var role = JsonRead.AsString(rep["role"]) ?? string.Empty;
        var status = JsonRead.AsString(rep["status"]) ?? string.Empty;
        var id = JsonRead.Str(t["id"]);
        SetState(t, stage, Lang.L($"новый отчёт {role}: {status}", $"a new {role} report: {status}"));
        t.Remove("cleaned");
        // a removal that was in flight is void; a worktree that is gone stays marked as dropped (the session resumes
        // from the project root then), the one that is there is kept
        t.Remove("worktree_drop");
        if (!JsonRead.Truthy(t["worktree_dropped"]) && !Directory.Exists(WorktreeOf(id)))
        {
            t["worktree_dropped"] = Iso();
        }

        t.Remove("amend_lost_told");
        (JsonRead.Or(t["notified"], null) as JsonArray)?.RemoveAll(x => JsonRead.AsString(x) == "done"); // the next end is told again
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

    /// <summary>A cancelled task: the amendments that did not reach it, and its review lock.</summary>
    public void AdvCancelled(JsonObject t)
    {
        TellLostAmendments(t);
        ReleaseLock(t);
        t["cleaned"] = true;
    }

    /// <summary>
    /// The task finished before its amendments reached it: one event with their texts, so that they do not get lost
    /// silently.
    /// </summary>
    public void TellLostAmendments(JsonObject t)
    {
        var lost = Amendments.Active(t).Where(a => !JsonRead.Truthy(a["delivered_at"])).ToList();
        if (lost.Count == 0 || JsonRead.Truthy(t["amend_lost_told"]))
        {
            return;
        }

        t["amend_lost_told"] = true;
        var id = JsonRead.Str(t["id"]);
        var ru = string.Join(", ", lost.Select(a => "№" + JsonRead.Str(a["n"])));
        var en = string.Join(", ", lost.Select(a => "#" + JsonRead.Str(a["n"])));
        Emit(t, "amend_lost", Lang.L($"{id}: задача закончилась раньше, чем дошли дополнения {ru} — поставьте их новой задачей",
                $"{id}: finished before additions {en} reached it — add them as a new task")
            + " | " + string.Join(" | ", lost.Select(a =>
                $"№{JsonRead.Str(a["n"])}: {HumanCodes.ShortReason(JsonRead.AsString(JsonRead.Or(a["text"], null)) ?? string.Empty, 300)}")));
    }
}
