using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// The reviewer: the brief, its answer, CI that ran beside it, the threads and the publication. A round that does not
/// approve ends here. An earlier approval of the same changes takes the place of the reviewer.
/// </summary>
internal sealed class ReviewerStep(RoundState state, CiStep ci)
{
    private readonly RoundSetup _setup = state.Setup;

    // the reviewer must confirm that it read all of a big diff
    private readonly bool _truncated = state.Changes.Diff.Length > ReviewTexts.BigDiffChars;

    /// <summary>What the reviewer gets, and what of the PR it covers.</summary>
    private sealed record Brief(string Text, (string HostedSid, string Input)? Resume, IReadOnlyList<JsonObject> ThreadComments,
        List<JsonObject> OpenThreads, long Amendments);

    public RoundApproval Run()
    {
        if (state.Reused is { } earlier)
        {
            return Reuse(earlier);
        }

        var brief = Prepare();
        var data = Ask(brief);
        if (state.Watch is { } watch)
        {
            // the answer of the reviewer is not published yet: a red CI ends the round as if there was no reviewer
            if (!watch.Done.IsSet)
            {
                _setup.Context.SetPhase("ci", new JsonObject { ["reviewed"] = true });
            }

            ci.Gate(watch.Result());
        }

        if (data is null)
        {
            throw new ReviewError(Lang.L("ревьюер остановлен, а CI зелёный: повторите takt review",
                "the reviewer is stopped, and CI is green: run takt review again"));
        }

        return Judge(brief, data);
    }

    private RoundApproval Reuse(ReviewApproval earlier) => new(
        new JsonObject
        {
            ["round"] = state.Done,
            ["max_rounds"] = state.MaxRounds,
            ["comments"] = new JsonArray(),
            ["open_threads"] = new JsonArray(),
            ["reused_approval"] = true,
            ["summary"] = Lang.L("изменения те же, что ревьюер уже одобрил: повторного ревью нет",
                "the changes are the same as the reviewer already approved: no second review"),
        },
        new InputSeen(earlier.Amendments, new HashSet<long>(), new HashSet<long>()));

    private Brief Prepare()
    {
        var (r, pr, cfg) = (_setup.Runner, _setup.Pr, _setup.Config);
        var baseBranch = _setup.BaseBranch;
        var threadComments = Threads.ReviewComments(r, pr); // again: the wait for CI can be long
        _setup.Outcome.NoteForeign(threadComments.Select(c => Comments.Foreign(c, "review_comment", state.Login)));
        var history = ReviewTexts.BuildHistory(state.Reviews, threadComments, state.Input.PrComments, reviewLogin: state.Login);
        var pending = state.Reviews.Count > 0
            ? Threads.OpenThreads(threadComments, Threads.ReviewThreads(r, pr), state.Login)
            : [];
        var task = _setup.FreshTask();
        var text = ReviewTexts.BuildBrief(pr, state.View, baseBranch, history, _truncated, state.Changes.Local);
        var outside = ReviewTexts.ForeignLine(_setup.Outcome.Foreign);
        var folders = Reviewer.Folders(cfg, task);
        _setup.Context.Folders = folders.Dirs;
        _setup.Context.BaseBranch = baseBranch;
        // the end of both briefs: the amendments, the open threads, the outside comments and the folders
        var rest = ReviewTexts.FormatAmendments(task) + "\n" + Threads.FormatOpenThreads(pending)
            + (outside.Length > 0 ? "\n" + outside : string.Empty) + folders.Block;
        text += "\n" + ReviewTexts.TaskContract(task) + "\n" + rest;
        // for the analysis; the reviewer does not need it
        File.WriteAllText(Path.Combine(_setup.Tmp, "review-brief.md"), AiflowJson.TextMode(text), new UTF8Encoding(false));

        var commitExists = _setup.Seams.CommitExists
            ?? ((runner, sha) => ReviewTexts.CommitExists(runner, sha, _setup.Seams.Which("git")));
        var sessionMode = cfg.ContainsKey("reviewer_session") ? cfg["reviewer_session"] : JsonValue.Create("continue");
        // only a round in a session holder has a session to go on with; CallReviewer checks that it is of this CLI
        var earlier = JsonRead.AsString(sessionMode) == "continue"
            ? ReviewTexts.EarlierRound(_setup.Root, _setup.Task, pr, state.Done, state.Reviews, sha => commitExists(r, sha))
            : null;
        (string HostedSid, string Input)? resume = earlier is { } e
            ? (e.HostedSid, ReviewTexts.FollowupBrief(pr, state.View, baseBranch, state.Number, state.MaxRounds, e.Head,
                state.Head ?? string.Empty, history, _truncated) + "\n" + rest)
            : null;
        return new Brief(text, resume, threadComments, pending, ReviewTexts.LastAmendment(task));
    }

    /// <summary>The answer of the reviewer; null: a red CI stopped it, or its failure does not matter because of a red CI.</summary>
    private JsonObject? Ask(Brief brief)
    {
        var (cfg, watch) = (_setup.Config, state.Watch);
        _setup.Context.SetPhase("reviewer", new JsonObject { ["round"] = state.Number });
        var model = JsonRead.Truthy(cfg["reviewer_model"]) ? JsonRead.Str(cfg["reviewer_model"]) : string.Empty;
        var idle = cfg.ContainsKey("reviewer_idle_minutes") ? RoundValues.Float(JsonRead.Or(cfg["reviewer_idle_minutes"], null)) : 5;
        var timeout = JsonRead.Truthy(cfg["reviewer_timeout_minutes"]) ? RoundValues.Float(cfg["reviewer_timeout_minutes"]) : 45;
        var call = _setup.Seams.CallReviewer ?? ((runner, c, pn, rd, mr, m, b, t, i, to, cancel, res) =>
            Reviewer.CallReviewer(runner, c, pn, rd, mr, m, b, t, i, to, cancel: cancel, resume: res, hosted: _setup.Seams.Hosted));
        try
        {
            return call(_setup.Runner, _setup.Context, _setup.Pr, state.Number, state.MaxRounds, model, brief.Text, _setup.Tmp, idle,
                timeout, watch is null ? null : watch.Red, brief.Resume);
        }
        catch (ReviewCancelled)
        {
            return null; // CI ended not green while the reviewer read: its answer is not needed
        }
        catch (Exception e) when (e is ReviewError or RunTimeoutException && watch?.Red() == true)
        {
            return null; // with a red CI the failure of the reviewer does not matter: the worker needs the outcome of CI
        }
    }

    private RoundApproval Judge(Brief brief, JsonObject data)
    {
        var (r, pr, cfg) = (_setup.Runner, _setup.Pr, _setup.Config);
        var (verdict, comments, summary) = ReviewPublish.Normalize(data, _truncated);
        var verdicts = Threads.ThreadVerdicts(data);
        var nitRounds = (int)(JsonRead.Int(JsonRead.Or(cfg.ContainsKey("nit_rounds") ? cfg["nit_rounds"] : 1, null)) ?? 0);
        string VerdictWith(List<JsonObject> open) =>
            MergeHelpers.FinalVerdict(verdict, comments, open, (int)state.Number, (int)state.MaxRounds, nitRounds);

        // While the reviewer worked, people may have added something: no approval past it, and nothing is posted before
        // this check. The findings of a round that does not approve are published all the same.
        var now = _setup.ReadInput(state.Login);
        var read = brief.ThreadComments.Select(c => JsonRead.Int(c["id"]) ?? 0).ToHashSet();
        if (VerdictWith(Threads.JudgeThreads(brief.OpenThreads, verdicts).StillOpen) == "approve")
        {
            var late = ReviewTexts.HumanInput(now, state.CommentsFloor, _setup.FreshTask(), state.Login,
                new InputSeen(brief.Amendments, new HashSet<long>(), read));
            if (late.Count > 0)
            {
                state.EndWithHumanInput(late, "people wrote during the review: ", state.Done);
            }
        }

        var (answers, stillOpen) = Threads.JudgeThreads(brief.OpenThreads, verdicts,
            ReviewTexts.ThreadsWithNewInput(now, read, state.Login));
        var final = VerdictWith(stillOpen);
        Threads.PostAnswers(r, pr, answers, _setup.Tmp);
        read.UnionWith(now.ThreadComments.Select(c => JsonRead.Int(c["id"]) ?? 0));
        var seen = new InputSeen(brief.Amendments, answers.Where(a => a.Accepted).Select(a => a.CommentId).ToHashSet(), read);

        var model = JsonRead.Truthy(cfg["reviewer_model"]) ? JsonRead.Str(cfg["reviewer_model"]) : string.Empty;
        var reviewer = ReviewPublish.FormatReviewer(_setup.Context.Tool, model);
        var posted = ReviewPublish.Publish(r, pr, state.Head, final, state.Number, state.MaxRounds, summary, comments,
            state.Changes.Lines, _setup.Tmp, _setup.Identity, reviewer);
        _setup.Outcome.AttachSnapshotRunner(r, state.Login);
        var result = new JsonObject
        {
            ["round"] = state.Number,
            ["max_rounds"] = state.MaxRounds,
            ["summary"] = summary,
            ["comments"] = new JsonArray([.. posted]),
            ["open_threads"] = new JsonArray([.. stillOpen.Select(t => (JsonNode)new JsonObject
            {
                ["comment_id"] = t["comment_id"]?.DeepClone(),
                ["file"] = t["path"]?.DeepClone(),
                ["line"] = t["line"]?.DeepClone(),
                ["reason"] = t["reason"]?.DeepClone(),
            })]),
        };
        if (final != "approve")
        {
            _setup.Outcome.Finish("changes_requested", data: result);
        }

        return new RoundApproval(result, seen);
    }
}
