using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Review;

/// <summary>
/// The reviewer as a holder session (<see cref="HolderCli.ReviewerLaunch"/>): a record of its own with a fixed launch
/// (its agent, model, effort, config), one message per turn, the turn read from the unified event log of the session.
/// </summary>
public static partial class Reviewer
{
    /// <summary>How often the event log of the reviewer is read.</summary>
    public static readonly TimeSpan HostedPoll = TimeSpan.FromSeconds(1);

    /// <summary>The answer to a permission the reviewer asks for: it only reads.</summary>
    public const string RejectText = "read-only reviewer: not allowed";

    /// <summary>The answer to a question of the reviewer: nobody answers it.</summary>
    public const string QuestionText = "Decide yourself; reply with the JSON.";

    /// <summary>One turn of the reviewer: its last text, its steps, the error of the turn, whether the holder took it.</summary>
    private sealed record ReviewerTurn(string Text, long Steps, string? Error, bool Started);

    /// <summary>
    /// The holder CLI of the reviewer tool (<see cref="ReviewContext.Tool"/>; null: OpenCode); null when the tool is not
    /// a holder CLI. <paramref name="hosted"/> replaces its seams; the opencode program is the runner's by default.
    /// </summary>
    public static HolderCli? ReviewerHolder(IReviewRunner r, ReviewContext ctx, HostedSeams? hosted = null)
    {
        var seams = hosted ?? new HostedSeams();
        if (seams.OpencodeExe is null)
        {
            seams = seams with { OpencodeExe = () => r.Opencode };
        }

        var (tool, root) = (ctx.Tool?.Id ?? CliCatalog.Opencode, ctx.Root ?? r.Cwd);
        return SessionClis.HostedFor(tool, root, seams) as HolderCli;
    }

    /// <summary>
    /// The environment <paramref name="env"/> as an overlay of this process's (the holder starts with it): the keys
    /// that differ, and "" for a key <paramref name="env"/> does not have (the review bot's <c>GH_TOKEN</c>).
    /// </summary>
    public static Dictionary<string, string> Overlay(IReadOnlyDictionary<string, string> env)
    {
        var current = GhAccount.CurrentEnvironment();
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in env)
        {
            if (!current.TryGetValue(key, out var now) || now != value)
            {
                output[key] = value;
            }
        }

        foreach (var key in current.Keys.Where(k => !env.ContainsKey(k)))
        {
            output[key] = string.Empty;
        }

        return output;
    }

    // what the reviewer session gets: the instructions, the folders, the model, the effort, gh as the project's account
    private static ReviewerSpec HostedSpec(IReviewRunner r, ReviewContext ctx, string sid, string name, string model,
        string? templates)
    {
        var (env, _) = GhAccount.Env(["gh"], r.Cwd, r.PlainEnv);
        return new ReviewerSpec(sid, name, ReviewerPrompt(r, ctx.BaseBranch, name, templates), ctx.Folders, model,
            ctx.Tool?.Effort ?? string.Empty, Overlay(env ?? r.PlainEnv), r.Cwd, r.PlainEnv);
    }

    // the launch of the reviewer with its files, or why there is none; both null: the CLI has no reviewer in a holder
    private static (JsonObject? Launch, string? Error) HostedLaunch(HolderCli cli, ReviewerSpec spec)
    {
        try
        {
            return (cli.ReviewerLaunch(spec), null);
        }
        catch (AiflowError e)
        {
            return (null, e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, Lang.L("не удалось записать файлы ревьюера: ", "could not write the files of the reviewer: ") + e.Message);
        }
    }

    // the reviewer's call in holder sessions. `first`: the sid and the launch (or its error) of the first new session,
    // made by the caller; null: made here when a new session is needed. `resume`: a session that is `Resumable`
    private static JsonObject CallHosted(IReviewRunner r, ReviewContext ctx, HolderCli cli, (string Sid, JsonObject? Launch, string? Error)? first,
        long pr, long rnd, long maxRounds, string model, string message, string brief, double idleMinutes, double timeoutMinutes,
        bool plan, Func<bool>? cancel, (string HostedSid, string Input)? resume, string? templates, Action<TimeSpan>? sleep)
    {
        var home = cli.Seams.Home;
        var (name, key) = plan ? ("plan-reviewer", "findings") : ("reviewer", "comments");
        var title = plan
            ? Lang.L($"aiflow: ревью плана PR #{pr}", $"aiflow: plan review of PR #{pr}")
            : Lang.L($"aiflow: ревью PR #{pr}, раунд {rnd}", $"aiflow: review of PR #{pr}, round {rnd}");
        var effort = ctx.Tool?.Effort ?? string.Empty;
        sleep ??= Thread.Sleep;
        var last = string.Empty;
        string? turnError = null;
        string? startError = null;

        ReviewerTurn Turn(string sid, string text, int attempt, bool repair)
        {
            var started = Time.Iso(ctx.Clock);
            var before = LastTurn(sid, home);
            var (ok, output) = cli.Send(sid, text, "queue");
            if (ok is null)
            {
                return new ReviewerTurn(string.Empty, 0, output.Length > 0 ? output : Lang.L("держатель сессии не запустился",
                    "the session holder did not start"), false);
            }

            try
            {
                return Wait(cli, ctx, sid, before, rnd, plan, idleMinutes, timeoutMinutes, cancel, sleep);
            }
            finally
            {
                // the usage is recorded for a failed turn too: its tokens are spent
                var usage = HostedUsage(TurnEvents(sid, home, before));
                var thread = JsonRead.AsString(HostedSessions.Read(sid, home)?["thread_id"]);
                if ((long)usage["steps"]! > 0 || thread is { Length: > 0 })
                {
                    var entry = new JsonObject
                    {
                        ["session"] = thread,
                        ["hosted_sid"] = sid,
                        ["round"] = rnd,
                        ["attempt"] = attempt,
                        ["at"] = started,
                        ["pr"] = pr,
                        ["model"] = model.Length > 0 ? model : cli.Tool,
                        ["dir"] = RealPath.Pure(r.Cwd),
                    };
                    if (plan)
                    {
                        entry["kind"] = "plan";
                    }

                    if (repair)
                    {
                        entry["repair"] = true;
                    }

                    if (attempt == 0)
                    {
                        entry["resumed"] = true;
                    }

                    foreach (var (k, v) in usage)
                    {
                        entry[k] = v?.DeepClone();
                    }

                    RecordReviewer(ctx.Root, ctx.Task, entry);
                    ctx.ReviewerSession = thread;
                    ctx.ReviewerHostedSid = sid;
                }
            }
        }

        // a new session of the reviewer: the sid first, then its files, then the record; the holder starts with the message
        string? NewSession(int attempt)
        {
            var (sid, launch, error) = attempt == 1 && first is { } made ? made : (HostedSessions.NewSid(cli.Tool), null, null);
            if (launch is null && error is null)
            {
                (launch, error) = HostedLaunch(cli, HostedSpec(r, ctx, sid, name, model, templates));
            }

            if (launch is null)
            {
                startError = error ?? Lang.L("ревьюер не может работать в держателе сессии", "the reviewer cannot run in a session holder");
                return null;
            }

            HostedSessions.Write(new JsonObject
            {
                ["sid"] = sid,
                ["tool"] = cli.Tool,
                ["thread_id"] = null,
                ["name"] = title,
                ["role"] = plan ? "plan_reviewer" : "reviewer",
                ["agent"] = null,
                ["root"] = RealPath.Pure(Path.GetFullPath(cli.Root)),
                ["cwd"] = RealPath.Pure(r.Cwd),
                ["model"] = model.Length > 0 ? model : null,
                ["effort"] = effort.Length > 0 ? effort : null,
                ["launch_fixed"] = true,
                ["launch"] = launch,
                ["pid"] = null,
                ["status"] = HostedSessions.Idle,
                ["error"] = null,
                ["started_at"] = Time.Iso(ctx.Clock),
                ["turn_at"] = null,
            }, home);
            return sid;
        }

        // the session of the last round, its files and launch made again with this round's model, effort and folders
        string? Continued(string sid)
        {
            var (launch, error) = HostedLaunch(cli, HostedSpec(r, ctx, sid, name, model, templates));
            if (launch is null)
            {
                startError = error;
                return null;
            }

            if (HostedSessions.Read(sid, home) is { } open && (cli.Live(open) || cli.Starting(open)))
            {
                cli.Stop(sid); // a holder opened from the panel keeps the old launch
            }

            try
            {
                HostedSessions.Update(sid, record =>
                {
                    HolderStart.Clear(record); // a message that the last round did not deliver is not for this one
                    record["launch"] = launch;
                    record["launch_fixed"] = true;
                    record["model"] = model.Length > 0 ? model : null;
                    record["effort"] = effort.Length > 0 ? effort : null;
                }, home, cli.Seams.LockWaitSeconds);
            }
            catch (AiflowError e)
            {
                startError = e.Message;
                return null;
            }

            return sid;
        }

        var attempts = new List<int>();
        if (resume is not null)
        {
            attempts.Add(0);
        }

        attempts.AddRange(Enumerable.Range(1, ParseAttempts));
        foreach (var attempt in attempts)
        {
            var sid = attempt == 0 ? Continued(resume!.Value.HostedSid) : NewSession(attempt);
            if (sid is null)
            {
                continue;
            }

            try
            {
                ReviewerTurn turn;
                if (attempt == 0)
                {
                    var again = $"Continue the review of pull request #{pr}: round {rnd} of {maxRounds}. The brief follows this "
                        + "message. Reply with exactly one JSON object following your instructions.";
                    try
                    {
                        turn = Turn(sid, again + "\n\n" + resume!.Value.Input, attempt, false);
                    }
                    catch (Exception e) when (e is ReviewerStalled or RunTimeoutException)
                    {
                        continue; // a hung continuation: a new session with the full brief, not a failed review
                    }
                }
                else
                {
                    turn = Turn(sid, message + "\n\n" + brief, attempt, false);
                }

                if (!turn.Started)
                {
                    startError = turn.Error;
                    continue;
                }

                last = turn.Text;
                var data = CoerceReply(ExtractJson(last), key);
                if (data is not null)
                {
                    return data;
                }

                if (turn.Error is { Length: > 0 } && last.Trim(Whitespace).Length == 0)
                {
                    turnError = turn.Error;
                }

                if (turn.Steps > 0 || last.Trim(Whitespace).Length > 0)
                {
                    // The model worked, but its answer is not in the schema: the turn ended on a refused tool call or with
                    // text in another form. The same session is asked to send the answer: a minute, not a new review.
                    var repair = Turn(sid, RepairMessage(key, last.Trim(Whitespace).Length > 0), attempt, true);
                    data = CoerceReply(ExtractJson(repair.Text), key);
                    if (data is not null)
                    {
                        return data;
                    }

                    last = repair.Text.Trim(Whitespace).Length > 0 ? repair.Text : last;
                }
            }
            finally
            {
                // the verdict is in, or the attempt failed: the holder of this session is not needed any more
                cli.Close(sid);
            }
        }

        var why = cli.Tool == CliCatalog.Opencode ? UnknownModel(r, model) : string.Empty;
        if (why.Length > 0)
        {
            throw new ReviewError(why);
        }

        if (turnError is not null && last.Trim(Whitespace).Length == 0)
        {
            throw new ReviewError(Lang.L($"{cli.Tool} сообщил об ошибке: {turnError}", $"{cli.Tool} reported an error: {turnError}"));
        }

        if (startError is not null && last.Trim(Whitespace).Length == 0)
        {
            throw new ReviewError(Lang.L($"ревьюер {cli.Tool} не запустился: {startError}",
                $"the {cli.Tool} reviewer did not start: {startError}"));
        }

        var end = last.Trim(Whitespace).Length > 0 ? Tail(last, 2000) : Lang.L("(пусто)", "(empty)");
        throw new ReviewError(Lang.L("ревьюер не вернул валидный JSON. Конец вывода:\n",
            "the reviewer did not return valid JSON. The end of the output:\n") + end);
    }

    // the session of the last round can go on: its record is there, of this CLI, in this working copy
    private static bool Resumable(HolderCli cli, string sid, string cwd) =>
        HostedSessions.Read(sid, cli.Seams.Home) is { } record
        && JsonRead.AsString(record["tool"]) == cli.Tool
        && JsonRead.AsString(record["cwd"]) is { Length: > 0 } where
        && Inside(where, cwd);

    // waits for the end of the turn after `before`: answers what the reviewer asks, shows what it does, guards the time
    private static ReviewerTurn Wait(HolderCli cli, ReviewContext ctx, string sid, int before, long rnd, bool plan,
        double idleMinutes, double timeoutMinutes, Func<bool>? cancel, Action<TimeSpan> sleep)
    {
        var home = cli.Seams.Home;
        var start = ctx.Clock.GetUtcNow();
        var moved = start;
        var seen = -1;
        var answered = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var events = TurnEvents(sid, home, before);
            var now = ctx.Clock.GetUtcNow();
            if (events.Count != seen)
            {
                seen = events.Count;
                moved = now;
                HostedProgress(ctx, sid, home, events, rnd, plan);
            }

            if (events.LastOrDefault(e => JsonRead.AsString(e["kind"]) == "turn_end") is { } end)
            {
                var latest = HolderEvents.Latest(events);
                var reason = JsonRead.AsString(end["reason"]);
                return new ReviewerTurn(HostedText(latest), latest.Count(e => JsonRead.AsString(e["kind"]) == "usage"),
                    reason == "error" ? JsonRead.AsString(end["error"]) ?? reason : null, true);
            }

            AnswerAsks(cli, sid, events, answered);
            var record = HostedSessions.Read(sid, home);
            if (record is null)
            {
                return new ReviewerTurn(string.Empty, 0, Lang.L("сессии ревьюера больше нет", "the session of the reviewer is gone"), true);
            }

            if (JsonRead.AsString(record["status"]) is HostedSessions.Failed or HostedSessions.Stopped && !cli.Live(record))
            {
                var error = JsonRead.AsString(record["error"]) is { Length: > 0 } e ? e
                    : Lang.L("держатель сессии закрылся без ответа", "the session holder closed without a reply");
                return new ReviewerTurn(string.Empty, 0, error, events.Count > 0);
            }

            if (cancel?.Invoke() == true)
            {
                cli.Stop(sid);
                throw new ReviewCancelled();
            }

            if ((now - start).TotalSeconds > timeoutMinutes * 60)
            {
                cli.Stop(sid);
                throw new RunTimeoutException([cli.Tool, sid], timeoutMinutes * 60);
            }

            if (idleMinutes > 0 && (now - moved).TotalSeconds > idleMinutes * 60)
            {
                cli.Interrupt(sid);
                cli.Stop(sid);
                var minutes = (long)Math.Floor(idleMinutes);
                throw new ReviewerStalled(Lang.L($"ревьюер {cli.Tool} молчит {minutes} мин и был остановлен",
                    $"the {cli.Tool} reviewer was silent for {minutes} min and was stopped"));
            }

            sleep(HostedPoll);
        }
    }

    // the events of the turns after `before`
    private static List<JsonObject> TurnEvents(string sid, string? home, int before) =>
        [.. HostedSessions.Events(sid, home).Where(e => (JsonRead.Int(e["turn"]) ?? 0) > before)];

    // the number of the last turn in the log; 0 before the first
    private static int LastTurn(string sid, string? home) =>
        (int)HostedSessions.Events(sid, home).Select(e => JsonRead.Int(e["turn"]) ?? 0).DefaultIfEmpty(0).Max();

    // the answer of the model: the text after the last tool call
    private static string HostedText(IEnumerable<JsonObject> latest)
    {
        var texts = new List<string>();
        foreach (var e in latest)
        {
            var kind = JsonRead.AsString(e["kind"]);
            if (kind == "tool")
            {
                texts.Clear();
            }
            else if (kind == "text" && JsonRead.AsString(e["text"]) is { Length: > 0 } text)
            {
                texts.Add(text);
            }
        }

        return string.Join("\n", texts);
    }

    /// <summary>
    /// The usage of a reviewer turn from the unified events: the sum of its latest <c>usage</c> lines (input without the
    /// cached part, output with the reasoning), the steps are their count, the cost is the one the CLI reported.
    /// </summary>
    public static JsonObject HostedUsage(IEnumerable<JsonObject> events)
    {
        long input = 0, output = 0, cacheRead = 0, cacheWrite = 0, steps = 0;
        var cost = 0.0;
        foreach (var e in HolderEvents.Latest(events).Where(e => JsonRead.AsString(e["kind"]) == "usage"))
        {
            var fresh = IntOr0(e["input"]);
            var cached = IntOr0(e["cache_read"]);
            input += fresh >= cached ? fresh - cached : fresh;
            output += IntOr0(e["output"]) + IntOr0(e["reasoning"]); // reasoning is paid as output
            cacheRead += cached;
            cacheWrite += IntOr0(e["cache_write"]);
            cost += FloatOr0(e["cost"]);
            steps++;
        }

        return new JsonObject
        {
            ["input"] = input,
            ["output"] = output,
            ["cache_read"] = cacheRead,
            ["cache_write"] = cacheWrite,
            ["cost"] = cost,
            ["steps"] = steps,
        };
    }

    // the phase of the panel: the session, the step, the tokens and what the reviewer does
    private static void HostedProgress(ReviewContext ctx, string sid, string? home, List<JsonObject> events, long rnd, bool plan)
    {
        var latest = HolderEvents.Latest(events);
        var u = HostedUsage(latest);
        var tool = latest.LastOrDefault(e => JsonRead.AsString(e["kind"]) == "tool");
        var doing = tool is null ? null : ToolNote(new JsonObject
        {
            ["tool"] = JsonRead.AsString(tool["name"]) switch
            {
                "shell" or "execute" or "Bash" => "bash",
                "Read" => "read",
                "Grep" => "grep",
                "Glob" => "glob",
                var name => name,
            },
            ["state"] = new JsonObject { ["input"] = tool["input"]?.DeepClone() },
        });
        ctx.SetPhase(plan ? "plan_reviewer" : "reviewer", new JsonObject
        {
            ["session"] = HostedSessions.Read(sid, home)?["thread_id"]?.DeepClone(),
            ["hosted_sid"] = sid,
            ["round"] = rnd,
            ["steps"] = u["steps"]!.DeepClone(),
            ["tokens"] = (long)u["input"]! + (long)u["output"]! + (long)u["cache_write"]!,
            ["doing"] = doing is { Length: > 0 } ? doing : ctx.PhaseDetail("doing")?.DeepClone(),
        });
    }

    // nobody answers the reviewer: a permission is rejected (it only reads), a question is left to it
    private static void AnswerAsks(HolderCli cli, string sid, List<JsonObject> events, HashSet<string> answered)
    {
        var replied = events.Where(e => JsonRead.AsString(e["kind"]) == "answer").Select(e => JsonRead.AsString(e["ask_id"])).ToHashSet();
        foreach (var ask in HolderEvents.Latest(events).Where(e => JsonRead.AsString(e["kind"]) == "ask"))
        {
            if (JsonRead.AsString(ask["id"]) is not { Length: > 0 } id || replied.Contains(id) || !answered.Add(id))
            {
                continue;
            }

            if (JsonRead.AsString(ask["ask_kind"]) == "question")
            {
                cli.Answer(sid, id, "answer", QuestionText);
            }
            else
            {
                // a CLI that takes no words into a running turn would get them as one more prompt
                cli.Answer(sid, id, "reject", cli.SteersMidTurn ? RejectText : null);
            }
        }
    }
}
