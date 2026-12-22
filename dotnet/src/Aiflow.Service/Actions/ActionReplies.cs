using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Actions;

/// <summary>The answers of the panel actions and the fields of their requests.</summary>
internal static class ActionReplies
{
    internal static (int, JsonObject) Ok(JsonObject? extra = null)
    {
        var output = new JsonObject { ["ok"] = true };
        foreach (var (k, v) in extra ?? [])
        {
            output[k] = v?.DeepClone();
        }

        return (200, output);
    }

    internal static (int, JsonObject) Error(int status, string message) => (status, new JsonObject { ["error"] = message });

    /// <summary><c>_unknown</c>.</summary>
    internal static (int, JsonObject) Unknown() => Error(400, L("неизвестное действие", "unknown action"));

    internal static string? Id(JsonObject body) => JsonRead.Truthy(body["id"]) ? JsonRead.Str(body["id"]) : null;

    internal static string Value(JsonObject body) => JsonRead.Truthy(body["value"]) ? JsonRead.Str(body["value"]) : string.Empty;

    /// <summary><c>" ".join(text.split())</c>, cut to <paramref name="max"/>.</summary>
    internal static string OneLine(string text, int max)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length > max ? line[..max] : line;
    }
}
