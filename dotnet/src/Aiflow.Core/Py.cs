using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// Python semantics the engine relies on when it reads JSON values: truthiness, <c>str()</c>, <c>int()</c>,
/// <c>repr()</c> of a string, <c>str.splitlines()</c>, ordinal <c>sorted()</c>. The ported code calls these where
/// the Python code writes <c>x or y</c>, <c>str(x)</c> or <c>int(x)</c>.
/// </summary>
public static class Py
{
    private const char LineSeparator = (char)0x2028;
    private const char ParagraphSeparator = (char)0x2029;

    /// <summary><c>bool(x)</c>: <c>None</c>, <c>false</c>, <c>0</c>, <c>""</c>, <c>[]</c> and <c>{}</c> are false.</summary>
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

    /// <summary><c>x or fallback</c>.</summary>
    public static JsonNode? Or(JsonNode? node, JsonNode? fallback) => Truthy(node) ? node : fallback;

    /// <summary>The string value, or null when the node is not a JSON string.</summary>
    public static string? AsString(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    /// <summary><c>str(x)</c> of a JSON value: <c>None</c>, <c>True</c>, numbers as Python prints them.</summary>
    public static string Str(JsonNode? node) => node switch
    {
        null => "None",
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.True => "True",
            JsonValueKind.False => "False",
            JsonValueKind.Null => "None",
            JsonValueKind.Number => PyJson.NumberText(v),
            _ => v.ToJsonString(),
        },
        _ => PyJson.Line(node),
    };

    /// <summary><c>int(x)</c>: integers, floats (truncated), bools and strings of an integer; null when Python raises.</summary>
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
                var text = PyJson.NumberText(v);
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

    /// <summary><c>repr(s)</c> of a string: single quotes unless the text has a single quote and no double one.</summary>
    public static string Repr(string s)
    {
        var quote = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
        var sb = new StringBuilder(s.Length + 2).Append(quote);
        foreach (var c in s)
        {
            switch (c)
            {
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
                default:
                    if (c == quote)
                    {
                        sb.Append('\\').Append(c);
                    }
                    else if (c < 0x20 || c == 0x7f)
                    {
                        sb.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        return sb.Append(quote).ToString();
    }

    /// <summary>
    /// <c>str.splitlines()</c>: splits on LF, CR, CRLF, VT, FF, the separators 0x1C–0x1E, NEL (0x85), U+2028 and
    /// U+2029; no empty last line after a final break.
    /// </summary>
    public static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!IsLineBreak(c))
            {
                continue;
            }

            lines.Add(text[start..i]);
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
            }

            start = i + 1;
        }

        if (start < text.Length)
        {
            lines.Add(text[start..]);
        }

        return lines;
    }

    /// <summary><c>items[-n:]</c> with Python slice rules (<c>n = 0</c> gives every item).</summary>
    public static List<T> Last<T>(IReadOnlyList<T> items, int n)
    {
        var start = -n;
        start = start < 0 ? Math.Max(0, items.Count + start) : Math.Min(start, items.Count);
        return items.Skip(start).ToList();
    }

    /// <summary><c>sorted(strings)</c>: by code point.</summary>
    public static List<string> Sorted(IEnumerable<string> items)
    {
        var list = items.ToList();
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    /// <summary>
    /// <c>difflib.get_close_matches(word, possibilities, n, cutoff)</c>: the best <paramref name="n"/> candidates whose
    /// <c>SequenceMatcher(None, x, word).ratio()</c> is at least <paramref name="cutoff"/>, best first; equal scores
    /// in reverse code point order of the candidate (<c>heapq.nlargest</c> of <c>(score, x)</c>).
    /// </summary>
    public static List<string> CloseMatches(string word, IEnumerable<string> possibilities, int n = 3, double cutoff = 0.6)
    {
        if (n <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(n), n, "n must be > 0");
        }

        if (cutoff is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(cutoff), cutoff, "cutoff must be in [0.0, 1.0]");
        }

        var matcher = new SequenceMatcher(CodePoints(word));
        var result = new List<(double Score, string Word)>();
        foreach (var x in possibilities)
        {
            matcher.SetSeq1(CodePoints(x));
            if (matcher.RealQuickRatio() >= cutoff && matcher.QuickRatio() >= cutoff && matcher.Ratio() >= cutoff)
            {
                result.Add((matcher.Ratio(), x));
            }
        }

        return result
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => r.Word, StringComparer.Ordinal)
            .Take(n)
            .Select(r => r.Word)
            .ToList();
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

    private static bool IsLineBreak(char c) =>
        c is '\n' or '\r' or '\v' or '\f' or (char)0x1c or (char)0x1d or (char)0x1e or (char)0x85 or LineSeparator
            or ParagraphSeparator;

    // a Python str is a sequence of code points, not of UTF-16 units
    private static int[] CodePoints(string s) => s.EnumerateRunes().Select(r => r.Value).ToArray();

    /// <summary>
    /// <c>difflib.SequenceMatcher</c> with <c>isjunk=None</c> and <c>autojunk=True</c>, as far as
    /// <c>get_close_matches</c> uses it: <c>b</c> is fixed, <c>a</c> changes.
    /// </summary>
    private sealed class SequenceMatcher
    {
        private readonly int[] _b;
        private readonly Dictionary<int, List<int>> _b2j = [];
        private readonly Dictionary<int, int> _fullBCount = [];
        private int[] _a = [];
        private double? _ratio;

        public SequenceMatcher(int[] b)
        {
            _b = b;
            for (var i = 0; i < b.Length; i++)
            {
                if (!_b2j.TryGetValue(b[i], out var list))
                {
                    _b2j[b[i]] = list = [];
                }

                list.Add(i);
                _fullBCount[b[i]] = _fullBCount.GetValueOrDefault(b[i]) + 1;
            }

            // autojunk: in a long b, an element on more than 1% of the places is "popular" and not looked up
            if (b.Length >= 200)
            {
                var ntest = (b.Length / 100) + 1;
                foreach (var (elt, idxs) in _b2j.ToList())
                {
                    if (idxs.Count > ntest)
                    {
                        _b2j.Remove(elt);
                    }
                }
            }
        }

        public void SetSeq1(int[] a)
        {
            _a = a;
            _ratio = null;
        }

        public double RealQuickRatio() => Calculate(Math.Min(_a.Length, _b.Length));

        public double QuickRatio()
        {
            var avail = new Dictionary<int, int>();
            var matches = 0;
            foreach (var elt in _a)
            {
                var numb = avail.TryGetValue(elt, out var left) ? left : _fullBCount.GetValueOrDefault(elt);
                avail[elt] = numb - 1;
                if (numb > 0)
                {
                    matches++;
                }
            }

            return Calculate(matches);
        }

        public double Ratio()
        {
            if (_ratio is { } cached)
            {
                return cached;
            }

            var matches = 0;
            var queue = new Stack<(int Alo, int Ahi, int Blo, int Bhi)>();
            queue.Push((0, _a.Length, 0, _b.Length));
            while (queue.Count > 0)
            {
                var (alo, ahi, blo, bhi) = queue.Pop();
                var (i, j, k) = FindLongestMatch(alo, ahi, blo, bhi);
                if (k == 0)
                {
                    continue;
                }

                matches += k;
                if (alo < i && blo < j)
                {
                    queue.Push((alo, i, blo, j));
                }

                if (i + k < ahi && j + k < bhi)
                {
                    queue.Push((i + k, ahi, j + k, bhi));
                }
            }

            _ratio = Calculate(matches);
            return _ratio.Value;
        }

        private double Calculate(int matches)
        {
            var length = _a.Length + _b.Length;
            return length > 0 ? 2.0 * matches / length : 1.0;
        }

        private (int I, int J, int K) FindLongestMatch(int alo, int ahi, int blo, int bhi)
        {
            var (besti, bestj, bestsize) = (alo, blo, 0);
            var j2len = new Dictionary<int, int>();
            for (var i = alo; i < ahi; i++)
            {
                var newj2len = new Dictionary<int, int>();
                if (_b2j.TryGetValue(_a[i], out var js))
                {
                    foreach (var j in js)
                    {
                        if (j < blo)
                        {
                            continue;
                        }

                        if (j >= bhi)
                        {
                            break;
                        }

                        var k = newj2len[j] = j2len.GetValueOrDefault(j - 1) + 1;
                        if (k > bestsize)
                        {
                            (besti, bestj, bestsize) = (i - k + 1, j - k + 1, k);
                        }
                    }
                }

                j2len = newj2len;
            }

            // no junk: the match grows over equal popular elements on both sides
            while (besti > alo && bestj > blo && _a[besti - 1] == _b[bestj - 1])
            {
                (besti, bestj, bestsize) = (besti - 1, bestj - 1, bestsize + 1);
            }

            while (besti + bestsize < ahi && bestj + bestsize < bhi && _a[besti + bestsize] == _b[bestj + bestsize])
            {
                bestsize++;
            }

            return (besti, bestj, bestsize);
        }
    }
}
