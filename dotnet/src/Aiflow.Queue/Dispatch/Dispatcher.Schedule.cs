using System.Text.Json.Nodes;
using Aiflow.Core;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>The scheduling: which tasks get a session in this pass.</summary>
public partial class Dispatcher
{
    /// <summary>
    /// Launch the sessions of the tasks whose turn it is and start the review of ready PRs.
    /// <paramref name="reviewable"/>: whose PRs can be reviewed now; null: all.
    /// </summary>
    public void Schedule(List<JsonObject> tasks, List<JsonObject>? reviewable = null)
    {
        var byId = ByIdOf(tasks);
        var conc = JsonRead.Int(Cfg["concurrency"]) ?? 0;
        // an interactive task waits for a human, not for a model: it holds no concurrency slot; a paused task neither,
        // nor one whose step waits for the permission of the user
        var active = tasks.Count(t => (TaskStates.Implementing.Contains(JsonRead.AsString(t["state"]) ?? string.Empty)
                || JsonRead.Truthy(t["launching"])) && !TaskStates.HoldsNoSlot(t) && !JsonRead.Truthy(t["hold"]) && !IsHeld(t));
        foreach (var t in tasks)
        {
            var kind = JsonRead.AsString(t["kind"]);
            var talk = kind is not null && TaskStates.TalkKinds.Contains(kind);
            if (JsonRead.Truthy(t["launching"]) || JsonRead.Truthy(t["hold"]))
            {
                continue;
            }

            var st = JsonRead.AsString(t["state"]);
            if (st == "new" && DesignStage.Pending(t))
            {
                if (DesignStage.Available(Cfg))
                {
                    // the designer writes code, so it waits for the merge of the dependencies; it takes no slot
                    if (DepsOk(t, byId))
                    {
                        StartDesigner(t);
                    }

                    continue;
                }

                DropDesign(t);
            }

            if (active >= conc && !talk && kind != "goal" && !TaskStates.HoldsNoSlot(t))
            {
                continue;
            }

            // the gate of the task: a planner or a talk starts when every dependency is in review, everything that
            // starts work (a goal, a task without a plan, a planner stopped for the merge) when they are merged
            var open = st == "new" && StartGateOpen(t, byId);
            if (open && kind == "goal")
            {
                // the session of a goal thinks between rounds and waits for their tasks: it holds no concurrency slot
                var (model, effort) = Models.PlannerChoice(Cfg, t,
                    (JsonRead.Or(Cfg["goal_model"], JsonValue.Create("opus")), JsonRead.Or(Cfg["goal_effort"], null)));
                if (HeldLaunch(t, "planner", model))
                {
                    continue;
                }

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
                var (model, effort) = Models.PlannerChoice(Cfg, t, TalkDefault(ask));
                if (HeldLaunch(t, "planner", model))
                {
                    continue;
                }

                var prompt = (ask ? P.AskPrompt(Store, t, Cfg) : P.DiscussPrompt(Store, t, Cfg)) + P.LaunchAmendments(t);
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
                if (HeldLaunch(t, "planner", model))
                {
                    continue;
                }

                // after the design stage the designer has the earlier amendments, and this planner has not seen them
                var amendments = DesignStage.Done(t) ? P.AllAmendments(t) : P.LaunchAmendments(t);
                if (Launch(t, "planner", P.PlannerPrompt(Store, t, Cfg) + amendments, model, effort))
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
                var (model, effort) = Models.WorkerChoice(Cfg, t);
                if (HeldLaunch(t, "worker", model))
                {
                    continue;
                }

                var retry = JsonRead.Truthy(t["retry_pending"]);
                t.Remove("retry_pending");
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
