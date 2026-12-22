using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>The changes of the PR.</summary>
/// <param name="Diff">The diff for the reviewer.</param>
/// <param name="Files">Every path the PR touches.</param>
/// <param name="Local">The diff came from git, not from GitHub.</param>
/// <param name="Lines">The lines where GitHub takes inline comments.</param>
/// <param name="PatchId">The fingerprint of the diff; null or empty: unknown.</param>
internal sealed record RoundChanges(string Diff, IReadOnlyList<string> Files, bool Local, Dictionary<string, HashSet<int>> Lines,
    string? PatchId);

/// <summary>An approval: the result for the worker and the input of people that it covers.</summary>
internal sealed record RoundApproval(JsonObject Result, InputSeen Seen);

/// <summary>
/// The state of a round from the view of the PR on. Three kinds of values:
/// <list type="bullet">
/// <item>read once, they never change: everything without a setter;</item>
/// <item>changed by the round: <see cref="Head"/>, <see cref="MaxRounds"/>, <see cref="Watch"/>, the round number of the
/// end (<see cref="ReviewContext.Round"/>) and the outside comments (<see cref="RoundOutcome.Foreign"/>);</item>
/// <item>read again at each use, so never kept here: the task, the pauses, the hold and the input of people
/// (<see cref="RoundSetup.FreshTask"/>, <see cref="RoundSetup.Pauses"/>, <see cref="RoundSetup.ReadInput"/>).</item>
/// </list>
/// </summary>
internal sealed class RoundState(RoundSetup setup, string login, JsonObject view, PrInput input, RoundChanges changes,
    ReviewApproval? reused)
{
    public RoundSetup Setup { get; } = setup;

    /// <summary>The account that publishes the review.</summary>
    public string Login { get; } = login;

    /// <summary>The PR as GitHub gave it at the start; its <c>headRefOid</c> follows <see cref="Head"/>.</summary>
    public JsonObject View { get; } = view;

    /// <summary>What people had written at the start of the round.</summary>
    public PrInput Input { get; } = input;

    public RoundChanges Changes { get; } = changes;

    /// <summary>The earlier approval of the same changes: there is no second review. Null: the reviewer works.</summary>
    public ReviewApproval? Reused { get; } = reused;

    /// <summary>The published reviews of the earlier rounds.</summary>
    public List<JsonObject> Reviews { get; } = Threads.BotReviews(input.Reviews, login);

    /// <summary>How many rounds are done.</summary>
    public long Done => Reviews.Count;

    /// <summary>The number of this round; a reused approval keeps the number of its round.</summary>
    public long Number => Reused is null ? Done + 1 : Done;

    /// <summary>Older comments of people are the discussion of the plan.</summary>
    public string? CommentsFloor { get; } =
        JsonRead.Truthy(setup.Task?["comments_floor"]) ? JsonRead.Str(setup.Task!["comments_floor"]) : null;

    /// <summary>The commit of the round.</summary>
    public string? Head { get; private set; } = JsonRead.AsString(view["headRefOid"]);

    /// <summary>The round limit; a merge of the base branch raises it.</summary>
    public long MaxRounds { get; set; } = setup.MaxRounds;

    /// <summary>The wait for CI beside the reviewer; null: CI has ended already.</summary>
    public CiWatch? Watch { get; set; }

    /// <summary>The round itself pushed a commit (an empty one, for CI).</summary>
    public void MoveHead(string head)
    {
        Head = head;
        View["headRefOid"] = head;
    }

    /// <summary>The end with the input of people: the approval, if there is one, does not cover it any more.</summary>
    [DoesNotReturn]
    public void EndWithHumanInput(IReadOnlyList<JsonObject> human, string why, long round)
    {
        Setup.DropApproval();
        Setup.Outcome.HumanInput(human, why, round);
    }

    /// <summary>The record of the approval: the queue accepts the approval only with it, for exactly this commit.</summary>
    public void RecordApproval(InputSeen seen)
    {
        if (Setup.ApprovedFile is { } file)
        {
            new ReviewApproval(Changes.PatchId, Number, Head, Time.Iso(Setup.Context.Clock), seen.Amendments).Write(file);
        }
    }
}
