using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The approval of a reviewed PR in the queue. The record of the round (<c>approved.json</c>) says which commit it
/// covers; before a worker gets new work about the PR, the approval is withdrawn here.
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
        var record = Store.ApprovedPath(Py.Str(t["id"]));
        if (!File.Exists(record) && !Py.Truthy(t[TaskKeys.ApprovedSha]))
        {
            return true;
        }

        if (Py.Truthy(t["pr"]) && !AutoMergeOff(t))
        {
            return false;
        }

        if (!keepRecord)
        {
            Unlink(record);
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
        var id = Py.Str(t["id"]);
        var n = Py.Str(t["pr"]);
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
                if (Py.AsString(pr["state"]) == "MERGED")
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
        var head = Py.Str(Py.Or(Gh.Seen(PrNumber(t))?["headRefOid"], Py.Or(t[TaskKeys.ApprovedSha], JsonValue.Create(string.Empty))));
        var cause = HumanCodes.ShortReason(why, 120);
        Emit(t, "error", Lang.L($"{id}: не удалось выключить автомерж PR #{n} ({cause}) — повторяю в каждом проходе",
            $"{id}: could not turn off auto-merge of PR #{n} ({cause}): it is tried again in each pass"),
            key: $"automerge_on:{head}");
        return false;
    }

    /// <summary>The record of the last approval, when it is for the commit <paramref name="head"/>; null otherwise.</summary>
    private JsonObject? ApprovalOf(JsonObject t, JsonNode? head) =>
        PyJson.Read(Store.ApprovedPath(Py.Str(t["id"]))) is JsonObject record && Py.Truthy(record["head"])
            && JsonNode.DeepEquals(record["head"], head)
            ? record
            : null;

    private static void ForgetApproval(JsonObject t)
    {
        t.Remove(TaskKeys.ApprovedSha);
        t.Remove(TaskKeys.ApprovedAt);
        t.Remove(TaskKeys.AwaitingMerge);
    }

    /// <summary>
    /// A person reviewed the PR after its approval (<c>approved_at</c>); a comment on a line is a review for GitHub too.
    /// </summary>
    private static bool ReviewedAfterApproval(JsonObject t, JsonObject pr) =>
        Py.Truthy(t[TaskKeys.ApprovedSha]) && (pr["reviews"] as JsonArray ?? []).OfType<JsonObject>()
            .Any(v => Comments.IsTrustedAuthor(v) && !Comments.IsServiceBot(v)
                && !(Py.AsString(v["body"]) ?? string.Empty).Contains(ReviewMarkerStart, StringComparison.Ordinal)
                && Time.After(Py.AsString(v["submittedAt"]), Py.AsString(t[TaskKeys.ApprovedAt])));

    // the PR goes back to the review queue; the round decides what the approval still covers
    private void ReviewAgain(JsonObject t, string note)
    {
        ReleaseLock(t);
        SetState(t, "ready", note);
    }
}
