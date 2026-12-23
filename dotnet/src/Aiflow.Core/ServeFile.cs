using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The processes <c>aiflow serve</c> keeps for a task, by name, and whether they are alive: the reading part, for the
/// queue and the panel.
/// </summary>
public static class ServeFile
{
    /// <summary>The file of the processes: <c>&lt;state&gt;/&lt;id&gt;/serve.json</c>.</summary>
    public static string ServePath(Store store, string tid) => Path.Combine(store.Runs, tid, "serve.json");

    /// <summary>Name → entry (<c>{port, pid, cmd, …}</c>); values that are not objects are dropped.</summary>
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

    /// <summary>The process of the entry is still the one that was started.</summary>
    public static bool Alive(JsonObject entry) =>
        ProcessInfo.OwnerAlive(new JsonObject { ["pid"] = entry["pid"]?.DeepClone(), ["at"] = entry["at"]?.DeepClone() }) != 0;

    /// <summary>
    /// <c>{name, url, port, alive, status, at}</c> of each process of the task; <c>at</c>: when it was started, a new
    /// value after each restart.
    /// </summary>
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
                ["at"] = e["at"]?.DeepClone(),
            };
        })];
}
