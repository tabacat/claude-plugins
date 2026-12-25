using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Review;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The turns that wait for the permission of the user: the use of their subscription reached its threshold
/// (<see cref="LimitHolds"/>). "Held" is neither "started" nor "failed": the caller leaves its step before the first
/// effect and nothing is stored about the turn, so the next pass does the step again from the same data. Whoever calls
/// <see cref="Launch"/>, <see cref="Wake"/> or a spawner asks here first; the way of a failure (a human, a new session) is
/// not for a held step.
/// </summary>
public partial class Dispatcher
{
    /// <summary>The holds, read once in a pass.</summary>
    private LimitGate _gate = LimitGate.Read();

    // the tasks with a held step in this pass, and those whose mark is not on disk yet
    private readonly HashSet<string> _heldTasks = [];
    private readonly HashSet<string> _heldUnsaved = [];

    private void ReadHolds()
    {
        _gate = LimitGate.Read();
        _heldTasks.Clear();
        _heldUnsaved.Clear();
    }

    /// <summary>
    /// The turn that would continue the session of the role is held. The CLI and the model are those of the session. No
    /// session to continue: not held, the caller finds it out itself.
    /// </summary>
    private bool HeldWake(JsonObject t, string role)
    {
        if (_gate.Held.Count == 0 || Cur(t, role) is not { } e || string.IsNullOrEmpty(SessionUuid(e)))
        {
            return false;
        }

        var sid = JsonRead.Str(e["id"]);
        // a session of an older aiflow has no CLI in its id: Claude Code
        return HeldOn(t, role, HostedSessions.ToolOf(sid) ?? Core.CliTools.CliCatalog.Claude, NextModel(t, role, e, sid));
    }

    /// <summary>
    /// The model of the next turn of the session, as its CLI takes it (<see cref="HostedCli"/>): the one that the user
    /// chose for this chat, null for the default; else that of the queue. A name of Claude Code is not for the other
    /// CLIs, whose session keeps its own.
    /// </summary>
    private string? NextModel(JsonObject t, string role, JsonObject e, string sid)
    {
        var record = HostedSessions.Read(sid);
        var own = JsonRead.AsString(record?["model"]);
        if (JsonRead.AsString(record?["model_source"]) == "session")
        {
            return own;
        }

        var queued = JsonRead.AsString(SessionModel(t, role, e).Model);
        return record is null || (queued is { Length: > 0 } && !Models.IsClaudeModel(queued)) ? queued : own;
    }

    /// <summary>A new session of the role on this model is held.</summary>
    private bool HeldLaunch(JsonObject t, string role, JsonNode? model) =>
        _gate.Held.Count > 0 && HeldOn(t, role, Models.ToolChoice(Cfg, t, role), JsonRead.AsString(model));

    /// <summary>The reviewer of the project is held: the round of the PR or the check of the plan.</summary>
    private bool HeldReviewer(JsonObject t) =>
        _gate.Held.Count > 0 && HeldOn(t, "reviewer", ReviewerTools.Id(Cfg), JsonRead.AsString(Cfg["reviewer_model"]));

    /// <summary>
    /// The review round of a ready PR is held. The PR whose approval still stands needs no reviewer, only the merge: the
    /// round takes the approval again, or deletes its record when the changes are others.
    /// </summary>
    private bool HeldReview(JsonObject t) => !File.Exists(Store.ApprovedPath(JsonRead.Str(t["id"]))) && HeldReviewer(t);

    /// <summary>The worker's turn about its PR is held: its session goes on, or a new worker takes the PR.</summary>
    private bool HeldWorker(JsonObject t) =>
        string.IsNullOrEmpty(SessionUuid(Cur(t, "worker")))
            ? HeldLaunch(t, "worker", Models.WorkerChoice(Cfg, t).Model)
            : HeldWake(t, "worker");

    /// <summary>
    /// The turn that "Retry" gives to the stopped session (<see cref="DoRetry"/>) is held. From the other stages it only
    /// puts the task back into a queue, and that queue asks itself.
    /// </summary>
    private bool HeldRetry(JsonObject t) => StageBeforeHuman(t) switch
    {
        "planning" or "discussing" or "goal_working" => HeldWake(t, "planner"),
        "in_progress" => HeldWake(t, "worker"),
        DesignStage.State => HeldWake(t, DesignStage.Role),
        _ => false,
    };

    /// <summary>A step of the task was left in this pass because of a hold.</summary>
    private bool IsHeld(JsonObject t) => _heldTasks.Contains(JsonRead.Str(t["id"]));

    private bool HeldOn(JsonObject t, string role, string? tool, string? model)
    {
        if (_gate.Of(tool, model) is not { } provider)
        {
            return false;
        }

        var id = JsonRead.Str(t["id"]);
        _heldTasks.Add(id);
        var was = t[TaskKeys.LimitHold] as JsonObject;
        if (JsonRead.AsString(was?["provider"]) != provider || JsonRead.AsString(was?["role"]) != role)
        {
            t[TaskKeys.LimitHold] = new JsonObject { ["provider"] = provider, ["role"] = role, ["at"] = Iso() };
            _heldUnsaved.Add(id);
        }

        return true;
    }

    // the step was not held after all, or the user did it himself
    private void NotHeld(JsonObject t)
    {
        _heldTasks.Remove(JsonRead.Str(t["id"]));
        t.Remove(TaskKeys.LimitHold);
    }

    /// <summary>The report is read again in the next pass: what follows from it is held.</summary>
    private static void Unread(JsonObject t) => t["report_seen"] = t["report_prev"]?.DeepClone();

    /// <summary>The end of the pass: the tasks whose step is not held any more lose their mark.</summary>
    private void SaveHolds(List<JsonObject> tasks)
    {
        foreach (var t in tasks)
        {
            var id = JsonRead.Str(t["id"]);
            if ((!_heldTasks.Contains(id) && t.Remove(TaskKeys.LimitHold)) || _heldUnsaved.Contains(id))
            {
                Store.SaveTask(t);
            }
        }
    }
}
