using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// What a round has before its first question about the PR: the project, the task, the tools, who publishes the review and
/// the temporary folder. Nothing here changes during the round; what must not be kept (the task, the pauses) has a method
/// that reads it again.
/// </summary>
internal sealed class RoundSetup : IDisposable
{
    public required ReviewRoundSeams Seams { get; init; }

    public required ReviewContext Context { get; init; }

    public required RoundOutcome Outcome { get; init; }

    public required IReviewRunner Runner { get; init; }

    public required string Root { get; init; }

    public required Store Store { get; init; }

    public required JsonObject Config { get; init; }

    /// <summary>The task of the PR as it was at the start of the round; null: the PR has no task.</summary>
    public required JsonObject? Task { get; init; }

    /// <summary>The round limit of the config and the rounds the user added.</summary>
    public required long MaxRounds { get; init; }

    /// <summary>Who publishes the review: <c>self</c> or <c>bot</c>.</summary>
    public required string Identity { get; init; }

    public required string Tmp { get; init; }

    public required long Pr { get; init; }

    public string PrText => Pr.ToString(CultureInfo.InvariantCulture);

    public string? TaskId => Task is null ? null : JsonRead.Str(Task["id"]);

    /// <summary>The path of the record of the approval; null for a PR without a task.</summary>
    public string? ApprovedFile => TaskId is { } tid ? Store.ApprovedPath(tid) : null;

    public string BaseBranch => JsonRead.Str(Config["base_branch"]);

    /// <summary>Reads the project and checks the tools; what is missing ends the round.</summary>
    public static RoundSetup Create(ReviewRoundSeams seams, ReviewContext ctx, RoundOutcome outcome, long pr)
    {
        var root = RepoRoot(seams, outcome);
        ctx.Root = root;
        var store = new Store(root, ctx.Clock);
        var cfg = store.Config();
        var task = Reviewer.FindTask(root, pr);
        ctx.Task = task;
        // extra_rounds: the rounds the human gave with the "Retry" button after the limit was used up
        var maxRounds = (JsonRead.Int(cfg["max_rounds"]) ?? 0) + (JsonRead.Int(JsonRead.Or(task?["extra_rounds"], null)) ?? 0);

        var gh = seams.Which("gh");
        var (tool, toolError) = ReviewerTools.Resolve(cfg, seams.Which, seams.OpencodeExe, seams.TakesVariant);
        if (string.IsNullOrEmpty(gh))
        {
            outcome.Error(tool?.IsOpencode == false ? Lang.L("нужен gh", "gh is needed")
                : Lang.L("нужны gh и opencode", "gh and opencode are needed"));
        }

        if (tool is null)
        {
            outcome.Error(toolError!);
        }

        ctx.Tool = tool;
        var identity = ReadIdentity(cfg, outcome);
        var token = identity == "bot" ? ReadToken(seams, outcome) : null;
        var runner = seams.Runner(gh, tool.Exe, token, seams.WorkTop());
        if (ReviewerTools.LoginError(runner, tool) is { } signIn)
        {
            outcome.Error(signIn);
        }

        return new RoundSetup
        {
            Seams = seams,
            Context = ctx,
            Outcome = outcome,
            Runner = runner,
            Root = root,
            Store = store,
            Config = cfg,
            Task = task,
            MaxRounds = maxRounds,
            Identity = identity,
            Pr = pr,
            Tmp = Directory.CreateTempSubdirectory("aiflow-review-").FullName,
        };
    }

    /// <summary>The task as it is now: amendments come while the round runs.</summary>
    public JsonObject? FreshTask() => TaskId is { } tid ? Store.Task(tid) ?? Task : null;

    /// <summary>
    /// The reasons why the queue is paused now (by hand, a red base branch, a limit): neither the review nor the merge.
    /// The task that fixes the red branch is not stopped by that pause.
    /// </summary>
    public List<string> Pauses() => TaskStates.BlockingPauses(Store.Queue()["pauses"] as JsonObject, Task);

    public void EndIfPaused()
    {
        var reasons = Pauses();
        if (reasons.Count > 0)
        {
            Outcome.Finish("paused",
                data: new JsonObject { ["reasons"] = RoundValues.Strings(reasons), ["message"] = ReviewTexts.PauseMessage(reasons) });
        }
    }

    /// <summary>
    /// The subscription of the reviewer waits for the permission of the user: the round ends before the reviewer. Only at
    /// the start: a round that runs finishes, with its merge.
    /// </summary>
    public void EndIfReviewerHeld()
    {
        if (LimitGate.Read().Of(ReviewerTools.Id(Config), JsonRead.AsString(Config["reviewer_model"])) is { } provider)
        {
            Outcome.Finish("paused", data: new JsonObject
            {
                ["reasons"] = RoundValues.Strings([ReviewTexts.LimitApproval]),
                ["message"] = ReviewTexts.LimitMessage(provider),
            });
        }
    }

    /// <summary>
    /// What people wrote in the PR, read now; <paramref name="view"/>: the PR with its comments when it was read already.
    /// The outside accounts in it are noted for the user.
    /// </summary>
    public PrInput ReadInput(string login, JsonObject? view = null)
    {
        view ??= Runner.GhJson("pr", "view", PrText, "--json", "comments") as JsonObject;
        if (view is null || !view.ContainsKey("comments"))
        {
            throw new ReviewError(Lang.L("не удалось прочитать комментарии PR", "could not read the comments of the PR"));
        }

        var input = new PrInput([.. (JsonRead.Or(view["comments"], null) as JsonArray ?? []).OfType<JsonObject>()],
            Threads.ReviewComments(Runner, Pr), Threads.Reviews(Runner, Pr), () => Threads.ReviewThreads(Runner, Pr));
        Outcome.NoteForeign(input.PrComments.Select(c => Comments.Foreign(c, "comment", login)));
        Outcome.NoteForeign(input.ThreadComments.Select(c => Comments.Foreign(c, "review_comment", login)));
        Outcome.NoteForeign(Threads.ForeignReviews(input.Reviews, login));
        return input;
    }

    public void LabelNeedsHuman()
    {
        var label = JsonRead.Str((Config["labels"] as JsonObject)?["needs_human"]);
        Runner.GhRun(["label", "create", label, "--color", "D93F0B", "--force"], check: false);
        Runner.GhRun(["pr", "edit", PrText, "--add-label", label], check: false);
    }

    /// <summary>The approval does not cover the PR as it is now: its record is deleted.</summary>
    public void DropApproval()
    {
        if (ApprovedFile is { } file)
        {
            ReviewApproval.Delete(file);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Tmp, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a temporary folder that stays does no harm
        }
    }

    private static string RepoRoot(ReviewRoundSeams seams, RoundOutcome outcome)
    {
        try
        {
            return seams.RepoRoot();
        }
        catch (AiflowError e)
        {
            outcome.Error(e.Message);
            throw;
        }
    }

    private static string ReadIdentity(JsonObject cfg, RoundOutcome outcome)
    {
        var node = JsonRead.Or(cfg["review_identity"], JsonValue.Create("self"));
        var identity = JsonRead.AsString(node);
        if (identity is null || !ReviewRound.Identities.Contains(identity))
        {
            var shown = node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? TextTools.Quoted(identity!) : JsonRead.Str(node);
            outcome.Error(Lang.L($"review_identity в .aiflow/config.json: {shown}, ожидается self или bot",
                $"review_identity in .aiflow/config.json: {shown}, self or bot is expected"));
        }

        return identity;
    }

    private static string ReadToken(ReviewRoundSeams seams, RoundOutcome outcome)
    {
        var token = seams.BotToken();
        if (string.IsNullOrEmpty(token))
        {
            outcome.Error(Lang.L("нет токена бота: REVIEW_BOT_TOKEN или ~/.config/ai-review/token",
                "no bot token: REVIEW_BOT_TOKEN or ~/.config/ai-review/token"));
        }

        return token;
    }
}
