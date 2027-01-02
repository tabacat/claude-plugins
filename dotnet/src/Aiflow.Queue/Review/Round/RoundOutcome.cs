using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// The round is over. It is an exception, caught by <see cref="ReviewRound.Main"/>, so that the <c>finally</c> blocks
/// on the way out still run.
/// </summary>
public sealed class ReviewFinished(string status, int code) : Exception(status)
{
    public string Status { get; } = status;

    public int Code { get; } = code;
}

/// <summary>
/// The end of a round. Every way out goes through <see cref="Finish"/>, and every file of the end is written here:
/// <c>review.json</c>, the report of the task, the JSON for the worker on stdout and <c>merge_round.json</c>.
/// </summary>
internal sealed class RoundOutcome(ReviewContext ctx, TextWriter stdout)
{
    // the comments of outside accounts seen in this round (login and link, never the text): review.json lists them,
    // the queue tells the user about each
    private readonly List<JsonObject> _foreign = [];

    private IReviewRunner? _snapshotRunner;

    private string? _snapshotLogin;

    public IReadOnlyList<JsonObject> Foreign => _foreign;

    /// <summary>Attaches the runner and reviewer login so <see cref="Finish"/> can refresh GitHub threads in the snapshot.</summary>
    public void AttachSnapshotRunner(IReviewRunner runner, string? login) => (_snapshotRunner, _snapshotLogin) = (runner, login);

    /// <summary>
    /// The bot reviews on the PR when the round ended with <c>merge_conflict</c>, or with <c>human_input</c> after a
    /// published approval: <c>{"reviews": n}</c>.
    /// </summary>
    public static string MergeRoundPath(string root, string tid) => Path.Combine(Store.StateDir(root), tid, "merge_round.json");

    public void NoteForeign(IEnumerable<JsonObject?> items)
    {
        foreach (var f in items.OfType<JsonObject>())
        {
            if (!_foreign.Any(x => JsonRead.Str(x["id"]) == JsonRead.Str(f["id"]) && JsonRead.Str(x["kind"]) == JsonRead.Str(f["kind"])))
            {
                _foreign.Add(f);
            }
        }
    }

    [DoesNotReturn]
    public void Finish(string status, int code = 0, JsonObject? data = null)
    {
        var output = new JsonObject { ["status"] = status };
        foreach (var (key, value) in data ?? [])
        {
            output[key] = value?.DeepClone();
        }

        ctx.SetPhase(null);
        if (ctx.Root is { } root && ctx.Task is { } task)
        {
            try
            {
                var tid = JsonRead.Str(task["id"]);
                var file = new JsonObject { ["at"] = Time.Iso(ctx.Clock), ["pr"] = ctx.Pr, ["round"] = ctx.Round };
                foreach (var (key, value) in output)
                {
                    file[key] = value?.DeepClone();
                }

                if (_foreign.Count > 0)
                {
                    file["foreign_comments"] = new JsonArray([.. _foreign.Select(f => (JsonNode)f.DeepClone())]);
                }

                AiflowJson.Write(Path.Combine(Store.StateDir(root), tid, "review.json"), file);
                if (ctx.Pr is { } pr)
                {
                    try
                    {
                        ReviewSnapshot.Record(new Store(root, ctx.Clock), tid, pr, status, file,
                            ctx.ReviewerHostedSid ?? ctx.ReviewerSession, _snapshotRunner, _snapshotLogin, ctx.Clock);
                    }
                    catch
                    {
                        // snapshot persistence must not fail the review round
                    }
                }

                if (status == "merge_conflict")
                {
                    // the worker merges the base branch now: the review after it gets one round past the limit
                    WriteMergeRound(root, tid, ctx.Round);
                }

                if (ReviewRound.Reported.Contains(status))
                {
                    var summary = JsonRead.Truthy(output["message"]) ? JsonRead.Str(output["message"])
                        : JsonRead.Truthy(output["summary"]) ? JsonRead.Str(output["summary"]) : status;
                    Reports.WriteReport(root, tid, "worker", status, ctx.Pr, summary, clock: ctx.Clock);
                }
            }
            catch (Exception e)
            {
                output["report_error"] = e.Message; // the report must not break the output for the worker
            }
        }

        stdout.Write(AiflowJson.Text(output));
        throw new ReviewFinished(status, code);
    }

    [DoesNotReturn]
    public void Error(string message) => Finish("error", 1, new JsonObject { ["message"] = message });

    /// <summary>The end with the input of people. <paramref name="round"/>: the round of <c>review.json</c>.</summary>
    [DoesNotReturn]
    public void HumanInput(IReadOnlyList<JsonObject> human, string why, long round)
    {
        ctx.Round = round;
        Finish("human_input", data: new JsonObject
        {
            ["comments"] = new JsonArray([.. human.Select(h => h.DeepClone())]),
            ["message"] = why + "do what each item asks. Answer an item with a comment_id in its thread: takt reply --pr "
                + $"{ctx.Pr} --comment-id <id> --body-file <file>. Answer the others with one PR comment that starts with "
                + "<!-- ai-review-reply -->. Then run the review again (this did not use a round)",
        });
    }

    /// <summary>
    /// The review <paramref name="round"/> approved the PR and its result is published, but the round ends with new input of
    /// people: the round after it is not counted against the limit.
    /// </summary>
    public void GiveOneMoreRound(long round)
    {
        if (ctx.Root is { } root && ctx.Task is { } task)
        {
            WriteMergeRound(root, JsonRead.Str(task["id"]), round);
        }
    }

    private void WriteMergeRound(string root, string tid, long? round) =>
        AiflowJson.Write(MergeRoundPath(root, tid), new JsonObject { ["reviews"] = round, ["at"] = Time.Iso(ctx.Clock) });
}
