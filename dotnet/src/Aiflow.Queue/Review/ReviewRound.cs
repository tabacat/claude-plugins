using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// One AI review round of a pull request (<c>aiflow review --pr N</c>, <c>main</c> of <c>review.py</c>): PR open → queue
/// pause → round limit → human input → CI → protected paths → the reviewer → the review → human input again → the merge.
/// The merge takes only the commit and the input of people that the approval covers. A diff the reviewer has approved is
/// not reviewed again after a merge of the base branch (git patch-id). Prints the JSON for the worker; the final
/// statuses go to <c>.aiflow/&lt;task&gt;/report.json</c> by themselves. Unknown and unchecked is blocking (fail-closed).
/// The steps are in <c>Review/Round/</c>: they share one <see cref="RoundState"/>, and each may end the round
/// (<see cref="RoundOutcome"/>).
/// </summary>
public static class ReviewRound
{
    /// <summary><c>TERMINAL</c>. <c>blocked</c>: approved, but a person's "changes requested" is in force.</summary>
    public static readonly IReadOnlySet<string> Terminal =
        new HashSet<string> { "approved", "limit_reached", "already_closed", "error", "blocked" };

    /// <summary><c>REPORTED</c>: the statuses the queue learns about: the final ones and those where the worker does not decide.</summary>
    public static readonly IReadOnlySet<string> Reported = new HashSet<string>(Terminal) { "paused", "no_ci", "ci_rerun" };

    /// <summary><c>IDENTITIES</c>: who publishes the review: the own gh account or a bot with its own token.</summary>
    public static readonly IReadOnlyList<string> Identities = ["self", "bot"];

    /// <summary><c>HUMAN_INPUT_REPEATS</c>: the same human comment goes back to the worker this many times in a row.</summary>
    public const int HumanInputRepeats = 3;

    /// <summary><c>load_token</c> without the error: the token of the bot or empty.</summary>
    public static string ReadBotToken()
    {
        var token = (Environment.GetEnvironmentVariable("REVIEW_BOT_TOKEN") ?? string.Empty).Trim(Reviewer.PyWhitespace);
        if (token.Length == 0)
        {
            var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "ai-review", "token");
            if (File.Exists(f))
            {
                token = File.ReadAllText(f, Encoding.UTF8).Trim(Reviewer.PyWhitespace);
            }
        }

        return token;
    }

    /// <summary>
    /// <c>main</c>: <c>aiflow review --pr N</c>. Writes the result as JSON to <paramref name="stdout"/>; the exit code is
    /// that of the end of the round (1 for an error and no CI, else 0), 2 for wrong arguments.
    /// </summary>
    public static int Main(IReadOnlyList<string> argv, TextWriter stdout, TextWriter stderr, ReviewRoundSeams? seams = null)
    {
        seams ??= new ReviewRoundSeams();
        if (ReviewArgs.Parse(argv, stdout, stderr) is not { } pr)
        {
            return argv.Any(a => a is "-h" or "--help") ? 0 : 2;
        }

        var ctx = new ReviewContext(seams.Clock) { Pr = pr };
        var outcome = new RoundOutcome(ctx, stdout);
        try
        {
            using var setup = RoundSetup.Create(seams, ctx, outcome, pr);
            try
            {
                Steps(setup);
            }
            catch (RunTimeoutException e)
            {
                var what = Path.GetFileNameWithoutExtension(e.Args.Count > 0 ? e.Args[0] : string.Empty);
                var seconds = ((long)e.Seconds).ToString(CultureInfo.InvariantCulture);
                outcome.Error(Lang.L($"{what} не ответил за {seconds} с и был остановлен",
                    $"{what} did not answer in {seconds} s and was stopped"));
            }
            catch (Exception e) when (e is ReviewError or AiflowError or JsonException or KeyNotFoundException or IOException
                or UnauthorizedAccessException or Win32Exception)
            {
                outcome.Error(e.Message); // ReviewerStalled is a ReviewError too
            }

            return 0;
        }
        catch (ReviewFinished f)
        {
            return f.Code;
        }
    }

    /// <summary>The steps from the view of the PR to the merge; every way out is <see cref="RoundOutcome.Finish"/>.</summary>
    private static void Steps(RoundSetup setup)
    {
        var state = PreconditionsStep.Run(setup);
        try
        {
            LimitsStep.Run(state);
            var violations = ProtectedPathsStep.Violations(state);
            var ci = new CiStep(state);
            ci.Run(violations.Count > 0);
            ProtectedPathsStep.Publish(state, violations);
            var approval = new ReviewerStep(state, ci).Run();
            state.RecordApproval(approval.Seen);
            new MergeStep(state, approval).Run();
        }
        finally
        {
            state.Watch?.Stop();
        }
    }

    /// <summary>Python's <c>format(x, "g")</c>: 6 significant digits, no trailing zeros, exponent form outside 1e-4 … 1e6.</summary>
    internal static string FormatG(double x) => x.ToString("G6", CultureInfo.InvariantCulture).Replace('E', 'e');
}
