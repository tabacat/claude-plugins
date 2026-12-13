using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aiflow.Server.Tests.Nodes;

/// <summary>
/// The protocol schemas of the plugin (<c>plugins/aiflow/protocol/</c>) and a validator for the keyword subset they declare to use
/// (protocol README: type, properties, required, additionalProperties, const, enum, pattern, minLength,
/// maxLength, format, items, minItems, contains and annotations). Any other keyword fails the test, so a
/// schema update that needs more is noticed instead of silently passing.
/// </summary>
public static partial class ProtocolSchemas
{
    public static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "protocol");

    public static string ExamplesDir => Path.Combine(Dir, "examples");

    private static readonly HashSet<string> Annotations = ["$schema", "$id", "title", "description"];

    public static JsonElement Load(string schemaName) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(Dir, schemaName + ".json"))).RootElement;

    public static void AssertValid(string schemaName, string json)
    {
        var errors = Validate(Load(schemaName), JsonDocument.Parse(json).RootElement);
        Assert.True(errors.Count == 0, $"{schemaName}: {string.Join("; ", errors)}\n{json}");
    }

    public static List<string> Validate(JsonElement schema, JsonElement value)
    {
        var errors = new List<string>();
        Check(schema, value, "$", errors);
        return errors;
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(\.\d+)?([Zz]|[+-]\d{2}:\d{2})$")]
    private static partial Regex DateTimeFormat();

    private static void Check(JsonElement schema, JsonElement value, string path, List<string> errors)
    {
        foreach (var keyword in schema.EnumerateObject())
        {
            var rule = keyword.Value;
            switch (keyword.Name)
            {
                case var name when Annotations.Contains(name):
                    break;
                case "type":
                    if (!HasType(value, rule.GetString()!))
                    {
                        errors.Add($"{path}: not of type {rule.GetString()}");
                    }

                    break;
                case "const":
                    if (!JsonElement.DeepEquals(rule, value))
                    {
                        errors.Add($"{path}: not equal to {rule.GetRawText()}");
                    }

                    break;
                case "enum":
                    if (!rule.EnumerateArray().Any(option => JsonElement.DeepEquals(option, value)))
                    {
                        errors.Add($"{path}: not one of {rule.GetRawText()}");
                    }

                    break;
                case "pattern":
                    if (value.ValueKind == JsonValueKind.String && !Regex.IsMatch(value.GetString()!, rule.GetString()!))
                    {
                        errors.Add($"{path}: does not match {rule.GetString()}");
                    }

                    break;
                case "minLength":
                    if (value.ValueKind == JsonValueKind.String && Length(value) < rule.GetInt32())
                    {
                        errors.Add($"{path}: shorter than {rule.GetInt32()}");
                    }

                    break;
                case "maxLength":
                    if (value.ValueKind == JsonValueKind.String && Length(value) > rule.GetInt32())
                    {
                        errors.Add($"{path}: longer than {rule.GetInt32()}");
                    }

                    break;
                case "format":
                    if (rule.GetString() != "date-time")
                    {
                        throw new NotSupportedException($"format {rule.GetString()}");
                    }

                    if (value.ValueKind == JsonValueKind.String
                        && (!DateTimeFormat().IsMatch(value.GetString()!)
                            || !DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
                    {
                        errors.Add($"{path}: not a date-time");
                    }

                    break;
                case "required":
                    if (value.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var name in rule.EnumerateArray().Select(r => r.GetString()!))
                        {
                            if (!value.TryGetProperty(name, out _))
                            {
                                errors.Add($"{path}: missing {name}");
                            }
                        }
                    }

                    break;
                case "properties":
                    if (value.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var property in value.EnumerateObject())
                        {
                            if (rule.TryGetProperty(property.Name, out var propertySchema))
                            {
                                Check(propertySchema, property.Value, path + "." + property.Name, errors);
                            }
                        }
                    }

                    break;
                case "additionalProperties":
                    if (value.ValueKind == JsonValueKind.Object)
                    {
                        var known = schema.TryGetProperty("properties", out var p)
                            ? p.EnumerateObject().Select(x => x.Name).ToHashSet()
                            : [];
                        foreach (var property in value.EnumerateObject().Where(x => !known.Contains(x.Name)))
                        {
                            if (rule.ValueKind == JsonValueKind.False)
                            {
                                errors.Add($"{path}: unexpected property {property.Name}");
                            }
                            else if (rule.ValueKind == JsonValueKind.Object)
                            {
                                Check(rule, property.Value, path + "." + property.Name, errors);
                            }
                        }
                    }

                    break;
                case "items":
                    if (value.ValueKind == JsonValueKind.Array)
                    {
                        var i = 0;
                        foreach (var item in value.EnumerateArray())
                        {
                            Check(rule, item, $"{path}[{i++}]", errors);
                        }
                    }

                    break;
                case "minItems":
                    if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() < rule.GetInt32())
                    {
                        errors.Add($"{path}: fewer than {rule.GetInt32()} items");
                    }

                    break;
                case "contains":
                    if (value.ValueKind == JsonValueKind.Array
                        && !value.EnumerateArray().Any(item => Validate(rule, item).Count == 0))
                    {
                        errors.Add($"{path}: no item matches {rule.GetRawText()}");
                    }

                    break;
                default:
                    throw new NotSupportedException($"JSON Schema keyword '{keyword.Name}' is not supported by this validator.");
            }
        }
    }

    private static int Length(JsonElement value) => value.GetString()!.EnumerateRunes().Count();

    private static bool HasType(JsonElement value, string type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var d) && decimal.Truncate(d) == d,
        _ => throw new NotSupportedException($"type {type}"),
    };
}
