using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>The seam of the reviewer call of <see cref="ReviewRound.Main"/>.</summary>
public delegate JsonObject RoundReviewerCall(IReviewRunner r, ReviewContext ctx, long pr, long rnd, long maxRounds, string model,
    string brief, string tmp, double idleMinutes, double timeoutMinutes, Func<bool>? cancel, (string HostedSid, string Input)? resume);

/// <summary>What <see cref="ReviewRound.Main"/> takes from outside; the tests give fakes.</summary>
public sealed class ReviewRoundSeams
{
    /// <summary>The project root; throws <see cref="AiflowError"/> outside a repository.</summary>
    public Func<string> RepoRoot { get; init; } = () => ProcessRunner.RepoRoot();

    /// <summary>Finds a program on <c>PATH</c>; null: there is none.</summary>
    public Func<string, string?> Which { get; init; } = ProcessRunner.Which;

    /// <summary>Finds the opencode program; null: there is none.</summary>
    public Func<string?> OpencodeExe { get; init; } = () => Opencode.Exe();

    /// <summary>Whether this opencode takes <c>--variant</c> (<see cref="Opencode.TakesVariant"/>).</summary>
    public Func<string, bool> TakesVariant { get; init; } = exe => Opencode.TakesVariant(exe);

    /// <summary>The top of the working copy (<see cref="Reviewer.WorkTop"/>).</summary>
    public Func<string> WorkTop { get; init; } = () => Reviewer.WorkTop();

    /// <summary>Makes the runner of gh and opencode: (gh, opencode, bot token or null, cwd).</summary>
    public Func<string, string, string?, string, IReviewRunner> Runner { get; init; } =
        (gh, oc, token, cwd) => new ReviewRunner(gh, oc, token, cwd);

    /// <summary>
    /// The bot token of <c>review_identity: bot</c>: <c>REVIEW_BOT_TOKEN</c>, else <c>~/.config/ai-review/token</c>;
    /// empty when there is none.
    /// </summary>
    public Func<string> BotToken { get; init; } = ReviewRound.ReadBotToken;

    /// <summary>The call of the reviewer; null: <see cref="Reviewer.CallReviewer"/>.</summary>
    public RoundReviewerCall? CallReviewer { get; init; }

    /// <summary>The seams of the reviewer's holder session (<see cref="Reviewer.CallReviewer"/>); null: the real ones.</summary>
    public Aiflow.Tools.Sessions.HostedSeams? Hosted { get; init; }

    /// <summary>The fingerprint of a diff (<see cref="MergeHelpers.PatchId"/>).</summary>
    public Func<IReviewRunner, string, string?> PatchId { get; init; } = MergeHelpers.PatchId;

    /// <summary>
    /// Is a commit in the working copy; null: <see cref="ReviewTexts.CommitExists"/> with git from <see cref="Which"/>.
    /// </summary>
    public Func<IReviewRunner, string, bool>? CommitExists { get; init; }

    /// <summary>
    /// Waits for the checks to appear: (runner, pr, required, seconds); null: <see cref="CiChecks.ChecksAppear"/>.
    /// </summary>
    public Func<IReviewRunner, long, bool, double, List<JsonObject>>? ChecksAppear { get; init; }

    /// <summary>Starts CI again when no check appeared (<see cref="CiChecks.KickCi"/>).</summary>
    public Func<IReviewRunner, long, string, string?> KickCi { get; init; } = CiChecks.KickCi;

    /// <summary>Merges the PR (<see cref="MergeHelpers.TryMerge"/>).</summary>
    public Func<IReviewRunner, long, string?, string> TryMerge { get; init; } = MergeHelpers.TryMerge;

    /// <summary>The clock of the results, the phase and the waits.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The sleep of the waits for CI in the main thread.</summary>
    public Action<TimeSpan> Sleep { get; init; } = Thread.Sleep;

    /// <summary>The seconds between two looks at the checks.</summary>
    public double CiPollSeconds { get; init; } = CiChecks.CiPollSeconds;
}
