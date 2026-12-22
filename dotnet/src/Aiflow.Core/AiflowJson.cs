using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>
/// JSON files and lines exactly as the Python engine writes them (<c>write_json</c>, <c>read_json</c>,
/// <c>json.dumps</c>), so that a file written by either engine has the same bytes.
/// <list type="bullet">
/// <item><see cref="Text"/>: <c>json.dumps(x, ensure_ascii=False, indent=2) + "\n"</c>.</item>
/// <item><see cref="Line"/>: <c>json.dumps(x, ensure_ascii=False)</c>, one line with <c>", "</c> and <c>": "</c>.</item>
/// <item><see cref="Dumps"/>: <c>json.dumps(x)</c>, non-ASCII escaped as <c>\uXXXX</c>.</item>
/// </list>
/// Python writes text files in text mode: on Windows every <c>\n</c> becomes <c>\r\n</c> on disk (<see cref="TextMode"/>).
/// </summary>
public static partial class AiflowJson
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Indented text with a final newline, as <c>write_json</c> puts it in the file (before <see cref="TextMode"/>).</summary>
    public static string Text(JsonNode? node)
    {
        var sb = new StringBuilder();
        WriteNode(sb, node, 0, indented: true, ascii: false);
        return sb.Append('\n').ToString();
    }

    /// <summary>
    /// <c>json.dumps(x, ensure_ascii=False, indent=width)</c> without a final newline (<c>opencode.json</c> of the
    /// reviewer has <c>indent=1</c>).
    /// </summary>
    public static string Indented(JsonNode? node, int width)
    {
        var sb = new StringBuilder();
        WriteNode(sb, node, 0, indented: true, ascii: false, width);
        return sb.ToString();
    }

    /// <summary>One line, non-ASCII as is: a line of <c>events.jsonl</c>, <c>commands.jsonl</c>, <c>log.jsonl</c>.</summary>
    public static string Line(JsonNode? node)
    {
        var sb = new StringBuilder();
        WriteNode(sb, node, 0, indented: false, ascii: false);
        return sb.ToString();
    }

    /// <summary>One line, non-ASCII escaped: <c>json.dumps</c> with its defaults (the body of a lock file).</summary>
    public static string Dumps(JsonNode? node)
    {
        var sb = new StringBuilder();
        WriteNode(sb, node, 0, indented: false, ascii: true);
        return sb.ToString();
    }

    /// <summary>Text as Python's text mode writes it: <c>\n</c> is <c>\r\n</c> on Windows.</summary>
    public static string TextMode(string text) =>
        OperatingSystem.IsWindows() ? text.Replace("\n", "\r\n", StringComparison.Ordinal) : text;

    /// <summary>UTF-8 bytes of <paramref name="text"/> in text mode, without BOM.</summary>
    public static byte[] TextModeBytes(string text) => Utf8.GetBytes(TextMode(text));

    /// <summary>
    /// <c>write_json</c>: writes <c>.&lt;name&gt;.&lt;pid&gt;.tmp</c> next to the file, then replaces the file with it.
    /// On Windows the replace fails while another process has the file open: 40 tries, 50 ms apart.
    /// </summary>
    public static void Write(string path, JsonNode? node)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(full)}.{Environment.ProcessId}.tmp");
        File.WriteAllBytes(tmp, TextModeBytes(Text(node)));
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(tmp, full, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 39)
                {
                    File.Delete(tmp);
                    throw;
                }

                Thread.Sleep(50);
            }
        }
    }

    /// <summary>
    /// <c>read_json</c>: the value of the file, or null when it is missing or not valid JSON. A file being replaced
    /// by another process is read again (40 tries, 50 ms apart). A file that holds <c>null</c> also gives null.
    /// </summary>
    public static JsonNode? Read(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var bytes = ReadShared(path);
                // Python's json.loads refuses a text that starts with a BOM.
                if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                {
                    return null;
                }

                return Parse(bytes);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException
                or ArgumentException)
            {
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 39)
                {
                    return null;
                }

                Thread.Sleep(50);
            }
        }
    }

    /// <summary>
    /// All bytes of the file, opened as Python's <c>open()</c> opens it on Windows: other handles may read, write,
    /// append (and here also delete or replace) while it is read. <c>File.ReadAllBytes</c> would deny them writing,
    /// so a Python append to <c>events.jsonl</c> during a .NET read would fail.
    /// </summary>
    public static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.SequentialScan);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary><c>json.loads</c>: a repeated key keeps its first place and its last value. Throws <see cref="JsonException"/>.</summary>
    public static JsonNode? Parse(string text) => Parse(Utf8.GetBytes(text));

    /// <summary><see cref="Parse(string)"/> that answers false instead of throwing.</summary>
    public static bool TryParse(string text, out JsonNode? node)
    {
        try
        {
            node = Parse(text);
            return true;
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            node = null;
            return false;
        }
    }

    /// <summary>Appends one line in text mode (UTF-8), creating the file: <c>open("a").write(line + "\n")</c>.</summary>
    public static void AppendLine(string path, string line)
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        var bytes = TextModeBytes(line + "\n");
        stream.Write(bytes);
    }

    /// <summary>A number as Python prints it: integers digit for digit, floats as <c>repr(float)</c>.</summary>
    public static string NumberText(JsonValue v)
    {
        if (v.TryGetValue<JsonElement>(out var e))
        {
            var raw = e.GetRawText();
            if (IntegerLiteral().IsMatch(raw))
            {
                return raw == "-0" ? "0" : raw;
            }

            return FloatText(e.TryGetDouble(out var parsed) ? parsed : double.Parse(raw, CultureInfo.InvariantCulture));
        }

        if (v.TryGetValue<double>(out var d))
        {
            return FloatText(d);
        }

        if (v.TryGetValue<float>(out var f))
        {
            return FloatText(f);
        }

        if (v.TryGetValue<decimal>(out var m))
        {
            return FloatText((double)m);
        }

        return v.ToJsonString();
    }

    /// <summary>
    /// <c>repr(float)</c> as <c>json.dumps</c> writes it: the shortest digits that read back the same; exponent form
    /// below 1e-4 and from 1e16 (<c>1e-05</c>, <c>1e+16</c>), else <c>1.0</c>, <c>0.0001</c>; <c>NaN</c>, <c>Infinity</c>.
    /// </summary>
    public static string FloatText(double d)
    {
        if (double.IsNaN(d))
        {
            return "NaN";
        }

        if (double.IsInfinity(d))
        {
            return d > 0 ? "Infinity" : "-Infinity";
        }

        var sign = double.IsNegative(d) ? "-" : string.Empty;
        if (d == 0)
        {
            return sign + "0.0";
        }

        // Shortest round-trip digits, then the position of the decimal point: value = 0.DIGITS × 10^decpt.
        var r = Math.Abs(d).ToString("R", CultureInfo.InvariantCulture);
        var exp = 0;
        var ePos = r.IndexOfAny(['E', 'e']);
        if (ePos >= 0)
        {
            exp = int.Parse(r[(ePos + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            r = r[..ePos];
        }

        var point = r.IndexOf('.', StringComparison.Ordinal);
        var digits = point >= 0 ? r.Remove(point, 1) : r;
        var decpt = (point >= 0 ? point : r.Length) + exp;
        var lead = 0;
        while (lead < digits.Length - 1 && digits[lead] == '0')
        {
            lead++;
        }

        digits = digits[lead..].TrimEnd('0');
        decpt -= lead;
        if (digits.Length == 0)
        {
            return sign + "0.0";
        }

        string body;
        if (decpt <= -4 || decpt > 16)
        {
            var e = decpt - 1;
            body = digits[..1] + (digits.Length > 1 ? "." + digits[1..] : string.Empty) + "e" + (e < 0 ? "-" : "+")
                + Math.Abs(e).ToString("00", CultureInfo.InvariantCulture);
        }
        else if (decpt <= 0)
        {
            body = "0." + new string('0', -decpt) + digits;
        }
        else if (decpt >= digits.Length)
        {
            body = digits + new string('0', decpt - digits.Length) + ".0";
        }
        else
        {
            body = digits[..decpt] + "." + digits[decpt..];
        }

        return sign + body;
    }

    private static JsonNode? Parse(byte[] utf8)
    {
        using var document = JsonDocument.Parse(utf8);
        return FromElement(document.RootElement);
    }

    private static JsonNode? FromElement(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                var obj = new JsonObject();
                foreach (var property in e.EnumerateObject())
                {
                    obj[property.Name] = FromElement(property.Value);
                }

                return obj;
            case JsonValueKind.Array:
                var arr = new JsonArray();
                foreach (var item in e.EnumerateArray())
                {
                    arr.Add(FromElement(item));
                }

                return arr;
            case JsonValueKind.String:
                return JsonValue.Create(e.GetString()!);
            case JsonValueKind.True:
                return JsonValue.Create(true);
            case JsonValueKind.False:
                return JsonValue.Create(false);
            case JsonValueKind.Number:
                return JsonValue.Create(e.Clone());
            default:
                return null;
        }
    }

    private static void WriteNode(StringBuilder sb, JsonNode? node, int level, bool indented, bool ascii, int width = 2)
    {
        switch (node)
        {
            case null:
                sb.Append("null");
                return;
            case JsonObject obj:
                if (obj.Count == 0)
                {
                    sb.Append("{}");
                    return;
                }

                sb.Append('{');
                var firstKey = true;
                foreach (var (key, value) in obj)
                {
                    Separator(sb, ref firstKey, level + 1, indented, width);
                    WriteString(sb, key, ascii);
                    sb.Append(": ");
                    WriteNode(sb, value, level + 1, indented, ascii, width);
                }

                Close(sb, level, indented, width).Append('}');
                return;
            case JsonArray arr:
                if (arr.Count == 0)
                {
                    sb.Append("[]");
                    return;
                }

                sb.Append('[');
                var firstItem = true;
                foreach (var item in arr)
                {
                    Separator(sb, ref firstItem, level + 1, indented, width);
                    WriteNode(sb, item, level + 1, indented, ascii, width);
                }

                Close(sb, level, indented, width).Append(']');
                return;
            case JsonValue v:
                switch (v.GetValueKind())
                {
                    case JsonValueKind.String:
                        WriteString(sb, v.GetValue<string>(), ascii);
                        return;
                    case JsonValueKind.True:
                        sb.Append("true");
                        return;
                    case JsonValueKind.False:
                        sb.Append("false");
                        return;
                    case JsonValueKind.Number:
                        sb.Append(NumberText(v));
                        return;
                    default:
                        sb.Append("null");
                        return;
                }
        }
    }

    private static void Separator(StringBuilder sb, ref bool first, int level, bool indented, int width)
    {
        if (!first)
        {
            sb.Append(indented ? "," : ", ");
        }

        first = false;
        if (indented)
        {
            sb.Append('\n').Append(' ', level * width);
        }
    }

    private static StringBuilder Close(StringBuilder sb, int level, bool indented, int width) =>
        indented ? sb.Append('\n').Append(' ', level * width) : sb;

    private static void WriteString(StringBuilder sb, string s, bool ascii)
    {
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"':
                    sb.Append("\\\"");
                    break;
                case '\\':
                    sb.Append("\\\\");
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                case '\b':
                    sb.Append("\\b");
                    break;
                case '\f':
                    sb.Append("\\f");
                    break;
                default:
                    if (c < 0x20 || (ascii && c > 0x7e))
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        sb.Append('"');
    }

    [GeneratedRegex(@"^-?[0-9]+$")]
    private static partial Regex IntegerLiteral();
}
