using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>The seam of the reviewer call of <see cref="ReviewRound.Main"/> (<c>call_reviewer</c> of a code review round).</summary>
public delegate JsonObject RoundReviewerCall(IReviewRunner r, ReviewContext ctx, long pr, long rnd, long maxRounds, string model,
    string brief, string tmp, double idleMinutes, double timeoutMinutes, Func<bool>? cancel, (string HostedSid, string Input)? resume);

/// <summary>What <see cref="ReviewRound.Main"/> takes from outside; the tests give fakes.</summary>
public sealed class ReviewRoundSeams
{
    /// <summary><c>repo_root</c>: throws <see cref="AiflowError"/> outside a repository.</summary>
    public Func<string> RepoRoot { get; init; } = () => ProcessRunner.RepoRoot();

    /// <summary><c>shutil.which</c>.</summary>
    public Func<string, string?> Which { get; init; } = ProcessRunner.Which;

    /// <summary><c>opencode_exe</c>.</summary>
    public Func<string?> OpencodeExe { get; init; } = () => Opencode.Exe();

    /// <summary>Whether this opencode takes <c>--variant</c> (<see cref="Opencode.TakesVariant"/>).</summary>
    public Func<string, bool> TakesVariant { get; init; } = exe => Opencode.TakesVariant(exe);

    /// <summary><c>work_top</c>.</summary>
    public Func<string> WorkTop { get; init; } = () => Reviewer.WorkTop();

    /// <summary>Makes the runner of gh and opencode: (gh, opencode, bot token or null, cwd).</summary>
    public Func<string, string, string?, string, IReviewRunner> Runner { get; init; } =
        (gh, oc, token, cwd) => new ReviewRunner(gh, oc, token, cwd);

    /// <summary>
    /// The bot token of <c>review_identity: bot</c> (<c>load_token</c>): <c>REVIEW_BOT_TOKEN</c>, else
    /// <c>~/.config/ai-review/token</c>; empty when there is none.
    /// </summary>
    public Func<string> BotToken { get; init; } = ReviewRound.ReadBotToken;

    /// <summary><c>call_reviewer</c>; null: the real one.</summary>
    public RoundReviewerCall? CallReviewer { get; init; }

    /// <summary>The seams of the reviewer's holder session (<see cref="Reviewer.CallReviewer"/>); null: the real ones.</summary>
    public Aiflow.Tools.Sessions.HostedSeams? Hosted { get; init; }

    /// <summary><c>patch_id</c>.</summary>
    public Func<IReviewRunner, string, string?> PatchId { get; init; } = MergeHelpers.PatchId;

    /// <summary><c>commit_exists</c>; null: <see cref="ReviewTexts.CommitExists"/> with git from <see cref="Which"/>.</summary>
    public Func<IReviewRunner, string, bool>? CommitExists { get; init; }

    /// <summary><c>checks_appear</c> (runner, pr, required, seconds); null: <see cref="CiChecks.ChecksAppear"/>.</summary>
    public Func<IReviewRunner, long, bool, double, List<JsonObject>>? ChecksAppear { get; init; }

    /// <summary><c>kick_ci</c>.</summary>
    public Func<IReviewRunner, long, string, string?> KickCi { get; init; } = CiChecks.KickCi;

    /// <summary><c>try_merge</c>.</summary>
    public Func<IReviewRunner, long, string?, string> TryMerge { get; init; } = MergeHelpers.TryMerge;

    /// <summary>The clock of the results, the phase and the waits.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary><c>time.sleep</c> of the waits for CI in the main thread.</summary>
    public Action<TimeSpan> Sleep { get; init; } = Thread.Sleep;

    /// <summary><c>CI_POLL_SECONDS</c>.</summary>
    public double CiPollSeconds { get; init; } = CiChecks.CiPollSeconds;
}
