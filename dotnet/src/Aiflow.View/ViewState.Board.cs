using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.View.ViewNodes;

namespace Aiflow.View;

/// <summary>The place of a task on the board and the scripts of its steps.</summary>
public static partial class ViewState
{
    /// <summary><c>after_merge_cmds</c>: the commands of the <c>after_merge</c> setting, without empty ones.</summary>
    public static List<string> AfterMergeCmds(JsonObject cfg) =>
        [.. Items(cfg["after_merge"]).Select(JsonRead.Str).Where(c => c.Trim().Length > 0)];

    /// <summary>
    /// <c>scripts_pending</c>: a merged task whose <c>after_merge</c> commands have not passed yet: on the board it stays
    /// on the "Merge" step.
    /// </summary>
    public static bool ScriptsPending(JsonObject t, JsonObject cfg)
    {
        var am = Obj(t["after_merge"]);
        return JsonRead.AsString(t["state"]) == "merged" && am is not null && am["scripts"] is JsonArray
            && AfterMergeCmds(cfg).Count > 0 && JsonRead.AsString(am["status"]) != "done";
    }

    /// <summary>
    /// <c>step_scripts</c>: the scripts of the task's steps with their state: now only <c>after_merge</c> of a merged
    /// task. A result whose command differs from the one configured at its place shows as waiting; a record without the
    /// list <c>scripts</c> (an earlier version) is not tracked. <c>log</c>: the output file of the command exists
    /// (<c>runs/&lt;id&gt;/after_merge/&lt;i&gt;.log</c>).
    /// </summary>
    public static List<JsonObject> StepScripts(JsonObject t, JsonObject cfg, string? runsDir = null)
    {
        var am = Obj(t["after_merge"]);
        var cmds = AfterMergeCmds(cfg);
        if (JsonRead.AsString(t["state"]) != "merged" || am is null || cmds.Count == 0 || am["scripts"] is not JsonArray stored)
        {
            return [];
        }

        var st = am["status"];
        var whole = JsonRead.AsString(st) switch
        {
            "done" => "ok",
            "failed" or "lost" => "fail",
            _ => JsonRead.Truthy(am["at"]) ? "run" : "wait",
        };
        var rows = new JsonArray();
        for (var i = 0; i < cmds.Count; i++)
        {
            var s = i < stored.Count && stored[i] is JsonObject o && JsonRead.AsString(o["cmd"]) == cmds[i] ? o : null;
            var status = Text(s?["status"]) ?? "wait";
            if (status == "run" && JsonRead.AsString(st) is "failed" or "lost")
            {
                status = "fail";
            }

            status = status == "run" && !JsonRead.Truthy(st) ? "run" : s is not null ? status : "wait";
            rows.Add(new JsonObject
            {
                ["cmd"] = cmds[i],
                ["status"] = status,
                ["code"] = C(s?["code"]),
                ["at"] = C(s?["at"]),
                ["started"] = C(s?["started"]),
                ["log"] = s is not null && status != "wait" && runsDir is not null
                    && File.Exists(Path.Combine(runsDir, JsonRead.Str(t["id"]), "after_merge", $"{i}.log")),
            });
        }

        return
        [
            new JsonObject
            {
                ["hook"] = "after_merge",
                ["step"] = TaskStates.Station["merged"],
                ["status"] = whole,
                ["busy"] = !JsonRead.Truthy(st),
                ["scripts"] = rows,
            },
        ];
    }

    /// <summary>
    /// <c>board_position</c>: the board step of the task and the steps it skipped. A finished task stands on the last
    /// step "Done"; the panel draws the steps it did not go through pale. A question or a discussion without a PR goes
    /// "plan → done": the steps between them are pale in advance.
    /// </summary>
    public static (int? Stage, List<int> Skipped) BoardPosition(JsonObject t, bool hasPr, bool scriptsPending = false, bool merging = false)
    {
        var st = State(t);
        var station = TaskStates.Station;
        var final = station["done"];
        var visited = TaskStates.VisitedStations(t);
        var route = JsonRead.AsString(t["route"]);
        if (route == "self" || JsonRead.Truthy(t["self_executed"]))
        {
            visited.Add(station["in_progress"]); // the planner did it itself: the state was planning, the step is the work
        }

        int? stage;
        if (st == "merged" && scriptsPending)
        {
            stage = station["merged"];
        }
        else if (st is "merged" or "done" or "answered")
        {
            stage = final;
        }
        else if (st == "planning" && route == "self")
        {
            stage = station["in_progress"];
        }
        else if (st == "in_review" && (merging || TaskApproval.Of(t).AwaitsMerge))
        {
            stage = station["merged"];
        }
        else if (st is not null && station.TryGetValue(st, out var at))
        {
            stage = at;
        }
        else
        {
            // needs a person, cancelled: the step where the task stopped
            stage = null;
            foreach (var h in Items(t["history"]).Reverse())
            {
                if (JsonRead.AsString((h as JsonObject)?["from"]) is { } from && station.TryGetValue(from, out var s))
                {
                    stage = s;
                    break;
                }
            }
        }

        if (stage is not { } step)
        {
            return (null, []);
        }

        if (step != final)
        {
            visited.Add(step);
        }

        var skipped = Enumerable.Range(1, Math.Max(0, step - 1)).Where(i => !visited.Contains(i)).ToList();
        if (JsonRead.AsString(t["kind"]) is { } kind && TaskStates.TalkKinds.Contains(kind) && !hasPr && step != final)
        {
            for (var i = Math.Max(step, station["planning"]) + 1; i < final; i++)
            {
                if (!skipped.Contains(i))
                {
                    skipped.Add(i);
                }
            }
        }

        return (step, skipped);
    }
}
