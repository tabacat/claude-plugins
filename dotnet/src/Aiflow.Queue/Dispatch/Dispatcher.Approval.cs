using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The approvals of a task in the queue: every change of them is here. The review: the record of the round
/// (<see cref="ReviewApproval"/>) says which commit it covers; before a worker gets new work about the PR, the approval is
/// withdrawn. The plan: it is approved, waits for the planner, or is taken back.
/// </summary>
public partial class Dispatcher
{
    /// <summary>The start of the marker of the AI review and of the worker's replies.</summary>
    private const string ReviewMarkerStart = "<!-- ai-review";

    /// <summary>
    /// Withdraws the approval: auto-merge off, then the record, then the fields of the task. The caller goes on only when
    /// this is true; on false it keeps its action for the next pass. <paramref name="keepRecord"/>: the same diff still
    /// needs no second review. A PR without an approval costs no GitHub call.
    /// </summary>
    internal bool Withdraw(JsonObject t, bool keepRecord = false)
    {
        var record = Store.ApprovedPath(JsonRead.Str(t["id"]));
        if (!File.Exists(record) && !TaskApproval.Of(t).Reviewed)
        {
            return true;
        }

        if (JsonRead.Truthy(t["pr"]) && !AutoMergeOff(t))
        {
            return false;
        }

        if (!keepRecord)
        {
            ReviewApproval.Delete(record);
        }

        ForgetApproval(t);
        return true;
    }

    /// <summary>
    /// Turns the auto-merge of the PR off. True: it is off (it was not enabled, too). False: it can still be on; the
    /// failure is in the task log and is told to the user once for each head commit.
    /// </summary>
    internal bool AutoMergeOff(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        var n = JsonRead.Str(t["pr"]);
        string why;
        try
        {
            var p = Gh.Call(["pr", "merge", n, "--disable-auto"]);
            if (p.ExitCode == 0)
            {
                return true;
            }

            why = (p.Stderr.Length > 0 ? p.Stderr : p.Stdout).Trim();
        }
        catch (Exception e) when (e is AiflowError or IOException or RunTimeoutException)
        {
            why = e.Message;
        }

        try
        {
            if (Gh.Json("pr", "view", n, "--json", "state,autoMergeRequest") is JsonObject pr
                && pr.TryGetPropertyValue("autoMergeRequest", out var request))
            {
                if (JsonRead.AsString(pr["state"]) == "MERGED")
                {
                    return false; // merged meanwhile: the next pass finishes the task, there is nothing to tell
                }

                if (request is null)
                {
                    return true;
                }
            }
        }
        catch (Exception e) when (e is AiflowError or IOException or RunTimeoutException or JsonException)
        {
            // no answer: auto-merge can be on
        }

        Store.Log(id, new JsonObject { ["disable_auto_failed"] = Head(why, 300) });
        var head = JsonRead.Str(JsonRead.Or(Gh.Seen(PrNumber(t))?["headRefOid"], TaskApproval.Of(t).Commit ?? string.Empty));
        var cause = HumanCodes.ShortReason(why, 120);
        Emit(t, "error", Lang.L($"{id}: не удалось выключить автомерж PR #{n} ({cause}) — повторяю в каждом проходе",
            $"{id}: could not turn off auto-merge of PR #{n} ({cause}): it is tried again in each pass"),
            key: $"automerge_on:{head}");
        return false;
    }

    /// <summary>The record of the last approval, when it is for the commit <paramref name="head"/>; null otherwise.</summary>
    private ReviewApproval? ApprovalOf(JsonObject t, JsonNode? head) =>
        ReviewApproval.Read(Store.ApprovedPath(JsonRead.Str(t["id"]))) is { } record && record.IsFor(head) ? record : null;

    // The fields only, without GitHub and the record: the round has turned auto-merge off already (a paused queue), or the
    // record is of a newer round and its report comes.
    private static void ForgetApproval(JsonObject t) => TaskApproval.Of(t).ForgetReview();

    private void GrantApproval(JsonObject t, ReviewApproval record) => TaskApproval.Of(t).GrantReview(record, Iso());

    /// <summary>A person reviewed the PR after its approval; a comment on a line is a review for GitHub too.</summary>
    private static bool ReviewedAfterApproval(JsonObject t, JsonObject pr)
    {
        var approval = TaskApproval.Of(t);
        return approval.Reviewed && (pr["reviews"] as JsonArray ?? []).OfType<JsonObject>()
            .Any(v => Comments.IsTrustedAuthor(v) && !Comments.IsServiceBot(v)
                && !(JsonRead.AsString(v["body"]) ?? string.Empty).Contains(ReviewMarkerStart, StringComparison.Ordinal)
                && Time.After(JsonRead.AsString(v["submittedAt"]), approval.ReviewedAt));
    }

    // the plan is approved; a hold, if there is one, stays: its stage decides about it
    private static void GrantPlanApproval(JsonObject t) => TaskApproval.Of(t).GrantPlan();

    // the plan is approved, but the planner still revises it: the approval waits for the end of its turn
    private void HoldPlanApproval(JsonObject t) => TaskApproval.Of(t).HoldPlan(Iso());

    /// <summary>Takes the approval of the plan back; with <paramref name="removeLabel"/> also its label on the PR.</summary>
    private void TakeBackPlanApproval(JsonObject t, bool removeLabel)
    {
        if (removeLabel)
        {
            Gh.RemoveLabel(PrNumber(t), Label("approved"));
        }

        TaskApproval.Of(t).TakeBackPlan();
    }

    // the PR goes back to the review queue; the round decides what the approval still covers
    private void ReviewAgain(JsonObject t, string note)
    {
        ReleaseLock(t);
        SetState(t, "ready", note);
    }
}
