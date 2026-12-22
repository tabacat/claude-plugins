using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// Reads JSON values of any kind with fixed rules: which values count as false, and a value as text or as a number.
/// </summary>
public static class JsonRead
{
    /// <summary>
    /// False for null (or no value), <c>false</c>, <c>0</c>, <c>""</c>, <c>[]</c> and <c>{}</c>; true for everything else.
    /// </summary>
    public static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonObject o => o.Count > 0,
        JsonArray a => a.Count > 0,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => false,
            JsonValueKind.String => v.GetValue<string>().Length > 0,
            JsonValueKind.Number => Number(v) != 0,
            _ => true,
        },
        _ => true,
    };

    /// <summary>The node when it is <see cref="Truthy"/>, else the fallback: <c>0</c>, <c>""</c> and <c>[]</c> give the fallback too.</summary>
    public static JsonNode? Or(JsonNode? node, JsonNode? fallback) => Truthy(node) ? node : fallback;

    /// <summary>The string value, or null when the node is not a JSON string.</summary>
    public static string? AsString(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    /// <summary>
    /// A JSON value as text: a string as it is, null as <c>None</c>, booleans as <c>True</c> and <c>False</c>, a number
    /// by <see cref="AiflowJson.NumberText"/>, an array or an object as one line of JSON.
    /// </summary>
    public static string Str(JsonNode? node) => node switch
    {
        null => "None",
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.True => "True",
            JsonValueKind.False => "False",
            JsonValueKind.Null => "None",
            JsonValueKind.Number => AiflowJson.NumberText(v),
            _ => v.ToJsonString(),
        },
        _ => AiflowJson.Line(node),
    };

    /// <summary>
    /// The value as an integer: integers, floats (the fraction is cut off), booleans (1 and 0) and strings of an integer;
    /// null for everything else and for a number beyond <see cref="long"/>.
    /// </summary>
    public static long? Int(JsonNode? node)
    {
        if (node is not JsonValue v)
        {
            return null;
        }

        switch (v.GetValueKind())
        {
            case JsonValueKind.True:
                return 1;
            case JsonValueKind.False:
                return 0;
            case JsonValueKind.Number:
                var text = AiflowJson.NumberText(v);
                if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole))
                {
                    return whole;
                }

                var d = Number(v);
                return double.IsFinite(d) && Math.Abs(d) < 9.2e18 ? (long)Math.Truncate(d) : null;
            case JsonValueKind.String:
                var s = v.GetValue<string>().Trim().Replace("_", string.Empty, StringComparison.Ordinal);
                return long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// The value as a floating-point number: numbers, booleans (1 and 0) and strings of a number, <c>inf</c>,
    /// <c>infinity</c> and <c>nan</c> included; null for everything else.
    /// </summary>
    public static double? Float(JsonNode? node)
    {
        if (node is not JsonValue v)
        {
            return null;
        }

        switch (v.GetValueKind())
        {
            case JsonValueKind.True:
                return 1;
            case JsonValueKind.False:
                return 0;
            case JsonValueKind.Number:
                return double.Parse(AiflowJson.NumberText(v), NumberStyles.Float, CultureInfo.InvariantCulture);
            case JsonValueKind.String:
                var s = v.GetValue<string>().Trim().Replace("_", string.Empty, StringComparison.Ordinal);
                return s.ToLowerInvariant() switch
                {
                    "inf" or "+inf" or "infinity" or "+infinity" => double.PositiveInfinity,
                    "-inf" or "-infinity" => double.NegativeInfinity,
                    "nan" or "+nan" or "-nan" => double.NaN,
                    _ => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null,
                };
            default:
                return null;
        }
    }

    /// <summary>A JSON number as a double, whether it was parsed or created from a CLR value.</summary>
    internal static double Number(JsonValue v)
    {
        if (v.TryGetValue<JsonElement>(out var e))
        {
            return e.TryGetDouble(out var parsed) ? parsed : double.Parse(e.GetRawText(), CultureInfo.InvariantCulture);
        }

        if (v.TryGetValue<double>(out var d))
        {
            return d;
        }

        if (v.TryGetValue<long>(out var l))
        {
            return l;
        }

        if (v.TryGetValue<int>(out var i))
        {
            return i;
        }

        if (v.TryGetValue<float>(out var f))
        {
            return f;
        }

        if (v.TryGetValue<decimal>(out var m))
        {
            return (double)m;
        }

        return double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture);
    }
}
