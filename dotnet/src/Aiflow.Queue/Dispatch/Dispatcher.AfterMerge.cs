using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

/// <summary>The files attached to a finished task and the after-merge commands of a merged one.</summary>
public partial class Dispatcher
{
    /// <summary>
    /// <c>drop_files</c>: removes the files attached to the task (<c>runs/&lt;id&gt;/files</c>) <c>files_keep_days</c>
    /// after its end. Files cannot be attached to a finished task: after the removal (or when there were none) there
    /// is nothing more to check. Returns whether the task changed.
    /// </summary>
    internal bool DropFiles(JsonObject t)
    {
        if (!TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty) || JsonRead.Truthy(t["files_dropped"]))
        {
            return false;
        }

        var days = JsonRead.Float(JsonRead.Or(Cfg["files_keep_days"], JsonValue.Create(0))) ?? 0;
        var id = JsonRead.Str(t["id"]);
        var folder = Path.Combine(Store.Runs, id, "files");
        if (!Directory.Exists(folder))
        {
            t["files_dropped"] = true;
            return true;
        }

        if (days <= 0 || AgeMinutes(t["state_at"]) <= days * 24 * 60)
        {
            return false;
        }

        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // shutil.rmtree(ignore_errors=True): what is left stays
        }

        if (Directory.Exists(folder) || File.Exists(folder))
        {
            return false; // a file is in use: the next pass tries again
        }

        t["files_dropped"] = true;
        Store.Log(id, new JsonObject { ["files_dropped"] = Iso() });
        return true;
    }

    /// <summary>
    /// <c>after_merge_output</c>: the output file of the failed after-merge command (in the event text): the row of
    /// this command, else the first failed one; without a script list, the common log.
    /// </summary>
    internal string AfterMergeOutput(JsonObject t, JsonObject am, string? command = null)
    {
        var rows = (JsonRead.Or(am["scripts"], null) as JsonArray ?? [])
            .Select((s, k) => (K: k, S: s as JsonObject))
            .Where(x => x.S is not null && JsonRead.AsString(x.S["status"]) == "fail")
            .ToList();
        int? i = rows.Where(x => !string.IsNullOrEmpty(command) && JsonRead.AsString(x.S!["cmd"]) == command)
            .Select(x => (int?)x.K)
            .FirstOrDefault() ?? (rows.Count > 0 ? rows[0].K : null);
        var rel = Path.GetRelativePath(Store.Root, Store.Runs);
        var @base = rel == ".." || rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(rel)
            ? ".aiflow"
            : rel.Replace('\\', '/');
        var id = JsonRead.Str(t["id"]);
        return i is { } n ? $"{@base}/{id}/after_merge/{n}.log" : $"{@base}/{id}/after_merge.log";
    }

    /// <summary>
    /// <c>run_after_merge</c>: the <c>after_merge</c> commands of a merged task, in the background, one task at a time:
    /// two deployments must not run at once. <c>aiflow after-merge</c> writes the result to
    /// <c>runs/&lt;id&gt;/after_merge.json</c>; a failure is told once. Returns whether the task changed.
    /// </summary>
    internal bool RunAfterMerge(JsonObject t)
    {
        if (JsonRead.Or(t["after_merge"], null) is not JsonObject am || JsonRead.Truthy(am["status"]))
        {
            return false;
        }

        var id = JsonRead.Str(t["id"]);
        // each run (the first, a rerun) has its own key: a failure is told once
        var key = $"after_merge:{(JsonRead.Truthy(am["wanted"]) ? JsonRead.Str(am["wanted"]) : string.Empty)}";
        if (!am.ContainsKey("at"))
        {
            if (AfterMerging)
            {
                return false;
            }

            var pid = Spawners.SpawnAfterMerge(Store, t);
            am["pid"] = pid;
            am["at"] = Iso();
            AfterMerging = true;
            if (pid is null or 0)
            {
                am["status"] = "failed";
                AfterMerging = false;
                Emit(t, "after_merge_failed", Lang.L($"{id}: команды после мержа не запустились",
                    $"{id}: the after-merge commands did not start"), key: key);
            }

            return true;
        }

        var res = AiflowJson.Read(Path.Combine(Store.Runs, id, "after_merge.json")) as JsonObject ?? [];
        var mine = JsonRead.Truthy(res["at"]) && !Time.After(JsonRead.AsString(am["at"]), JsonRead.AsString(res["at"]));
        if (mine && !JsonRead.Truthy(res["status"]) && JsonRead.Truthy(res["scripts"]) && !JsonNode.DeepEquals(res["scripts"], am["scripts"]))
        {
            am["scripts"] = res["scripts"]!.DeepClone(); // a partial result: the scripts run one by one
            return true;
        }

        if (JsonRead.Truthy(res["status"]) && mine)
        {
            if (JsonRead.Truthy(res["scripts"]))
            {
                am["scripts"] = res["scripts"]!.DeepClone();
            }

            var status = JsonRead.Str(res["status"]);
            am["status"] = status;
            am["done_at"] = res["at"]?.DeepClone();
            AfterMerging = false;
            if (status != "done")
            {
                var out_ = AfterMergeOutput(t, am, JsonRead.AsString(res["command"]));
                var command = JsonRead.Truthy(res["command"]) ? JsonRead.Str(res["command"]) : "?";
                var code = JsonRead.Str(res["code"]);
                Emit(t, "after_merge_failed", Lang.L(
                    $"{id}: команда после мержа «{command}» не удалась (код {code}); вывод — {out_}, кнопка «Вывод» в панели",
                    $"{id}: the after-merge command `{command}` failed (exit code {code}); output: {out_}, the \"Output\" button in the panel"),
                    key: key);
            }

            return true;
        }

        if (ProcessInfo.OwnerAlive(am) == 0 && AgeMinutes(am["at"]) > 1)
        {
            am["status"] = "lost"; // the process is gone without a result (the machine was off): no second start
            foreach (var s in JsonRead.Or(am["scripts"], null) as JsonArray ?? [])
            {
                if (s is JsonObject row && JsonRead.AsString(row["status"]) == "run")
                {
                    row["status"] = "fail";
                }
            }

            AfterMerging = false;
            Emit(t, "after_merge_failed", Lang.L(
                $"{id}: команды после мержа прервались без итога; журнал — .aiflow/{id}/after_merge.log",
                $"{id}: the after-merge commands stopped without a result; log: .aiflow/{id}/after_merge.log"), key: key);
            return true;
        }

        return false;
    }
}
