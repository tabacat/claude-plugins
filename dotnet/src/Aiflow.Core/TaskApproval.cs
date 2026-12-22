using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The approvals of a task: of its review (<c>approved_sha</c>, <c>approved_at</c>, <c>awaiting_merge</c>) and of its plan
/// (<c>plan_approved</c>, <c>approve_hold</c>). A view of the task object: it keeps no copy, and nothing else reads or
/// writes these fields. It changes only the fields: the queue also turns auto-merge off and deletes the record of the
/// round before it forgets a review approval.
/// </summary>
public sealed class TaskApproval
{
    private readonly JsonObject _task;

    private TaskApproval(JsonObject task) => _task = task;

    public static TaskApproval Of(JsonObject task) => new(task);

    /// <summary>The review of the PR is approved.</summary>
    public bool Reviewed => JsonRead.Truthy(_task[TaskKeys.ApprovedSha]);

    /// <summary>The approved commit.</summary>
    public string? Commit => JsonRead.AsString(_task[TaskKeys.ApprovedSha]);

    /// <summary>When the review was approved.</summary>
    public string? ReviewedAt => JsonRead.AsString(_task[TaskKeys.ApprovedAt]);

    /// <summary>The approved commit is not red in CI and waits for the merge.</summary>
    public bool AwaitsMerge => JsonRead.Truthy(_task[TaskKeys.AwaitingMerge]);

    /// <summary>The plan is approved.</summary>
    public bool Plan => JsonRead.Truthy(_task[TaskKeys.PlanApproved]);

    /// <summary>Since when an approved plan waits for the planner to end its turn; null: it does not wait.</summary>
    public string? PlanHeldSince => JsonRead.AsString(JsonRead.Or(_task[TaskKeys.ApproveHold], null));

    /// <summary>The review approval is for the commit <paramref name="head"/> of the PR.</summary>
    public bool IsFor(JsonNode? head) => JsonNode.DeepEquals(_task[TaskKeys.ApprovedSha], head);

    /// <summary>The review of the commit of <paramref name="record"/> is approved; <paramref name="now"/>: for a record without a time.</summary>
    public void GrantReview(ReviewApproval record, string now)
    {
        _task[TaskKeys.ApprovedSha] = record.Head;
        _task[TaskKeys.ApprovedAt] = string.IsNullOrEmpty(record.At) ? now : record.At;
    }

    public void ForgetReview()
    {
        _task.Remove(TaskKeys.ApprovedSha);
        _task.Remove(TaskKeys.ApprovedAt);
        _task.Remove(TaskKeys.AwaitingMerge);
    }

    public void AwaitMerge() => _task[TaskKeys.AwaitingMerge] = true;

    /// <summary>Each pass decides again whether the merge is awaited.</summary>
    public void StopAwaitingMerge() => _task.Remove(TaskKeys.AwaitingMerge);

    public void GrantPlan() => _task[TaskKeys.PlanApproved] = true;

    /// <summary>The approved plan waits from <paramref name="now"/> on: the planner still revises it.</summary>
    public void HoldPlan(string now) => _task[TaskKeys.ApproveHold] = now;

    public void EndPlanHold() => _task.Remove(TaskKeys.ApproveHold);

    public void TakeBackPlan()
    {
        _task[TaskKeys.PlanApproved] = false;
        EndPlanHold();
    }
}
