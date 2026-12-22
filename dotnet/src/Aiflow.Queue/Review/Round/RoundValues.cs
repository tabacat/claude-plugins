using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>The conversions of JSON and config values that the steps of a round share.</summary>
internal static class RoundValues
{
    /// <summary>A new object with the keys of both; the value of <paramref name="second"/> wins.</summary>
    public static JsonObject With(JsonObject first, JsonObject second)
    {
        var output = (JsonObject)first.DeepClone();
        foreach (var (key, value) in second)
        {
            output[key] = value?.DeepClone();
        }

        return output;
    }

    public static JsonArray Strings(IEnumerable<string> items) => new([.. items.Select(x => (JsonNode)x)]);

    public static List<string> StringList(JsonNode? node) => (node as JsonArray ?? []).Select(JsonRead.Str).ToList();

    /// <summary>
    /// The number of a config value: a number, a bool or a string of a number; a null, a list or an object is 0.
    /// </summary>
    public static double Float(JsonNode? node)
    {
        if (node is not JsonValue v)
        {
            return 0;
        }

        return v.GetValueKind() switch
        {
            JsonValueKind.Number => double.Parse(AiflowJson.NumberText(v), CultureInfo.InvariantCulture),
            JsonValueKind.True => 1,
            JsonValueKind.String => double.Parse(v.GetValue<string>().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture),
            _ => 0,
        };
    }
}
