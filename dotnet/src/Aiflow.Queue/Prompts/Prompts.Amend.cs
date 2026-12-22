using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Prompts;

public static partial class Prompts
{
    /// <summary><c>amend_list</c>: the amendments, each with its number, author and time.</summary>
    public static string AmendList(IEnumerable<JsonObject> items) =>
        string.Join("\n\n", items.Select(a =>
            $"Amendment {JsonRead.Str(a["n"])} ({JsonRead.Str(JsonRead.Or(a["author"], "user"))}, "
            + $"{HeadCodePoints(JsonRead.Str(a["at"]), 16).Replace('T', ' ')}):\n{JsonRead.Str(a["text"]).Trim()}"));

    /// <summary>
    /// <c>amend_prompt</c>: the user's amendments to a task, for its session. <paramref name="live"/>: the session
    /// works now (the hook delivers the text).
    /// </summary>
    public static string AmendPrompt(JsonObject t, string role, string state, IReadOnlyList<JsonObject> items, bool live)
    {
        var id = JsonRead.Str(t["id"]);
        var head = $"The user amended task {id}:\n\n{AmendList(items)}\n\n";
        if (state == "discussing")
        {
            return head + "Include this in the discussion and reply to the user.";
        }

        if (JsonRead.AsString(t["kind"]) == "goal")
        {
            // a goal: the amendment changes the course, not the plan of one PR
            return head + "This changes the course of the goal. Take it into account from now on: in the criteria, in "
                + "the tasks of the round that runs now (aiflow amend <task id> --file <file> passes it to a task "
                + "of this goal, aiflow cancel <task id> stops one that is no longer needed) and in the next rounds. "
                + (live
                    ? "Then continue by your first message."
                    : $"If the change needs new tasks now, queue them (aiflow enqueue --goal {id}) and report "
                      + $"aiflow report {id} --role planner --status round; otherwise end your turn without a "
                      + "report: aiflow wakes you when the round is finished.");
        }

        if (state == "answered")
        {
            return head + "This continues your answer to the question. If the user asks for a code change, write a plan "
                + $"by the plan rules ({AiflowPaths.PlannerPlanMd()}; branch ai/{id}, draft PR) and run "
                + $"aiflow report {id} --role planner "
                + "--status plan_ready --pr <number> --complexity simple|complex --summary \"<one line>\". "
                + $"If it is a new question, answer it and run aiflow report {id} --role planner "
                + "--status answered --summary \"<the answer in 1-3 lines>\". If the user wants to discuss, "
                + "discuss and end your turn.";
        }

        if (role == "worker" && state == "in_progress" && TaskStates.IsInteractive(t))
        {
            return head + "Do it as the next step of the session: tell the user what you changed and where to look, then "
                + "end your turn and wait for the user, as in your first message.";
        }

        if (role == "planner")
        {
            if (!JsonRead.Truthy(t["pr"]))
            {
                return head + (live
                    ? "Include this in the plan that you write now (or in the work, if you do the task yourself)."
                    : $"Include this in the plan, complete the plan and report aiflow report {id} "
                      + "--role planner --status plan_ready --pr <number> --summary \"<one line>\", as in your "
                      + "instructions.");
            }

            var tail = "Include the amendment in the plan: update the PR description (gh pr edit --body-file), add a line to "
                + "\"Plan change history\", and reply in the PR with one comment whose first line is "
                + "<!-- aiflow:planner -->.";
            return head + tail + (live
                ? " Then continue by your instructions."
                : $" Then run aiflow report {id} --role planner --status plan_ready "
                  + $"--pr {JsonRead.Str(t["pr"])} --summary \"<what changed>\".");
        }

        head += "This is a part of the task, equal to the plan. Include the amendment in the implementation. If finished "
            + "work contradicts it, redo that work. When it is done, reply in the PR with a comment whose first line is "
            + "<!-- ai-review-reply -->: what you did for the amendment, or why you did not. ";
        if (live)
        {
            return head + "If you are in the review cycle now: edit, run the checks of the change, push, reply and run aiflow review "
                + "again. If aiflow review already returned the same amendment as human_input, do not process it "
                + "a second time. Then continue by your instructions.";
        }

        if (!JsonRead.Truthy(t["pr"]))
        {
            return head + "Then obey the section \"Task without a plan\" of your instructions: report done, or open a PR "
                + "and report ready_for_review.";
        }

        return head + "Run the checks of the change (not the full suite), commit, git push, then run "
            + $"aiflow report {id} --role worker --status ready_for_review --pr {JsonRead.Str(t["pr"])} --summary \"<1-2 lines>\" "
            + "and end your turn. Do not start the review yourself: aiflow wakes you when it is your turn.";
    }

    /// <summary><c>launch_amendments</c>: the amendments not delivered yet, for the launch prompt of a new session.</summary>
    public static string LaunchAmendments(JsonObject t)
    {
        var items = Amendments.Active(t).Where(a => !JsonRead.Truthy(a["delivered_at"])).ToList();
        if (items.Count == 0)
        {
            return string.Empty;
        }

        return "\n\nUser amendments to the task (a part of the task, equal to its text and plan):\n\n" + AmendList(items)
            + "\n\nIf the task has a PR, after the implementation reply in it with a comment whose first line is "
            + "<!-- ai-review-reply -->: what you did for the amendments.";
    }

    /// <summary><c>mark_delivered</c>: the active amendments not delivered yet are delivered now, by <paramref name="via"/>.</summary>
    public static void MarkDelivered(JsonObject t, string via, TimeProvider? clock = null)
    {
        foreach (var a in Amendments.Active(t).Where(a => !JsonRead.Truthy(a["delivered_at"])))
        {
            a["delivered_at"] = Time.Iso(clock);
            a["via"] = via;
        }
    }
}
