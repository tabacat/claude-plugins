using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>The reviewer on a CLI other than OpenCode: one non-interactive run that answers with text.</summary>
public static partial class Reviewer
{
    /// <summary>The rules every one-shot reviewer gets after its instructions: it only reads, and it answers in JSON.</summary>
    public const string OneShotRules =
        "# Rules of this run\n\nThis is one non-interactive run: nobody answers questions. You only read: do not change, "
        + "create or delete files, do not commit, do not push, do not comment on the pull request. Use only reading tools "
        + "and the read-only git and gh commands your instructions name. Your last message is your reply: exactly one JSON "
        + "object in the form your instructions give, and nothing else.";

    /// <summary>
    /// <see cref="CallReviewer"/> on <paramref name="tool"/>: the instructions, <see cref="OneShotRules"/>, the message and
    /// the brief as one prompt; an answer that is not in the schema is asked again in a new run with the previous answer
    /// and <see cref="RepairMessage"/>, within <see cref="ParseAttempts"/> runs. No session is kept.
    /// </summary>
    internal static JsonObject CallOneShot(IReviewRunner r, ReviewContext ctx, ReviewerTool tool, long pr, long rnd, string model,
        string message, string brief, string tmp, double timeoutMinutes, bool plan, Func<bool>? cancel, StreamEventsCall stream,
        string? templates)
    {
        var (name, key) = plan ? ("plan-reviewer", "findings") : ("reviewer", "comments");
        var prompt = ReviewerPrompt(r, ctx.BaseBranch, name, templates) + "\n" + OneShotRules + "\n\n# Task\n\n" + message + "\n\n" + brief;
        var (env, _) = GhAccount.Env(["gh"], r.Cwd, r.PlainEnv);
        var file = Path.Combine(tmp, $"aiflow-{name}-prompt.md");
        var last = string.Empty;
        var err = string.Empty;
        for (var attempt = 1; attempt <= ParseAttempts; attempt++)
        {
            var repair = last.Trim(Whitespace).Length > 0;
            var input = repair
                ? prompt + "\n\n# Your previous reply\n\n" + last + "\n\n# Now\n\n" + RepairMessage(key, true)
                : prompt;
            var run = OneShotCommand.Build(tool, input, model, file, cwd: r.Cwd, holder: ctx.Holder);
            if (run.UsesFile)
            {
                File.WriteAllText(file, AiflowJson.TextMode(input), new System.Text.UTF8Encoding(false));
            }

            if (run is { Launch: { } launch, LaunchFile: { } launchFile })
            {
                AiflowJson.Write(launchFile, launch);
            }

            ctx.SetPhase(plan ? "plan_reviewer" : "reviewer", new JsonObject
            {
                ["round"] = rnd,
                ["tool"] = tool.Id,
                ["doing"] = Lang.L($"{tool.Name} читает PR", $"{tool.Name} reads the PR"),
            });
            var started = Time.Iso(ctx.Clock);
            StreamResult result;
            try
            {
                // the CLI prints nothing until its answer: only the total time limit applies
                result = stream(run.Argv, env ?? r.PlainEnv, r.Cwd, run.Stdin, timeoutMinutes * 60, 0, null, cancel);
            }
            finally
            {
                var entry = new JsonObject
                {
                    ["tool"] = tool.Id,
                    ["round"] = rnd,
                    ["attempt"] = attempt,
                    ["at"] = started,
                    ["pr"] = pr,
                    ["model"] = model.Length > 0 ? model : tool.Id,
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

                RecordReviewer(ctx.Root, ctx.Task, entry);
            }

            // a line that parses as an event is a line of the answer too
            var text = string.Join("\n", new[] { result.Other }.Concat(result.Events.Select(AiflowJson.Line)).Where(x => x.Length > 0));
            err = result.Err;
            var data = CoerceReply(ExtractJson(text), key);
            if (data is not null)
            {
                return data;
            }

            if (text.Trim(Whitespace).Length > 0)
            {
                last = text;
            }
        }

        var end = last.Trim(Whitespace).Length > 0 ? Tail(last, 2000) : Lang.L("(пусто)", "(empty)");
        throw new ReviewError(Lang.L($"ревьюер {tool.Name} не вернул валидный JSON. Конец вывода:\n",
                $"the {tool.Name} reviewer did not return valid JSON. The end of the output:\n") + end
            + (err.Length > 0 ? $"\nstderr {tool.Id}: {Tail(err, 800)}" : string.Empty));
    }
}
