using System.Text;

namespace Aiflow.Service.Search;

/// <summary>A word of a text: where it stands and its folded form (lower case, <c>ё</c> as <c>е</c>).</summary>
public readonly record struct SearchToken(int Start, int Length, string Norm);

/// <summary>
/// One thing to find: a word or a phrase. <paramref name="Shown"/>: as the user wrote it. <paramref name="Prefix"/>: other
/// endings of the last word match too.
/// </summary>
public sealed record SearchTerm(string Shown, IReadOnlyList<string> Words, bool Prefix)
{
    /// <summary>The query of FTS5: the words are only letters and digits, so nothing in it is query syntax.</summary>
    public string Match => $"\"{string.Join(' ', Words)}\"{(Prefix ? " *" : string.Empty)}";

    /// <summary>The term stands in <paramref name="tokens"/> at <paramref name="i"/>.</summary>
    public bool At(List<SearchToken> tokens, int i)
    {
        if (i + Words.Count > tokens.Count)
        {
            return false;
        }

        for (var k = 0; k < Words.Count; k++)
        {
            var word = tokens[i + k].Norm;
            if (Prefix && k == Words.Count - 1 ? !word.StartsWith(Words[k], StringComparison.Ordinal) : word != Words[k])
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// The words of the search: the index and the query fold and split a text here, the same way, so the engine sees only
/// words separated by spaces.
/// </summary>
public static class SearchText
{
    /// <summary>The usual length of a snippet.</summary>
    public const int SnippetLength = 200;

    /// <summary>The words of a text: runs of letters and digits.</summary>
    public static List<SearchToken> Tokens(string text)
    {
        var output = new List<SearchToken>();
        var i = 0;
        while (i < text.Length)
        {
            if (!char.IsLetterOrDigit(text[i]))
            {
                i++;
                continue;
            }

            var start = i;
            while (i < text.Length && char.IsLetterOrDigit(text[i]))
            {
                i++;
            }

            output.Add(new SearchToken(start, i - start, text[start..i].ToLowerInvariant().Replace('ё', 'е')));
        }

        return output;
    }

    /// <summary>What the index gets for a text.</summary>
    public static string Norm(string text) => string.Join(' ', Tokens(text).Select(t => t.Norm));

    /// <summary>
    /// The terms of a query: each word, and the text between double quotes (or « ») as one exact phrase. A word with a
    /// character inside (<c>csv-export</c>) is its parts in a row. A Cyrillic word of six letters or more loses the last
    /// two: other endings match. One-letter words are left out.
    /// </summary>
    public static List<SearchTerm> Terms(string query)
    {
        var output = new List<SearchTerm>();
        var i = 0;
        while (i < query.Length)
        {
            if (char.IsWhiteSpace(query[i]))
            {
                i++;
                continue;
            }

            var close = query[i] switch { '"' => '"', '“' => '”', '«' => '»', _ => '\0' };
            var end = close == '\0' ? -1 : query.IndexOf(close, i + 1);
            if (end > 0)
            {
                Add(output, query[(i + 1)..end], prefix: false);
                i = end + 1;
                continue;
            }

            var start = i++;
            while (i < query.Length && !char.IsWhiteSpace(query[i]) && query[i] is not ('"' or '“' or '«'))
            {
                i++;
            }

            Add(output, query[start..i], prefix: true);
        }

        return output;
    }

    /// <summary>A piece of <paramref name="text"/> around the first place with the most different terms, on one line.</summary>
    public static string Snippet(string text, IReadOnlyList<SearchTerm> terms)
    {
        var tokens = Tokens(text);
        var places = new List<(int Start, int Term)>();
        for (var i = 0; i < tokens.Count; i++)
        {
            for (var t = 0; t < terms.Count; t++)
            {
                if (terms[t].At(tokens, i))
                {
                    places.Add((tokens[i].Start, t));
                }
            }
        }

        var from = 0;
        var best = 0;
        for (var i = 0; i < places.Count; i++)
        {
            var here = places.Skip(i).TakeWhile(p => p.Start < places[i].Start + (SnippetLength * 3 / 4)).Select(p => p.Term).Distinct().Count();
            if (here > best)
            {
                best = here;
                from = places[i].Start;
            }

            if (best == terms.Count)
            {
                break;
            }
        }

        return Window(text, Math.Max(0, from - (SnippetLength / 4)), SnippetLength);
    }

    /// <summary>
    /// At most about <paramref name="length"/> characters of <paramref name="text"/> from <paramref name="from"/> on, with
    /// whole words and "…" where it is cut. <paramref name="lines"/>: the line breaks stay, else it is one line.
    /// </summary>
    public static string Window(string text, int from, int length, bool lines = false)
    {
        while (from > 0 && from < text.Length && !char.IsWhiteSpace(text[from - 1]) && length > 0)
        {
            from++;
            length--;
        }

        from = Math.Min(from, text.Length);
        var to = Math.Min(text.Length, from + length);
        if (to < text.Length)
        {
            var space = text.LastIndexOfAny([' ', '\n', '\t'], to - 1, Math.Min(30, to - from));
            to = space > from ? space : char.IsHighSurrogate(text[to - 1]) ? to - 1 : to;
        }

        var body = text[from..to].Trim();
        if (!lines)
        {
            body = OneLine(body);
        }

        return (from > 0 ? "…" : string.Empty) + body + (to < text.Length ? "…" : string.Empty);
    }

    /// <summary>The text on one line.</summary>
    public static string OneLine(string text)
    {
        var output = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (!char.IsWhiteSpace(c) && !char.IsControl(c))
            {
                output.Append(c);
            }
            else if (output.Length > 0 && output[^1] != ' ')
            {
                output.Append(' ');
            }
        }

        return output.ToString().TrimEnd();
    }

    private static void Add(List<SearchTerm> output, string text, bool prefix)
    {
        var words = Tokens(text).Select(t => t.Norm).ToList();
        if (!words.Exists(w => w.Length > 1))
        {
            return;
        }

        if (prefix && words[^1] is { Length: >= 6 } last && last.All(c => c is >= '\u0400' and <= '\u04ff'))
        {
            words[^1] = last[..^2];
        }

        if (!output.Exists(t => t.Prefix == prefix && t.Words.SequenceEqual(words)))
        {
            output.Add(new SearchTerm(text.Trim(), words, prefix));
        }
    }
}
