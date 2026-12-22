using System.Globalization;
using System.Text;

namespace Aiflow.Core;

/// <summary>Text helpers with fixed rules: quoting, lines, the last items, ordinal order, close matches.</summary>
public static class TextTools
{
    private const char LineSeparator = (char)0x2028;
    private const char ParagraphSeparator = (char)0x2029;

    /// <summary>
    /// The text in quotes, for a message: single quotes, or double ones when the text has a single quote and no double
    /// one. The quote, a backslash and control characters are escaped with a backslash.
    /// </summary>
    public static string Quoted(string s)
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
    /// The lines of the text: splits on LF, CR, CRLF, VT, FF, the separators 0x1C–0x1E, NEL (0x85), U+2028 and U+2029;
    /// no empty last line after a final break.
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

    /// <summary>
    /// The last <paramref name="n"/> items, or all of them when there are fewer. <c>n = 0</c> gives every item, not none.
    /// </summary>
    public static List<T> Last<T>(IReadOnlyList<T> items, int n)
    {
        var start = -n;
        start = start < 0 ? Math.Max(0, items.Count + start) : Math.Min(start, items.Count);
        return items.Skip(start).ToList();
    }

    /// <summary>The strings in ordinal order (<see cref="StringComparer.Ordinal"/>), whatever the current culture is.</summary>
    public static List<string> Sorted(IEnumerable<string> items)
    {
        var list = items.ToList();
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    /// <summary>
    /// The best <paramref name="n"/> candidates whose similarity to the word (<see cref="SequenceMatcher.Ratio"/>, 0 to 1)
    /// is at least <paramref name="cutoff"/>, best first; candidates with equal scores are in reverse ordinal order.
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

    private static bool IsLineBreak(char c) =>
        c is '\n' or '\r' or '\v' or '\f' or (char)0x1c or (char)0x1d or (char)0x1e or (char)0x85 or LineSeparator
            or ParagraphSeparator;

    // the similarity counts code points, not UTF-16 units: an emoji is one character
    private static int[] CodePoints(string s) => s.EnumerateRunes().Select(r => r.Value).ToArray();

    /// <summary>
    /// The similarity of two sequences: twice the length of their matching blocks divided by the length of both. The
    /// blocks are the longest common one, then the longest ones to the left and to the right of it, and so on.
    /// <c>b</c> is fixed, <c>a</c> changes.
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

            // in a long b, an element on more than 1% of the places is "popular" and not looked up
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
