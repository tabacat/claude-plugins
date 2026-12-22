using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>Session reports, <c>.aiflow/&lt;id&gt;/report.json</c> (<c>write_report</c> of <c>aiflow_store.py</c>).</summary>
public static class Reports
{
    /// <summary>
    /// <c>write_report</c>: writes the report of a session and adds it to the task log. <paramref name="model"/>,
    /// <paramref name="effort"/> and <paramref name="context"/> are those of an interactive session, checked as the
    /// worker settings.
    /// </summary>
    public static JsonObject WriteReport(string root, string tid, string role, string status, long? pr = null,
        string summary = "", string details = "", string? complexity = null, string? model = null,
        string? effort = null, TimeProvider? clock = null, string? context = null)
    {
        var store = new Store(root, clock);
        if (!JsonRead.Truthy(store.Task(tid)))
        {
            throw new AiflowError(Lang.L($"задача {tid} не найдена в {store.Runs}", $"task {tid} not found in {store.Runs}"));
        }

        var rep = new JsonObject
        {
            ["rid"] = Guid.NewGuid().ToString("N"),
            ["at"] = Time.Iso(clock),
            ["role"] = role,
            ["status"] = status,
            ["pr"] = pr,
            ["summary"] = summary.Trim(),
            ["details"] = details.Trim(),
        };
        if (!string.IsNullOrEmpty(complexity))
        {
            rep["complexity"] = complexity;
        }

        foreach (var (field, value) in new[] { ("model", model), ("effort", effort), ("context", context) })
        {
            if (Models.CheckModelField($"worker_{field}", value) is { Length: > 0 } checkedValue)
            {
                rep[field] = checkedValue;
            }
        }

        AiflowJson.Write(Path.Combine(store.Runs, tid, "report.json"), rep);
        store.Log(tid, new JsonObject { ["report"] = rep.DeepClone() });
        return rep;
    }
}
