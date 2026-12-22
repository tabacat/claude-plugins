using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>The scripts that run after a merge (<c>after_merge_rerun</c> of <c>aiflow_core.py</c>).</summary>
public static class AfterMerge
{
    /// <summary>
    /// <c>after_merge_rerun</c>: runs <c>after_merge</c> again from script <paramref name="index"/>. Gives the reason of
    /// a refusal (or "") and the new value of <c>t["after_merge"]</c>. Reasons: <c>state</c> (the task is not merged or
    /// there are no commands), <c>busy</c> (a run waits or goes), <c>index</c> (no such script). The scripts before the
    /// index and the successful ones after it keep their result; the others "wait".
    /// </summary>
    public static (string Reason, JsonObject Value) AfterMergeRerun(JsonObject t, IReadOnlyList<string> cmds, JsonNode? index,
        TimeProvider? clock = null)
    {
        var am = JsonRead.Or(t["after_merge"], null) as JsonObject;
        if (JsonRead.AsString(t["state"]) != "merged" || am is null || am.Count == 0 || cmds.Count == 0)
        {
            return ("state", []);
        }

        if (!JsonRead.Truthy(am["status"]))
        {
            return ("busy", []);
        }

        if (Integer(index) is not { } from || from < 0 || from >= cmds.Count)
        {
            return ("index", []);
        }

        var stored = JsonRead.Or(am["scripts"], null) as JsonArray ?? [];
        var scripts = new JsonArray();
        for (var i = 0; i < cmds.Count; i++)
        {
            var s = i < stored.Count && stored[i] is JsonObject o && JsonRead.AsString(o["cmd"]) == cmds[i] ? o : null;
            var keep = s is not null && (i < from || (i > from && JsonRead.AsString(s["status"]) == "ok"));
            scripts.Add(keep
                ? s!.DeepClone()
                : new JsonObject
                {
                    ["cmd"] = cmds[i],
                    ["status"] = "wait",
                    ["code"] = null,
                    ["at"] = null,
                    ["started"] = null,
                });
        }

        return (string.Empty, new JsonObject { ["wanted"] = Time.Iso(clock), ["from"] = from, ["scripts"] = scripts });
    }

    // isinstance(index, int) and not bool: a JSON number written without a fraction or an exponent
    private static long? Integer(JsonNode? node)
    {
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        return long.TryParse(v.ToJsonString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;
    }
}
