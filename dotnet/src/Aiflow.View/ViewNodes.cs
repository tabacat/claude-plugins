using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.View;

/// <summary>How the panel state reads the JSON of the store: a value that is not set, an empty one and a wrong type alike.</summary>
internal static class ViewNodes
{
    // phase.json of the task: {} when there is none
    internal static JsonObject Phase(Store store, string tid) =>
        Obj(PyJson.Read(Path.Combine(store.Runs, tid, "phase.json"))) ?? [];

    // t.get("state", "new")
    internal static string? State(JsonObject t) => t.TryGetPropertyValue("state", out var st) ? Py.AsString(st) : "new";

    // x or {}: a dictionary, or null for an empty or missing one
    internal static JsonObject? Obj(JsonNode? node) => Py.Or(node, null) as JsonObject;

    // the items of a list; a value that is not a list is no items
    internal static IEnumerable<JsonNode?> Items(JsonNode? node) => Py.Or(node, null) as JsonArray ?? [];

    // str(x) of a set value, null for a missing one: the text parse_iso and age_minutes get
    internal static string? Text(JsonNode? node) => Py.Truthy(node) ? Py.Str(node) : null;

    internal static JsonNode? C(JsonNode? node) => node?.DeepClone();

    internal static bool IsIn(JsonNode? state, IReadOnlySet<string> states) => Py.AsString(state) is { } s && states.Contains(s);

    // int(x or 0)
    internal static long Count(JsonNode? node) => Formats.Count(node);
}
