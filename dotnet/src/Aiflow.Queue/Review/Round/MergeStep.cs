using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// The merge of an approved PR, one at a time: under a common lock the pause and the hold are checked, that the branch is
/// not behind the base and that people wrote nothing new. The merge takes only the commit of the round.
/// </summary>
internal sealed class MergeStep(RoundState state, RoundApproval approval)
{
    private readonly RoundSetup _setup = state.Setup;

    /// <summary>What came after the approval and stops the merge.</summary>
    private sealed record NewInput(List<JsonObject> Human, List<string> ChangesRequestedBy)
    {
        public bool Any => Human.Count > 0 || ChangesRequestedBy.Count > 0;
    }

    [DoesNotReturn]
    public void Run()
    {
        _setup.Context.SetPhase("merge");
        var gate = new FileLock(Path.Combine(Store.StateDir(_setup.Root), "merge.lock"), clock: _setup.Seams.Clock);
        if (!gate.Acquire(waitSeconds: 180))
        {
            throw new ReviewError(Lang.L("мерж занят другим PR дольше 3 минут", "another PR holds the merge for more than 3 minutes"));
        }

        string merge;
        try
        {
            EndIfNotNow();
            EndOnInput(ReadNewInput());
            merge = _setup.Seams.TryMerge(_setup.Runner, _setup.Pr, state.Head);
            if (merge == "auto_merge_enabled")
            {
                CheckAgain();
            }
        }
        finally
        {
            gate.Release();
        }

        if (merge == "conflict")
        {
            FinishApproved("merge_conflict", new JsonObject
            {
                ["message"] = "approved, but there is a conflict with the base branch: merge the base branch "
                    + "into the PR branch and resolve it (no rebase, no force push)",
            });
        }

        _setup.Outcome.Finish("approved", data: RoundValues.With(new JsonObject { ["merge"] = merge }, approval.Result));
    }

    // the queue is paused, the task is on hold or the branch is behind the base
    private void EndIfNotNow()
    {
        var reasons = _setup.Pauses();
        if (reasons.Count > 0)
        {
            FinishApproved("paused", new JsonObject
            {
                ["reasons"] = RoundValues.Strings(reasons),
                ["message"] = "approved, but " + ReviewTexts.PauseMessage(reasons),
            });
        }

        if (Held())
        {
            FinishHeld();
        }

        if (MergeHelpers.BehindBase(_setup.Runner, _setup.BaseBranch, state.Head ?? string.Empty) > 0)
        {
            FinishApproved("merge_conflict", new JsonObject
            {
                ["message"] = "approved, but the base branch moved ahead: git fetch, git merge of the base "
                    + "branch (no rebase, no force push), tests, push and aiflow review again. "
                    + "The same changes get no second review",
            });
        }
    }

    // GitHub merges later by itself: what came while auto-merge was turned on must turn it off
    private void CheckAgain()
    {
        NewInput found;
        try
        {
            found = ReadNewInput();
        }
        catch (Exception e) when (e is not ReviewFinished)
        {
            AutoMergeOffOrError();
            throw;
        }

        var held = Held();
        if (!held && !found.Any)
        {
            return;
        }

        AutoMergeOffOrError();
        if (held)
        {
            FinishHeld();
        }

        EndOnInput(found);
    }

    private NewInput ReadNewInput()
    {
        var now = _setup.ReadInput(state.Login);
        return new NewInput(
            ReviewTexts.HumanInput(now, state.CommentsFloor, _setup.FreshTask(), state.Login, approval.Seen),
            ReviewTexts.ChangesRequestedBy(now.Reviews, state.Login));
    }

    private void EndOnInput(NewInput found)
    {
        if (found.Human.Count > 0)
        {
            // the result of a published approval is in the PR; a reused one published nothing
            if (state.Reused is null)
            {
                _setup.Outcome.GiveOneMoreRound(state.Number);
            }

            state.EndWithHumanInput(found.Human, "the changes were approved, but people wrote after that: ", state.Number);
        }

        if (found.ChangesRequestedBy.Count > 0)
        {
            var who = string.Join(", ", found.ChangesRequestedBy);
            FinishApproved("blocked", new JsonObject
            {
                ["changes_requested_by"] = RoundValues.Strings(found.ChangesRequestedBy),
                ["message"] = Lang.L($"AI-ревью одобрило PR, но мерж ждёт человека: {who} запросил(и) изменения на GitHub. "
                    + "Нужно одобрить PR или отклонить (dismiss) это ревью, затем повторить задачу",
                    $"the AI review approved the PR, but the merge waits for a person: {who} requested changes on GitHub. "
                    + "Approve the PR or dismiss that review, then retry the task"),
            });
        }
    }

    private void AutoMergeOffOrError()
    {
        if (!MergeHelpers.AutoMergeOff(_setup.Runner, _setup.Pr))
        {
            _setup.DropApproval();
            _setup.Outcome.Error(PreconditionsStep.AutoMergeStaysOn());
        }
    }

    private bool Held() => ReviewTexts.TaskHeld(_setup.Store, _setup.Task);

    [DoesNotReturn]
    private void FinishHeld() => FinishApproved("paused", new JsonObject
    {
        ["reasons"] = new JsonArray("task_hold"),
        ["message"] = "approved, but " + ReviewTexts.HoldMessage(),
    });

    // the end of an approved round without the merge: the result of the review and why it is not merged
    [DoesNotReturn]
    private void FinishApproved(string status, JsonObject why) =>
        _setup.Outcome.Finish(status, data: RoundValues.With(approval.Result, why));
}
