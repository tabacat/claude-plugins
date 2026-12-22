using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.View;

/// <summary>How the panel state reads the JSON of the store: a value that is not set, an empty one and a wrong type alike.</summary>
internal static class ViewNodes
{
    // phase.json of the task: {} when there is none
    internal static JsonObject Phase(Store store, string tid) =>
        Obj(AiflowJson.Read(Path.Combine(store.Runs, tid, "phase.json"))) ?? [];

    // the state of the task; a task without the key is "new"
    internal static string? State(JsonObject t) => t.TryGetPropertyValue("state", out var st) ? JsonRead.AsString(st) : "new";

    // an object, or null for an empty or missing one
    internal static JsonObject? Obj(JsonNode? node) => JsonRead.Or(node, null) as JsonObject;

    // the items of a list; a value that is not a list is no items
    internal static IEnumerable<JsonNode?> Items(JsonNode? node) => JsonRead.Or(node, null) as JsonArray ?? [];

    // the text of a value, null for an empty or missing one
    internal static string? Text(JsonNode? node) => JsonRead.Truthy(node) ? JsonRead.Str(node) : null;

    internal static JsonNode? C(JsonNode? node) => node?.DeepClone();

    internal static bool IsIn(JsonNode? state, IReadOnlySet<string> states) => JsonRead.AsString(state) is { } s && states.Contains(s);

    // the value as an integer, 0 when there is none
    internal static long Count(JsonNode? node) => Formats.Count(node);
}
