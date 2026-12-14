using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The reading part of <c>aiflow_serve.py</c>: the processes <c>aiflow serve</c> keeps for a task, by name. The rest
/// of the module (starting, stopping, restarting) is ported by its own task and uses these two members.
/// </summary>
public static class ServeFile
{
    /// <summary><c>serve_path</c>: <c>&lt;state&gt;/&lt;id&gt;/serve.json</c>.</summary>
    public static string ServePath(Store store, string tid) => Path.Combine(store.Runs, tid, "serve.json");

    /// <summary><c>entries</c>: name → entry (<c>{port, pid, cmd, …}</c>); values that are not objects are dropped.</summary>
    public static JsonObject Entries(Store store, string tid)
    {
        var data = Py.Or(PyJson.Read(ServePath(store, tid)), null) as JsonObject ?? [];
        var output = new JsonObject();
        foreach (var (name, value) in data)
        {
            if (value is JsonObject entry)
            {
                output[name] = entry.DeepClone();
            }
        }

        return output;
    }
}
