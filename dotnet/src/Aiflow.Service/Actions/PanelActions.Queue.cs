using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Lang;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>The queue of a project: a pass now, the pause, a red base branch and the reruns of CI and of the step scripts.</summary>
public sealed partial class PanelActions
{
    private (int, JsonObject) Tick(Store? store, JsonObject body, string origin)
    {
        // the command was written by aiflow in a terminal: this project at once
        var key = JsonRead.Truthy(body["project"]) ? JsonRead.Str(body["project"]) : string.Empty;
        if (_c.Service && (store is not null || _c.Projects.TryGetStore(key, out store)))
        {
            _c.Hurry(store);
        }
        else
        {
            _c.Wake();
        }

        return Ok();
    }

    private (int, JsonObject) Pause(Store store, string origin) =>
        Command(store, new JsonObject { ["cmd"] = "pause", ["reason"] = ActionTexts.By(origin) });

    /// <summary>
    /// <c>accept_red</c>: review and merge go on while the base branch is red (another task fixes it); <c>fix_base</c>:
    /// a task that fixes the base branch (with <c>base_fix: "ask"</c> the queue does not add it itself).
    /// </summary>
    private (int, JsonObject) RedBase(Store store, string cmd)
    {
        if ((store.Queue()["pauses"] as JsonObject)?.ContainsKey("integration_red") != true)
        {
            return Error(409, L("базовая ветка не держит ревью и мерж", "the base branch does not hold review and merge"));
        }

        return Command(store, new JsonObject { ["cmd"] = cmd });
    }

    /// <summary>
    /// <c>rerun_ci</c>: the failed jobs of the task's CI again: <c>gh run rerun &lt;run&gt; --failed</c> for each run with a
    /// failed job. Only the runs of the PR the queue already leads, like "Retry".
    /// </summary>
    private (int, JsonObject) RerunCi(Store store, JsonObject body)
    {
        var tid = Id(body);
        var t = tid is null ? null : store.Task(tid);
        if (t is null)
        {
            return Unknown();
        }

        var runs = new List<JsonNode>();
        foreach (var j in ((t["ci_checks"] as JsonObject)?["jobs"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            if (Ci.RerunStatuses.Contains(JsonRead.AsString(j["status"]) ?? string.Empty) && JsonRead.Truthy(j["run_id"])
                && !runs.Any(r => JsonRead.Str(r) == JsonRead.Str(j["run_id"])))
            {
                runs.Add(j["run_id"]!.DeepClone());
            }
        }

        if (runs.Count == 0)
        {
            return Error(409, L("нет упавших заданий, которые можно перезапустить", "no failed jobs that can be rerun"));
        }

        var gh = _c.Seams.Gh(store.Root);
        foreach (var runId in runs)
        {
            var p = gh.Call(["run", "rerun", JsonRead.Str(runId), "--failed"]);
            if (p.ExitCode != 0)
            {
                var msg = (string.IsNullOrEmpty(p.Stderr) ? p.Stdout ?? string.Empty : p.Stderr).Trim();
                return Error(502, msg.Length > 0 ? (msg.Length > 300 ? msg[..300] : msg) : $"gh run rerun {JsonRead.Str(runId)}");
            }
        }

        _c.Hurry(store);
        return Ok(new JsonObject { ["runs"] = new JsonArray([.. runs]) });
    }

    /// <summary>
    /// <c>rerun_script</c>: the scripts of a step again from the chosen one (now <c>after_merge</c> at the Merge step).
    /// The conditions are checked here for the answer of the panel and again by the queue pass that applies the command.
    /// </summary>
    private (int, JsonObject) RerunScript(Store store, JsonObject body)
    {
        var tid = Id(body);
        var t = tid is null ? null : store.Task(tid);
        if (t is null)
        {
            return Unknown();
        }

        if (JsonRead.AsString(body["hook"]) != "after_merge")
        {
            return Error(400, L("неизвестный скрипт шага", "unknown step script"));
        }

        var cmds = (store.Config()["after_merge"] as JsonArray ?? []).Select(c => JsonRead.Str(c)).Where(c => c.Trim().Length > 0).ToList();
        var (why, _) = AfterMerge.AfterMergeRerun(t, cmds, body["index"], _c.Clock);
        if (why.Length > 0)
        {
            return Error(409, why switch
            {
                "state" => L("повторить можно только после мержа, и только если заданы команды after_merge",
                    "a rerun is possible only after the merge, and only when after_merge commands are set"),
                "busy" => L("команды after_merge уже ждут запуска или идут", "the after_merge commands are already wanted or running"),
                _ => L("нет скрипта с таким номером", "there is no script with this number"),
            });
        }

        return Command(store, new JsonObject
        {
            ["cmd"] = "rerun_script",
            ["id"] = tid,
            ["hook"] = "after_merge",
            ["index"] = body["index"]?.DeepClone(),
        });
    }
}
