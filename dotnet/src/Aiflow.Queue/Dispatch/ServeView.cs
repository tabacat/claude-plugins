using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// <c>alive</c> and <c>view</c> of <c>aiflow_serve.py</c>: what the Dispatcher reads about the processes that
/// <c>aiflow serve</c> keeps for a task. Keeping them (restart, stop, kill) is <see cref="ServeProcesses"/>; the
/// command <c>aiflow serve</c> that starts them is ported by <c>dotnet-service</c>.
/// </summary>
public static class ServeView
{
    /// <summary><c>alive</c>: the process of the entry is still the one that was started.</summary>
    public static bool Alive(JsonObject entry) =>
        ProcessInfo.OwnerAlive(new JsonObject { ["pid"] = entry["pid"]?.DeepClone(), ["at"] = entry["at"]?.DeepClone() }) != 0;

    /// <summary><c>view</c>: <c>{name, url, port, alive, status}</c> of each process of the task.</summary>
    public static List<JsonObject> View(Store store, string tid) =>
        [.. ServeFile.Entries(store, tid).Select(x =>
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
