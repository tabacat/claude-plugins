using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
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

/// <summary>
/// <c>finish</c> of <c>review.py</c>: the round is over. Python ends it with <c>sys.exit</c>, so the <c>finally</c>
/// blocks still run; here an exception, caught by <see cref="ReviewRound.Main"/>, does the same.
/// </summary>
public sealed class ReviewFinished(string status, int code) : Exception(status)
{
    public string Status { get; } = status;

    public int Code { get; } = code;
}

/// <summary>
/// One AI review round of a pull request (<c>aiflow review --pr N</c>, <c>main</c> of <c>review.py</c>): PR open → queue
/// pause → round limit → human input → CI → protected paths → the reviewer → the review → human input again → the merge.
/// The merge takes only the commit and the input of people that the approval covers. A diff the reviewer has approved is
/// not reviewed again after a merge of the base branch (git patch-id). Prints the JSON for the worker; the final
/// statuses go to <c>.aiflow/&lt;task&gt;/report.json</c> by themselves. Unknown and unchecked is blocking (fail-closed).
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

    private const string Usage = "usage: aiflow review [-h] --pr PR";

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
    /// that of <c>finish</c> (1 for an error and no CI, else 0), 2 for wrong arguments.
    /// </summary>
    public static int Main(IReadOnlyList<string> argv, TextWriter stdout, TextWriter stderr, ReviewRoundSeams? seams = null)
    {
        seams ??= new ReviewRoundSeams();
        if (ParseArgs(argv, stdout, stderr) is not { } prNumber)
        {
            return argv.Any(a => a is "-h" or "--help") ? 0 : 2;
        }

        var clock = seams.Clock;
        var ctx = new ReviewContext(clock) { Pr = prNumber };

        // the comments of outside accounts seen in this round (login and link, never the text): review.json lists them,
        // the queue tells the user about each
        var foreign = new List<JsonObject>();

        void NoteForeign(IEnumerable<JsonObject?> items)
        {
            foreach (var f in items.OfType<JsonObject>())
            {
                if (!foreign.Any(x => Py.Str(x["id"]) == Py.Str(f["id"]) && Py.Str(x["kind"]) == Py.Str(f["kind"])))
                {
                    foreign.Add(f);
                }
            }
        }

        void Finish(string status, int code = 0, JsonObject? data = null)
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
                    var tid = Py.Str(task["id"]);
                    var file = new JsonObject { ["at"] = Time.Iso(clock), ["pr"] = ctx.Pr, ["round"] = ctx.Round };
                    foreach (var (key, value) in output)
                    {
                        file[key] = value?.DeepClone();
                    }

                    if (foreign.Count > 0)
                    {
                        file["foreign_comments"] = new JsonArray([.. foreign.Select(f => (JsonNode)f.DeepClone())]);
                    }

                    PyJson.Write(Path.Combine(Store.StateDir(root), tid, "review.json"), file);
                    if (status == "merge_conflict")
                    {
                        // the worker merges the base branch now: the review after it gets one round past the limit
                        PyJson.Write(MergeRoundPath(root, tid), new JsonObject { ["reviews"] = ctx.Round, ["at"] = Time.Iso(clock) });
                    }

                    if (Reported.Contains(status))
                    {
                        var summary = Py.Truthy(output["message"]) ? Py.Str(output["message"])
                            : Py.Truthy(output["summary"]) ? Py.Str(output["summary"]) : status;
                        Reports.WriteReport(root, tid, "worker", status, ctx.Pr, summary, clock: clock);
                    }
                }
                catch (Exception e)
                {
                    output["report_error"] = e.Message; // the report must not break the output for the worker
                }
            }

            stdout.Write(PyJson.Text(output));
            throw new ReviewFinished(status, code);
        }

        // The end with the input of people: the approval, if there is one, does not cover it any more.
        void FinishHumanInput(IReadOnlyList<JsonObject> human, string why, string? approvedFile, long round)
        {
            if (approvedFile is not null && File.Exists(approvedFile))
            {
                File.Delete(approvedFile);
            }

            ctx.Round = round;
            Finish("human_input", data: new JsonObject
            {
                ["comments"] = new JsonArray([.. human.Select(h => h.DeepClone())]),
                ["message"] = why + "do what each item asks. Answer an item with a comment_id in its thread: aiflow reply --pr "
                    + $"{ctx.Pr} --comment-id <id> --body-file <file>. Answer the others with one PR comment that starts with "
                    + "<!-- ai-review-reply -->. Then run the review again (this did not use a round)",
            });
        }

        // What people wrote in the PR, read now. The outside accounts in it are noted for the user.
        PrInput ReadInput(IReviewRunner r, string login, JsonObject? view = null)
        {
            view ??= r.GhJson("pr", "view", prNumber.ToString(CultureInfo.InvariantCulture), "--json", "comments") as JsonObject;
            if (view is null || !view.ContainsKey("comments"))
            {
                throw new ReviewError(Lang.L("не удалось прочитать комментарии PR", "could not read the comments of the PR"));
            }

            var input = new PrInput([.. (Py.Or(view["comments"], null) as JsonArray ?? []).OfType<JsonObject>()],
                Threads.ReviewComments(r, prNumber), Threads.Reviews(r, prNumber), () => Threads.ReviewThreads(r, prNumber));
            NoteForeign(input.PrComments.Select(c => Comments.Foreign(c, "comment", login)));
            NoteForeign(input.ThreadComments.Select(c => Comments.Foreign(c, "review_comment", login)));
            NoteForeign(Threads.ForeignReviews(input.Reviews, login));
            return input;
        }

        CiWatch? watch = null;
        string? tmp = null;
        try
        {
            string root;
            try
            {
                root = seams.RepoRoot();
            }
            catch (AiflowError e)
            {
                Finish("error", 1, new JsonObject { ["message"] = e.Message });
                return 1;
            }

            ctx.Root = root;
            var store = new Store(root, clock);
            var cfg = store.Config();
            var task = Reviewer.FindTask(root, prNumber);
            ctx.Task = task;
            // extra_rounds: the rounds the human gave with the "Retry" button after the limit was used up
            var maxRounds = (Py.Int(cfg["max_rounds"]) ?? 0) + (Py.Int(Py.Or(task?["extra_rounds"], null)) ?? 0);

            var gh = seams.Which("gh");
            var (tool, toolError) = ReviewerTools.Resolve(cfg, seams.Which, seams.OpencodeExe, seams.TakesVariant);
            if (string.IsNullOrEmpty(gh))
            {
                Finish("error", 1, Message(tool?.IsOpencode == false ? Lang.L("нужен gh", "gh is needed")
                    : Lang.L("нужны gh и opencode", "gh and opencode are needed")));
            }

            if (tool is null)
            {
                Finish("error", 1, Message(toolError!));
            }

            ctx.Tool = tool;
            var oc = tool!.Exe;

            var identityNode = Py.Or(cfg["review_identity"], JsonValue.Create("self"));
            var identity = Py.AsString(identityNode);
            if (identity is null || !Identities.Contains(identity))
            {
                var shown = identityNode is JsonValue v && v.GetValueKind() == JsonValueKind.String ? Py.Repr(identity!) : Py.Str(identityNode);
                Finish("error", 1, Message(Lang.L($"review_identity в .aiflow/config.json: {shown}, ожидается self или bot",
                    $"review_identity in .aiflow/config.json: {shown}, self or bot is expected")));
            }

            string? token = null;
            if (identity == "bot")
            {
                token = seams.BotToken();
                if (string.IsNullOrEmpty(token))
                {
                    Finish("error", 1, Message(Lang.L("нет токена бота: REVIEW_BOT_TOKEN или ~/.config/ai-review/token",
                        "no bot token: REVIEW_BOT_TOKEN or ~/.config/ai-review/token")));
                }
            }

            var r = seams.Runner(gh!, oc, token, seams.WorkTop());
            if (ReviewerTools.LoginError(r, tool) is { } signIn)
            {
                Finish("error", 1, Message(signIn));
            }

            tmp = Directory.CreateTempSubdirectory("aiflow-review-").FullName;
            try
            {
                Round(r, root, store, cfg, task, (long)maxRounds, identity!, tmp);
            }
            catch (RunTimeoutException e)
            {
                var what = Path.GetFileNameWithoutExtension(e.Args.Count > 0 ? e.Args[0] : string.Empty);
                var seconds = ((long)e.Seconds).ToString(CultureInfo.InvariantCulture);
                Finish("error", 1, Message(Lang.L($"{what} не ответил за {seconds} с и был остановлен",
                    $"{what} did not answer in {seconds} s and was stopped")));
            }
            catch (Exception e) when (e is ReviewError or AiflowError or JsonException or KeyNotFoundException or IOException
                or UnauthorizedAccessException or Win32Exception)
            {
                Finish("error", 1, Message(e.Message)); // ReviewerStalled is a ReviewError too
            }

            return 0;
        }
        catch (ReviewFinished f)
        {
            return f.Code;
        }
        finally
        {
            watch?.Stop();
            if (tmp is not null)
            {
                try
                {
                    Directory.Delete(tmp, recursive: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // ignore_errors
                }
            }
        }

        // The round itself, from the PR view to the merge; every way out is Finish.
        void Round(IReviewRunner r, string root, Store store, JsonObject cfg, JsonObject? task, long maxRounds, string identity,
            string tmp)
        {
            var n = prNumber.ToString(CultureInfo.InvariantCulture);
            var login = r.GhRun(["api", "user", "--jq", ".login"]).Stdout.Trim(Reviewer.PyWhitespace);
            var pr = r.GhJson("pr", "view", n, "--json", "state,title,body,comments,headRefOid,author,autoMergeRequest") as JsonObject
                ?? throw new ReviewError("'NoneType' object has no attribute 'get'");
            if (Py.AsString(pr["state"]) != "OPEN")
            {
                Finish("already_closed", data: new JsonObject { ["state"] = pr["state"]?.DeepClone() });
            }

            // GitHub must not merge the PR while it is reviewed: only the merge step of a round turns auto-merge on
            if (pr["autoMergeRequest"] is not null && !MergeHelpers.AutoMergeOff(r, prNumber))
            {
                Finish("error", 1, Message(AutoMergeStaysOn()));
            }

            if (identity == "bot" && Py.AsString((Py.Or(pr["author"], null) as JsonObject)?["login"]) == login)
            {
                Finish("error", 1, Message(Lang.L("PR создан ботом — бот не может его одобрить. "
                    + "Создавайте PR своим аккаунтом или переключите review_identity на self",
                    "the PR is created by the bot, and the bot cannot approve it. "
                    + "Create PRs with your account or switch review_identity to self")));
            }

            var tid = task is null ? null : Py.Str(task["id"]);

            void NeedsHumanLabel()
            {
                var label = Py.Str((cfg["labels"] as JsonObject)?["needs_human"]);
                r.GhRun(["label", "create", label, "--color", "D93F0B", "--force"], check: false);
                r.GhRun(["pr", "edit", n, "--add-label", label], check: false);
            }

            // the task as it is now: amendments come while the round runs
            JsonObject? FreshTask() => tid is null ? null : store.Task(tid) ?? task;

            List<string> Pauses() => TaskStates.BlockingPauses(store.Queue()["pauses"] as JsonObject, task);

            // the queue is paused (by hand, a red base branch, a limit): neither the review nor the merge. The task that
            // fixes the red branch is not stopped by that pause
            var reasons = Pauses();
            if (reasons.Count > 0)
            {
                Finish("paused", data: new JsonObject { ["reasons"] = Strings(reasons), ["message"] = ReviewTexts.PauseMessage(reasons) });
            }

            var input = ReadInput(r, login, pr);
            var reviews = Threads.BotReviews(input.Reviews, login);
            long done = reviews.Count;
            var head = Py.AsString(pr["headRefOid"]);
            var (diff, files, localDiff, exactDiff) = MergeHelpers.PrDiff(r, prNumber, Py.Str(cfg["base_branch"]), head);
            var lines = MergeHelpers.DiffLines(diff);

            // the same diff the reviewer has approved (after a merge of the base branch that moved ahead): no second
            // review. The approval must cover the amendments too: a new round has them in its brief
            var pid = seams.PatchId(r, exactDiff);
            var approvedFile = tid is null ? null : store.ApprovedPath(tid);
            var record = approvedFile is null ? null : PyJson.Read(approvedFile) as JsonObject;
            var lastActive = Amendments.Active(FreshTask() ?? []).Select(a => Py.Int(a["n"]) ?? long.MaxValue).DefaultIfEmpty(0).Max();
            var reuse = !string.IsNullOrEmpty(pid) && Py.AsString(record?["patch_id"]) == pid
                && (Py.Int(record!["amendments"]) ?? 0) >= lastActive;
            if (approvedFile is not null && !reuse && File.Exists(approvedFile))
            {
                File.Delete(approvedFile);
            }

            // a merge of the base branch was needed (merge_conflict) and no review came after it: one round more, even past the
            // limit. The merge changes the diff, and without this round the approved PR stops at the limit
            if (tid is not null && Py.Int((PyJson.Read(MergeRoundPath(root, tid)) as JsonObject)?["reviews"]) is { } merged
                && done <= merged)
            {
                maxRounds = Math.Max(maxRounds, merged + 1);
            }

            if (done >= maxRounds && !reuse)
            {
                NeedsHumanLabel();
                Finish("limit_reached", data: new JsonObject
                {
                    ["rounds_done"] = done,
                    ["max_rounds"] = maxRounds,
                    ["message"] = Lang.L("лимит раундов исчерпан, PR помечен needs-human",
                        "the review round limit is used up, the PR is labeled needs-human"),
                });
            }

            var rnd = reuse ? done : done + 1;
            ctx.Round = rnd;

            // the input of people the worker has not answered yet. The amendments are not checked here: the brief of the
            // reviewer has them
            var floor = Py.Truthy(task?["comments_floor"]) ? Py.Str(task!["comments_floor"]) : null;
            var human = ReviewTexts.HumanInput(input, floor, task, login);
            if (human.Count > 0)
            {
                ctx.Round = done;
                var key = Py.Truthy(human[^1]["at"]) ? Py.Str(human[^1]["at"]) : string.Empty;
                if (tid is not null && MergeHelpers.BumpStreak(root, tid, "human_input", key) > HumanInputRepeats)
                {
                    Finish("error", 1, Message(Lang.L("комментарий человека возвращается исполнителю уже "
                        + $"{HumanInputRepeats} раза, а ответа с <!-- ai-review-reply --> нет",
                        $"the human comment went back to the worker {HumanInputRepeats} times, "
                        + "and there is no reply with <!-- ai-review-reply -->")));
                }

                FinishHumanInput(human, string.Empty, approvedFile, done);
            }

            var required = CiChecks.CiRequired(cfg, r.Cwd);
            var appear = cfg.ContainsKey("ci_appear_minutes") ? Float(Py.Or(cfg["ci_appear_minutes"], null)) : 10;
            var ciTimeout = Float(cfg["ci_timeout_minutes"]);

            bool CiBad(string? state) => state is "fail" or "pending" || (state == "none" && required);

            // The outcome of CI. Not green: the round ends here and is not spent.
            void CiGate((string State, List<JsonObject> Failed) outcome)
            {
                var (state, failed) = outcome;
                var names = new JsonArray([.. failed.Select(c => c["name"]?.DeepClone())]);
                if (state == "none" && required)
                {
                    ctx.Round = done;
                    var g = FormatG(appear);
                    Finish("no_ci", 1, new JsonObject
                    {
                        ["waited_minutes"] = appear,
                        ["message"] = Lang.L($"за {g} мин после push на PR не появилось ни одной проверки CI, а без неё мержить нельзя "
                            + "(задания, пропущенные условием if, проверками не считаются)",
                            $"no CI check appeared on the PR in {g} min after the push, and without CI the PR "
                            + "cannot be merged (jobs skipped by an if condition are not checks)"),
                    });
                }

                if (state == "pending")
                {
                    ctx.Round = done;
                    // while we waited, the queue stopped (CI runners offline, the branch turned red): not a review failure
                    var paused = Pauses();
                    if (paused.Count > 0)
                    {
                        Finish("paused", data: new JsonObject { ["reasons"] = Strings(paused), ["message"] = ReviewTexts.PauseMessage(paused) });
                    }

                    var minutes = Py.Str(cfg["ci_timeout_minutes"]);
                    Finish("error", 1, Message(Lang.L($"CI не завершился за {minutes} мин", $"CI did not finish in {minutes} min")));
                }

                if (state == "fail")
                {
                    ctx.Round = done;

                    // A runner failure is not the code's fault: no ci_failed count and no worker. The reruns are counted by
                    // the record of the project: so it was, the count of the task was reset by the outcome ci_failed and
                    // never reached the limit
                    var infra = CiChecks.CiInfra(r, failed);
                    if (infra.Count > 0)
                    {
                        var jobs = Py.Sorted(infra.Values.SelectMany(v => v.Jobs).Distinct()).ToList();
                        var spent = CiInfraRecord.Exhausted(CiInfraRecord.Read(root), jobs, CiChecks.CiInfraReruns);
                        if (spent.Count > 0)
                        {
                            NeedsHumanLabel();
                            var jobsText = string.Join(", ", spent);
                            var n = CiChecks.CiInfraReruns;
                            Finish("limit_reached", data: new JsonObject
                            {
                                ["failed"] = names.DeepClone(),
                                ["jobs"] = new JsonArray([.. spent.Select(j => JsonValue.Create(j))]),
                                ["message"] = Lang.L($"CI: задания {jobsText} упали без единого упавшего шага и после "
                                    + $"{n} перезапусков — раннер для них не приходит. Больше не "
                                    + "перезапускаю, PR помечен needs-human: поднимите раннер или уберите задание "
                                    + "из workflow",
                                    $"CI: the jobs {jobsText} failed without a failed step after {n} "
                                    + "reruns too: no runner comes for them. I do not rerun them again, the PR is "
                                    + "labeled needs-human: bring the runner back or remove the job from the "
                                    + "workflow"),
                            });
                        }

                        foreach (var runId in infra.Keys)
                        {
                            r.GhRun(["run", "rerun", runId, "--failed"], check: false);
                        }

                        var url = failed.Select(c => c["link"]).Where(Py.Truthy).Select(Py.Str).FirstOrDefault() ?? string.Empty;
                        CiInfraRecord.Bump(root, jobs, url);
                        var what = string.Join("; ", infra.Values.Select(v => v.Text));
                        Finish("ci_rerun", data: new JsonObject
                        {
                            ["failed"] = names.DeepClone(),
                            ["message"] = Lang.L($"CI упал не из-за кода — задания без единого упавшего шага: {what}. Упавшие "
                                + "задания перезапущены; ревью повторится само",
                                $"CI failed not because of the code: jobs without a failed step: {what}. The "
                                + "failed jobs were rerun; the review runs again by itself"),
                        });
                    }

                    var limit = Py.Int(Py.Or(cfg["max_ci_fixes"], null)) ?? 0;
                    if (tid is not null && limit != 0 && MergeHelpers.BumpStreak(root, tid, "ci_failed") > limit)
                    {
                        NeedsHumanLabel();
                        Finish("limit_reached", data: new JsonObject
                        {
                            ["failed"] = names.DeepClone(),
                            ["message"] = Lang.L($"CI красный {limit} раз подряд: починить не удаётся, PR помечен needs-human",
                                $"CI failed {limit} times in a row: it cannot be fixed, the PR is labeled needs-human"),
                        });
                    }

                    Finish("ci_failed", data: new JsonObject { ["failed"] = names.DeepClone(), ["logs"] = CiChecks.FailedLogs(r, failed) });
                }

                if (state == "pass")
                {
                    CiChecks.ForgetPassedJobs(r, root, prNumber);
                }

                if (tid is not null)
                {
                    MergeHelpers.ClearStreak(root, tid);
                }
            }

            var protectedPaths = StringList(cfg["protected_paths"]);
            var allowed = StringList(Py.Or(task?["allowed_protected_paths"], null));
            var viol = files.Where(f => Globs.PathMatches(f, protectedPaths) && !Globs.PathMatches(f, allowed)).ToList();

            // GitHub runs no pull_request workflow for a PR that conflicts with the base branch: the checks never appear.
            // So it was: the queue waited for them, pushed an empty commit and called a human "no CI".
            void EndOnConflict()
            {
                if (!MergeHelpers.PrConflicting(r, prNumber))
                {
                    return;
                }

                ctx.Round = done;
                Finish("merge_conflict", data: new JsonObject
                {
                    ["message"] = "there is a conflict with the base branch, and GitHub runs no CI for the PR until it is "
                        + "resolved: merge the base branch into the PR branch and resolve it (no rebase, no force push), "
                        + "tests, push and aiflow review again",
                });
            }

            // The conflict is read again on each turn of the wait: right after a push or a merge into the base GitHub
            // answers mergeable UNKNOWN and computes it later. So it was: the first read was UNKNOWN, and the round
            // waited for checks that could not come.
            List<JsonObject> ChecksAppear() => seams.ChecksAppear is { } appearSeam
                ? appearSeam(r, prNumber, required, appear * 60)
                : CiChecks.ChecksAppear(r, prNumber, ctx, required, appear * 60, seams.Sleep, clock, EndOnConflict);

            // CI. The checks must appear before the reviewer starts: without them there is no merge, and the reviewer would
            // work in vain. Their end is awaited together with the reviewer when it is needed: the build and the reading of
            // the diff take 5–10 minutes each, and one after the other is twice as long.
            EndOnConflict();

            var checks = ChecksAppear();
            if (checks.Count == 0 && required && appear != 0 && head is not null && head.Length > 0)
            {
                var kicked = seams.KickCi(r, prNumber, head); // GitHub may have lost the PR event: one empty commit
                if (!string.IsNullOrEmpty(kicked))
                {
                    head = kicked;
                    pr["headRefOid"] = kicked;
                    checks = ChecksAppear();
                }
            }

            if (CiChecks.PendingChecks(checks) && (!cfg.ContainsKey("review_during_ci") || Py.Truthy(cfg["review_during_ci"]))
                && viol.Count == 0 && !reuse)
            {
                watch = new CiWatch(r, prNumber, ciTimeout, checks, CiBad, clock, seams.CiPollSeconds);
            }
            else
            {
                CiGate(CiChecks.ChecksFinish(r, prNumber, ciTimeout, checks, seams.Sleep, null, ctx, clock, seams.CiPollSeconds));
            }

            // protected paths: without the model
            if (viol.Count > 0)
            {
                var id = Py.Truthy(task?["id"]) ? Py.Str(task!["id"]) : "<id>";
                var cs = viol.Select(f => new JsonObject
                {
                    ["severity"] = "blocking",
                    ["file"] = f,
                    ["line"] = null,
                    ["text"] = ReviewTexts.ProtectedPathFinding(id, f),
                }).ToList();
                var violPosted = ReviewPublish.Publish(r, prNumber, head, "changes", rnd, maxRounds,
                    "Protected paths are changed.", cs, new Dictionary<string, HashSet<int>>(), tmp,
                    identity);
                Finish("changes_requested", data: new JsonObject
                {
                    ["round"] = rnd,
                    ["max_rounds"] = maxRounds,
                    ["summary"] = Lang.L("защищённые пути", "protected paths"),
                    ["comments"] = new JsonArray([.. violPosted]),
                });
            }

            JsonObject result;
            InputSeen seen;
            if (reuse)
            {
                seen = new InputSeen(Py.Int(record!["amendments"]) ?? 0, new HashSet<long>(), new HashSet<long>());
                result = new JsonObject
                {
                    ["round"] = done,
                    ["max_rounds"] = maxRounds,
                    ["comments"] = new JsonArray(),
                    ["open_threads"] = new JsonArray(),
                    ["reused_approval"] = true,
                    ["summary"] = Lang.L("изменения те же, что ревьюер уже одобрил: повторного ревью нет",
                        "the changes are the same as the reviewer already approved: no second review"),
                };
            }
            else
            {
                (result, seen) = Review(r, root, cfg, task, FreshTask, pr, login, reviews, input.PrComments, floor, diff, lines, head,
                    done, rnd, maxRounds, identity, tmp, watch, CiGate, localDiff, approvedFile);
            }

            // the record of the approval: the queue accepts the approval only with it, for exactly this commit
            if (approvedFile is not null)
            {
                PyJson.Write(approvedFile, new JsonObject
                {
                    ["patch_id"] = pid ?? string.Empty,
                    ["round"] = rnd,
                    ["head"] = head,
                    ["at"] = Time.Iso(clock),
                    ["amendments"] = seen.Amendments,
                });
            }

            // What came after the approval and stops the merge. The result of a published approval is in the PR: the round
            // after this end is not counted against the limit.
            (List<JsonObject> Human, List<string> By) NewInput()
            {
                var now = ReadInput(r, login);
                return (ReviewTexts.HumanInput(now, floor, FreshTask(), login, seen), ReviewTexts.ChangesRequestedBy(now.Reviews, login));
            }

            void EndOnInput((List<JsonObject> Human, List<string> By) found)
            {
                if (found.Human.Count > 0)
                {
                    if (tid is not null && !reuse)
                    {
                        PyJson.Write(MergeRoundPath(root, tid), new JsonObject { ["reviews"] = rnd, ["at"] = Time.Iso(clock) });
                    }

                    FinishHumanInput(found.Human, "the changes were approved, but people wrote after that: ", approvedFile, rnd);
                }

                if (found.By.Count > 0)
                {
                    var who = string.Join(", ", found.By);
                    Finish("blocked", data: With(result, new JsonObject
                    {
                        ["changes_requested_by"] = Strings(found.By),
                        ["message"] = Lang.L($"AI-ревью одобрило PR, но мерж ждёт человека: {who} запросил(и) изменения на GitHub. "
                            + "Нужно одобрить PR или отклонить (dismiss) это ревью, затем повторить задачу",
                            $"the AI review approved the PR, but the merge waits for a person: {who} requested changes on GitHub. "
                            + "Approve the PR or dismiss that review, then retry the task"),
                    }));
                }
            }

            void AutoMergeOffOrError()
            {
                if (!MergeHelpers.AutoMergeOff(r, prNumber))
                {
                    if (approvedFile is not null)
                    {
                        File.Delete(approvedFile);
                    }

                    Finish("error", 1, Message(AutoMergeStaysOn()));
                }
            }

            // The merge, one at a time: under a common lock the pause is checked, that the branch is not behind the base and
            // that people wrote nothing new.
            ctx.SetPhase("merge");
            var gate = new FileLock(Path.Combine(Store.StateDir(root), "merge.lock"), clock: clock);
            if (!gate.Acquire(waitSeconds: 180))
            {
                throw new ReviewError(Lang.L("мерж занят другим PR дольше 3 минут", "another PR holds the merge for more than 3 minutes"));
            }

            string merge;
            try
            {
                reasons = Pauses();
                if (reasons.Count > 0)
                {
                    Finish("paused", data: With(result, new JsonObject
                    {
                        ["reasons"] = Strings(reasons),
                        ["message"] = "approved, but " + ReviewTexts.PauseMessage(reasons),
                    }));
                }

                if (ReviewTexts.TaskHeld(store, task))
                {
                    Finish("paused", data: With(result, HoldData()));
                }

                if (MergeHelpers.BehindBase(r, Py.Str(cfg["base_branch"]), head ?? string.Empty) > 0)
                {
                    Finish("merge_conflict", data: With(result, new JsonObject
                    {
                        ["message"] = "approved, but the base branch moved ahead: git fetch, git merge of the base "
                            + "branch (no rebase, no force push), tests, push and aiflow review again. "
                            + "The same changes get no second review",
                    }));
                }

                EndOnInput(NewInput());
                merge = seams.TryMerge(r, prNumber, head);
                if (merge == "auto_merge_enabled")
                {
                    // GitHub merges later by itself: what came while auto-merge was turned on must turn it off
                    (List<JsonObject> Human, List<string> By) found;
                    try
                    {
                        found = NewInput();
                    }
                    catch (Exception e) when (e is not ReviewFinished)
                    {
                        AutoMergeOffOrError();
                        throw;
                    }

                    var held = ReviewTexts.TaskHeld(store, task);
                    if (held || found.Human.Count > 0 || found.By.Count > 0)
                    {
                        AutoMergeOffOrError();
                        if (held)
                        {
                            Finish("paused", data: With(result, HoldData()));
                        }

                        EndOnInput(found);
                    }
                }
            }
            finally
            {
                gate.Release();
            }

            if (merge == "conflict")
            {
                Finish("merge_conflict", data: With(result, new JsonObject
                {
                    ["message"] = "approved, but there is a conflict with the base branch: merge the base branch "
                        + "into the PR branch and resolve it (no rebase, no force push)",
                }));
            }

            Finish("approved", data: With(new JsonObject { ["merge"] = merge }, result));
        }

        // The reviewer's round: the brief, the reviewer, the threads, the publication. → the result of an approval and the
        // input it covers.
        (JsonObject Result, InputSeen Seen) Review(IReviewRunner r, string root, JsonObject cfg, JsonObject? task, Func<JsonObject?> taskNow,
            JsonObject pr, string login, List<JsonObject> reviews, IReadOnlyList<JsonObject> comments, string? floor, string diff,
            Dictionary<string, HashSet<int>> lines, string? head, long done, long rnd, long maxRounds, string identity, string tmp,
            CiWatch? watch, Action<(string, List<JsonObject>)> ciGate, bool localDiff, string? approvedFile)
        {
            var baseBranch = Py.Str(cfg["base_branch"]);
            var threadComments = Threads.ReviewComments(r, prNumber); // again: the wait for CI can be long
            NoteForeign(threadComments.Select(c => Comments.Foreign(c, "review_comment", login)));
            var history = ReviewTexts.BuildHistory(reviews, threadComments, comments, reviewLogin: login);
            var pending = reviews.Count > 0 ? Threads.OpenThreads(threadComments, Threads.ReviewThreads(r, prNumber), login) : [];
            var truncated = diff.Length > ReviewTexts.BigDiffChars; // the reviewer must confirm that it read all of it
            var freshTask = taskNow();
            var amendments = ReviewTexts.LastAmendment(freshTask);
            var brief = ReviewTexts.BuildBrief(prNumber, pr, baseBranch, history, truncated, localDiff);
            var outside = ReviewTexts.ForeignLine(foreign);
            var folders = Reviewer.Folders(cfg, freshTask);
            ctx.Folders = folders.Dirs;
            ctx.BaseBranch = baseBranch;
            brief += "\n" + ReviewTexts.TaskContract(freshTask) + "\n" + ReviewTexts.FormatAmendments(freshTask) + "\n"
                + Threads.FormatOpenThreads(pending) + (outside.Length > 0 ? "\n" + outside : string.Empty) + folders.Block;
            // for the analysis; the reviewer does not need it
            File.WriteAllText(Path.Combine(tmp, "review-brief.md"), PyJson.TextMode(brief), new UTF8Encoding(false));
            (string HostedSid, string Input)? resume = null;
            var commitExists = seams.CommitExists
                ?? ((runner, sha) => ReviewTexts.CommitExists(runner, sha, seams.Which("git")));
            var sessionMode = cfg.ContainsKey("reviewer_session") ? cfg["reviewer_session"] : JsonValue.Create("continue");
            // only a round in a session holder has a session to go on with; CallReviewer checks that it is of this CLI
            var earlier = Py.AsString(sessionMode) == "continue"
                ? ReviewTexts.EarlierRound(root, task, prNumber, done, reviews, sha => commitExists(r, sha))
                : null;
            if (earlier is { } e)
            {
                var again = ReviewTexts.FollowupBrief(prNumber, pr, baseBranch, rnd, maxRounds, e.Head, head ?? string.Empty, history,
                    truncated);
                resume = (e.HostedSid, again + "\n" + ReviewTexts.FormatAmendments(freshTask) + "\n" + Threads.FormatOpenThreads(pending)
                    + (outside.Length > 0 ? "\n" + outside : string.Empty) + folders.Block);
            }

            ctx.SetPhase("reviewer", new JsonObject { ["round"] = rnd });
            JsonObject? data = null;
            var model = Py.Truthy(cfg["reviewer_model"]) ? Py.Str(cfg["reviewer_model"]) : string.Empty;
            var idle = cfg.ContainsKey("reviewer_idle_minutes") ? Float(Py.Or(cfg["reviewer_idle_minutes"], null)) : 5;
            var timeout = Py.Truthy(cfg["reviewer_timeout_minutes"]) ? Float(cfg["reviewer_timeout_minutes"]) : 45;
            var call = seams.CallReviewer ?? ((runner, c, pn, rd, mr, m, b, t, i, to, cancel, res) =>
                Reviewer.CallReviewer(runner, c, pn, rd, mr, m, b, t, i, to, cancel: cancel, resume: res, hosted: seams.Hosted));
            try
            {
                data = call(r, ctx, prNumber, rnd, maxRounds, model, brief, tmp, idle, timeout, watch is null ? null : (Func<bool>)watch.Red, resume);
            }
            catch (ReviewCancelled)
            {
                // CI ended not green while the reviewer read: its answer is not needed
            }
            catch (Exception ex) when (ex is ReviewError or RunTimeoutException)
            {
                if (!(watch is not null && watch.Red()))
                {
                    throw; // with a red CI the failure of the reviewer does not matter: the worker needs the outcome of CI
                }
            }

            if (watch is not null)
            {
                // the answer of the reviewer is not published yet: a red CI ends the round as if there was no reviewer
                if (!watch.Done.IsSet)
                {
                    ctx.SetPhase("ci", new JsonObject { ["reviewed"] = true });
                }

                ciGate(watch.Result());
            }

            if (data is null)
            {
                throw new ReviewError(Lang.L("ревьюер остановлен, а CI зелёный: повторите aiflow review",
                    "the reviewer is stopped, and CI is green: run aiflow review again"));
            }

            var (verdict, cs, summary) = ReviewPublish.Normalize(data, truncated);
            var verdicts = Threads.ThreadVerdicts(data);
            var nitRounds = (int)(Py.Int(Py.Or(cfg.ContainsKey("nit_rounds") ? cfg["nit_rounds"] : 1, null)) ?? 0);
            string Outcome(List<JsonObject> open) => MergeHelpers.FinalVerdict(verdict, cs, open, (int)rnd, (int)maxRounds, nitRounds);

            // While the reviewer worked, people may have added something: no approval past it, and nothing is posted before
            // this check. The findings of a round that does not approve are published all the same.
            var now = ReadInput(r, login);
            var read = threadComments.Select(c => Py.Int(c["id"]) ?? 0).ToHashSet();
            if (Outcome(Threads.JudgeThreads(pending, verdicts).StillOpen) == "approve")
            {
                var late = ReviewTexts.HumanInput(now, floor, taskNow(), login, new InputSeen(amendments, new HashSet<long>(), read));
                if (late.Count > 0)
                {
                    FinishHumanInput(late, "people wrote during the review: ", approvedFile, done);
                }
            }

            var (answers, stillOpen) = Threads.JudgeThreads(pending, verdicts, ReviewTexts.ThreadsWithNewInput(now, read, login));
            verdict = Outcome(stillOpen);
            Threads.PostAnswers(r, prNumber, answers, tmp);
            read.UnionWith(now.ThreadComments.Select(c => Py.Int(c["id"]) ?? 0));
            var seen = new InputSeen(amendments, answers.Where(a => a.Accepted).Select(a => a.CommentId).ToHashSet(), read);

            var posted = ReviewPublish.Publish(r, prNumber, head, verdict, rnd, maxRounds, summary, cs, lines, tmp, identity);
            var result = new JsonObject
            {
                ["round"] = rnd,
                ["max_rounds"] = maxRounds,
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
            if (verdict != "approve")
            {
                Finish("changes_requested", data: result);
            }

            return (result, seen);
        }
    }

    private static string AutoMergeStaysOn() => Lang.L(
        "не удалось выключить авто-мерж PR на GitHub: выключите его в PR и повторите задачу",
        "could not turn off the auto-merge of the PR on GitHub: turn it off in the PR and retry the task");

    /// <summary>
    /// The bot reviews on the PR when the round ended with <c>merge_conflict</c>, or with <c>human_input</c> after a
    /// published approval: <c>{"reviews": n}</c>.
    /// </summary>
    internal static string MergeRoundPath(string root, string tid) => Path.Combine(Store.StateDir(root), tid, "merge_round.json");

    /// <summary><c>{"message": text}</c>.</summary>
    private static JsonObject Message(string text) => new() { ["message"] = text };

    private static JsonObject HoldData() => new()
    {
        ["reasons"] = new JsonArray("task_hold"),
        ["message"] = "approved, but " + ReviewTexts.HoldMessage(),
    };

    /// <summary><c>{**first, **second}</c>.</summary>
    private static JsonObject With(JsonObject first, JsonObject second)
    {
        var output = (JsonObject)first.DeepClone();
        foreach (var (key, value) in second)
        {
            output[key] = value?.DeepClone();
        }

        return output;
    }

    private static JsonArray Strings(IEnumerable<string> items) => new([.. items.Select(x => (JsonNode)x)]);

    private static List<string> StringList(JsonNode? node) => (node as JsonArray ?? []).Select(Py.Str).ToList();

    /// <summary><c>float(x or 0)</c> of a config value: a number, a bool or a string of a number.</summary>
    private static double Float(JsonNode? node)
    {
        if (node is not JsonValue v)
        {
            return 0;
        }

        return v.GetValueKind() switch
        {
            JsonValueKind.Number => double.Parse(PyJson.NumberText(v), CultureInfo.InvariantCulture),
            JsonValueKind.True => 1,
            JsonValueKind.String => double.Parse(v.GetValue<string>().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture),
            _ => 0,
        };
    }

    /// <summary>Python's <c>format(x, "g")</c>: 6 significant digits, no trailing zeros, exponent form outside 1e-4 … 1e6.</summary>
    internal static string FormatG(double x) => x.ToString("G6", CultureInfo.InvariantCulture).Replace('E', 'e');

    /// <summary>argparse of <c>--pr N</c>: null after an error or <c>-h</c> (already written).</summary>
    private static long? ParseArgs(IReadOnlyList<string> argv, TextWriter stdout, TextWriter stderr)
    {
        long? pr = null;
        for (var i = 0; i < argv.Count; i++)
        {
            var arg = argv[i];
            if (arg is "-h" or "--help")
            {
                stdout.WriteLine(Usage);
                stdout.WriteLine();
                stdout.WriteLine(Lang.L("Один раунд AI-ревью pull request'а", "One AI review round of a pull request"));
                stdout.WriteLine();
                stdout.WriteLine("options:");
                stdout.WriteLine("  -h, --help  show this help message and exit");
                stdout.WriteLine("  --pr PR");
                return null;
            }

            string? value;
            if (arg == "--pr")
            {
                if (i + 1 >= argv.Count || argv[i + 1].StartsWith('-') && !long.TryParse(argv[i + 1], CultureInfo.InvariantCulture, out _))
                {
                    return Error(stderr, "argument --pr: expected one argument");
                }

                value = argv[++i];
            }
            else if (arg.StartsWith("--pr=", StringComparison.Ordinal))
            {
                value = arg["--pr=".Length..];
            }
            else
            {
                return Error(stderr, "unrecognized arguments: " + string.Join(' ', argv.Skip(i)));
            }

            if (!long.TryParse(value.Trim().Replace("_", string.Empty, StringComparison.Ordinal), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var number))
            {
                return Error(stderr, $"argument --pr: invalid int value: {Py.Repr(value)}");
            }

            pr = number;
        }

        return pr ?? Error(stderr, "the following arguments are required: --pr");
    }

    private static long? Error(TextWriter stderr, string message)
    {
        stderr.WriteLine(Usage);
        stderr.WriteLine($"aiflow review: error: {message}");
        return null;
    }
}
