using System.Text;

namespace Aiflow.Hooks;

/// <summary>
/// Takes the heredocs out of a shell line: the <c>&lt;&lt;</c> operator with its delimiter word, and the body with its
/// terminator line. All else stays, the rest of the line of the operator too. <c>&lt;&lt;</c> counts only as an operator: not
/// in quotes, a comment or arithmetic. A heredoc without its terminator stays as it is: text that may be commands is
/// never dropped.
/// </summary>
internal static class Heredocs
{
    private sealed record Pending(int Start, int End, string Delimiter, bool StripTabs);

    public static string Strip(string line)
    {
        var drop = new List<(int Start, int End)>();
        var pending = new List<Pending>();
        // the open contexts: '"' a double quoted string, '(' a subshell, '$' a substitution, whose ) goes on in a word
        var open = new Stack<char>();
        var wordStart = 0; // the last position where a word can begin: a `#` there starts a comment
        var i = 0;
        while (i < line.Length)
        {
            var c = line[i];
            var quoted = open.Count > 0 && open.Peek() == '"';
            if (c == '\\')
            {
                i += 2;
            }
            else if (At(line, i, "$(("))
            {
                i = AfterArithmetic(line, i + 1);
            }
            else if (At(line, i, "$("))
            {
                open.Push('$');
                wordStart = i += 2;
            }
            else if (c == '"')
            {
                if (quoted)
                {
                    open.Pop();
                }
                else
                {
                    open.Push('"');
                }

                i++;
            }
            else if (quoted)
            {
                i++;
            }
            else if (At(line, i, "$'"))
            {
                for (i += 2; i < line.Length && line[i] != '\''; i += line[i] == '\\' ? 2 : 1)
                {
                }

                i++;
            }
            else if (c == '\'')
            {
                var close = line.IndexOf('\'', i + 1);
                i = close < 0 ? line.Length : close + 1;
            }
            else if (c == '#' && i == wordStart)
            {
                var end = line.IndexOf('\n', i);
                i = end < 0 ? line.Length : end;
            }
            else if (At(line, i, "(("))
            {
                wordStart = i = AfterArithmetic(line, i);
            }
            else if (c == '(')
            {
                open.Push(i > 0 && line[i - 1] is '<' or '>' ? '$' : '('); // <( … ) is a substitution too
                wordStart = ++i;
            }
            else if (c == ')')
            {
                var substitution = open.Count > 0 && open.Pop() == '$';
                i++;
                wordStart = substitution ? wordStart : i;
            }
            else if (At(line, i, "<<<"))
            {
                wordStart = i += 3; // a here-string
            }
            else if (At(line, i, "<<"))
            {
                var heredoc = Operator(line, i);
                if (heredoc is null)
                {
                    wordStart = i += 2;
                }
                else
                {
                    pending.Add(heredoc);
                    i = heredoc.End;
                }
            }
            else if (c == '\n' && pending.Count > 0)
            {
                wordStart = i = Bodies(line, i + 1, pending, drop);
                pending.Clear();
            }
            else
            {
                i++;
                wordStart = " \t\n;&|<>".Contains(c) ? i : wordStart;
            }
        }

        var output = new StringBuilder(line.Length);
        var from = 0;
        foreach (var (start, end) in drop.OrderBy(d => d.Start))
        {
            output.Append(line, from, start - from);
            from = end;
        }

        return output.Append(line, from, line.Length - from).ToString();
    }

    private static bool At(string line, int i, string text) => string.CompareOrdinal(line, i, text, 0, text.Length) == 0;

    // the position after the parentheses that open at i
    private static int AfterArithmetic(string line, int i)
    {
        var depth = 0;
        for (; i < line.Length; i++)
        {
            if (line[i] == '(')
            {
                depth++;
            }
            else if (line[i] == ')' && --depth == 0)
            {
                return i + 1;
            }
        }

        return i;
    }

    // `<<`, `-`, blanks and the delimiter word, quoted or not; null when there is no word
    private static Pending? Operator(string line, int start)
    {
        var i = start + 2;
        var stripTabs = i < line.Length && line[i] == '-';
        i += stripTabs ? 1 : 0;
        while (i < line.Length && line[i] is ' ' or '\t')
        {
            i++;
        }

        var word = new StringBuilder();
        while (i < line.Length && !" \t\r\n;&|<>()".Contains(line[i]))
        {
            if (line[i] is '\'' or '"')
            {
                var close = line.IndexOf(line[i], i + 1);
                if (close < 0)
                {
                    return null;
                }

                word.Append(line, i + 1, close - i - 1);
                i = close + 1;
                continue;
            }

            if (line[i] == '\\' && i + 1 < line.Length)
            {
                i++;
            }

            word.Append(line[i]);
            i++;
        }

        return word.Length == 0 ? null : new Pending(start, i, word.ToString(), stripTabs);
    }

    // the bodies of the heredocs of one line, in order; gives where the commands go on
    private static int Bodies(string line, int pos, List<Pending> pending, List<(int Start, int End)> drop)
    {
        foreach (var heredoc in pending)
        {
            var next = pos;
            var end = -1;
            while (next < line.Length && end < 0)
            {
                var newline = line.IndexOf('\n', next);
                var stop = newline < 0 ? line.Length : newline;
                var text = line[next..stop].TrimEnd('\r');
                if ((heredoc.StripTabs ? text.TrimStart('\t') : text) == heredoc.Delimiter)
                {
                    end = stop;
                }

                next = stop + 1;
            }

            if (end < 0)
            {
                break;
            }

            drop.Add((heredoc.Start, heredoc.End));
            drop.Add((pos, end));
            pos = next;
        }

        return Math.Min(pos, line.Length);
    }
}
