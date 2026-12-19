using System.Text.Json.Nodes;
using Aiflow.Core;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>The scheduling: which tasks get a session in this pass.</summary>
public partial class Dispatcher
{
    /// <summary>
    /// <c>schedule</c>: launch the sessions of the tasks whose turn it is and start the review of ready PRs.
    /// <paramref name="reviewable"/>: whose PRs can be reviewed now; null: all.
    /// </summary>
    public void Schedule(List<JsonObject> tasks, List<JsonObject>? reviewable = null)
    {
        var byId = ByIdOf(tasks);
        var conc = Py.Int(Cfg["concurrency"]) ?? 0;
        // an interactive task waits for a human, not for a model: it holds no concurrency slot; a paused task neither
        var active = tasks.Count(t => (TaskStates.Implementing.Contains(Py.AsString(t["state"]) ?? string.Empty)
                || Py.Truthy(t["launching"])) && !TaskStates.HoldsNoSlot(t) && !Py.Truthy(t["hold"]));
        foreach (var t in tasks)
        {
            var kind = Py.AsString(t["kind"]);
            var talk = kind is not null && TaskStates.TalkKinds.Contains(kind);
            if (active >= conc && !talk && kind != "goal" && !TaskStates.HoldsNoSlot(t))
            {
                continue;
            }

            if (Py.Truthy(t["launching"]) || Py.Truthy(t["hold"]))
            {
                continue;
            }

            var st = Py.AsString(t["state"]);
            // the gate of the task: a planner or a talk starts when every dependency is in review, everything that
            // starts work (a goal, a task without a plan, a planner stopped for the merge) when they are merged
            var open = st == "new" && StartGateOpen(t, byId);
            if (open && kind == "goal")
            {
                // the session of a goal thinks between rounds and waits for their tasks: it holds no concurrency slot
                var (model, effort) = Models.PlannerChoice(Cfg, t,
                    (Py.Or(Cfg["goal_model"], JsonValue.Create("opus")), Py.Or(Cfg["goal_effort"], null)));
                if (Launch(t, "planner", P.GoalPrompt(Store, t, Cfg) + P.LaunchAmendments(t), model, effort))
                {
                    P.MarkDelivered(t, "launch", _clock);
                    SetState(t, "goal_working");
                }

                Store.SaveTask(t);
                continue;
            }

            if (open && talk)
            {
                // a talk waits for a human, not for a model: it holds no concurrency slot
                var ask = kind == "ask";
                var prompt = (ask ? P.AskPrompt(Store, t, Cfg) : P.DiscussPrompt(Store, t, Cfg)) + P.LaunchAmendments(t);
                var (model, effort) = Models.PlannerChoice(Cfg, t, TalkDefault(ask));
                if (Launch(t, "planner", prompt, model, effort))
                {
                    P.MarkDelivered(t, "launch", _clock);
                    SetState(t, "discussing");
                }

                Store.SaveTask(t);
                continue;
            }

            if (open && TaskStates.IsDirect(t))
            {
                if (StartDirect(t) && !TaskStates.HoldsNoSlot(t))
                {
                    active++;
                }

                Store.SaveTask(t);
            }
            else if (open && kind != "goal")
            {
                var (model, effort) = Models.PlannerChoice(Cfg, t);
                if (Launch(t, "planner", P.PlannerPrompt(Store, t, Cfg) + P.LaunchAmendments(t), model, effort))
                {
                    t.Remove("retry_pending");
                    t.Remove("deps_wait_merge");
                    P.MarkDelivered(t, "launch", _clock);
                    SetState(t, "planning");
                    active++;
                }

                Store.SaveTask(t);
            }
            else if (st == "approved" && !DepsOk(t, byId))
            {
                // a dependency was added after the plan (a task of a neighbouring project): the worker waits for it
            }
            else if (st == "approved" && TaskStates.IsDirect(t))
            {
                if (StartDirect(t) && !TaskStates.HoldsNoSlot(t))
                {
                    active++;
                }

                Store.SaveTask(t);
            }
            else if (st == "approved")
            {
                var retry = Py.Truthy(t["retry_pending"]);
                t.Remove("retry_pending");
                var (model, effort) = Models.WorkerChoice(Cfg, t);
                SetDefault(t, "comments_floor", Iso());
                if (Launch(t, "worker", P.WorkerPrompt(Store, t, Cfg, retry) + P.LaunchAmendments(t), model, effort))
                {
                    P.MarkDelivered(t, "launch", _clock);
                    SetState(t, "in_progress");
                    active += TaskStates.HoldsNoSlot(t) ? 0 : 1;
                }
                else if (retry)
                {
                    t["retry_pending"] = true;
                }

                Store.SaveTask(t);
            }
        }

        ScheduleReviews(reviewable ?? tasks, byId);
    }
}
