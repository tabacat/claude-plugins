using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The reading part of <c>aiflow_serve.py</c>: the processes <c>aiflow serve</c> keeps for a task, by name, and whether
/// they are alive. The rest of the module (starting, stopping, restarting) is ported by its own task and uses these members.
/// </summary>
public static class ServeFile
{
    /// <summary><c>serve_path</c>: <c>&lt;state&gt;/&lt;id&gt;/serve.json</c>.</summary>
    public static string ServePath(Store store, string tid) => Path.Combine(store.Runs, tid, "serve.json");

    /// <summary><c>entries</c>: name → entry (<c>{port, pid, cmd, …}</c>); values that are not objects are dropped.</summary>
    public static JsonObject Entries(Store store, string tid)
    {
        var data = JsonRead.Or(AiflowJson.Read(ServePath(store, tid)), null) as JsonObject ?? [];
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

    /// <summary><c>alive</c>: the process of the entry is still the one that was started.</summary>
    public static bool Alive(JsonObject entry) =>
        ProcessInfo.OwnerAlive(new JsonObject { ["pid"] = entry["pid"]?.DeepClone(), ["at"] = entry["at"]?.DeepClone() }) != 0;

    /// <summary><c>view</c>: <c>{name, url, port, alive, status}</c> of each process of the task, for the queue and the panel.</summary>
    public static List<JsonObject> View(Store store, string tid) =>
        [.. Entries(store, tid).Select(x =>
        {
            var e = (JsonObject)x.Value!;
            return new JsonObject
            {
                ["name"] = x.Key,
                ["url"] = e["url"]?.DeepClone(),
                ["port"] = e["port"]?.DeepClone(),
                ["alive"] = Alive(e),
                ["status"] = e["status"]?.DeepClone(),
            };
        })];
}
