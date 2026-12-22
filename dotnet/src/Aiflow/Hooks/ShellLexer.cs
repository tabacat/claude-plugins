using System.Text;

namespace Aiflow.Hooks;

/// <summary>A line of the shell that the lexer cannot split: an unclosed quote or an escape at the end.</summary>
public sealed class ShellSyntaxError(string message) : Exception(message);

/// <summary>
/// Splits a shell line into tokens: words between white space, and runs of punctuation characters as their own tokens.
/// Quotes and escapes are those of a POSIX shell: the quotes are dropped, a backslash takes the next character as it
/// is, in double quotes only before a double quote or a backslash, in single quotes never. <c>#</c> is an ordinary
/// character. An unclosed quote or an escape at the end throws <see cref="ShellSyntaxError"/> ("No closing quotation",
/// "No escaped character").
/// </summary>
public static class ShellLexer
{
    /// <summary>The punctuation characters of the search guard.</summary>
    public const string AllPunctuation = "();<>|&";

    /// <summary>The punctuation characters of the write fence (<c>&gt;</c> and <c>&lt;</c> stay in words).</summary>
    public const string FencePunctuation = ";&|()";

    private const string Whitespace = " \t\r\n";
    private const string Quotes = "'\"";

    /// <summary>All tokens of <paramref name="text"/>.</summary>
    public static List<string> Split(string text, string punctuation)
    {
        var tokens = new List<string>();
        var pos = 0;
        var pushback = new Stack<char>();
        var state = ' ';
        var ended = false;

        // the state '\0' is past the end of the input
        char Next() => pushback.Count > 0 ? pushback.Pop() : text[pos++];

        while (!ended)
        {
            var token = new StringBuilder();
            var quoted = false;
            var escapedState = ' ';
            while (true)
            {
                var atEnd = pushback.Count == 0 && pos >= text.Length;
                var c = atEnd ? '\0' : Next();
                if (state == '\0')
                {
                    token.Clear();
                    break;
                }

                if (state == ' ')
                {
                    if (atEnd)
                    {
                        state = '\0';
                        break;
                    }

                    if (Whitespace.Contains(c))
                    {
                        if (token.Length > 0 || quoted)
                        {
                            break;
                        }

                        continue;
                    }

                    if (c == '\\')
                    {
                        escapedState = 'a';
                        state = c;
                    }
                    else if (punctuation.Contains(c))
                    {
                        token.Append(c);
                        state = 'c';
                    }
                    else if (Quotes.Contains(c))
                    {
                        state = c;
                    }
                    else
                    {
                        token.Append(c);
                        state = 'a';
                    }
                }
                else if (Quotes.Contains(state))
                {
                    quoted = true;
                    if (atEnd)
                    {
                        throw new ShellSyntaxError("No closing quotation");
                    }

                    if (c == state)
                    {
                        state = 'a';
                    }
                    else if (c == '\\' && state == '"')
                    {
                        escapedState = state;
                        state = c;
                    }
                    else
                    {
                        token.Append(c);
                    }
                }
                else if (state == '\\')
                {
                    if (atEnd)
                    {
                        throw new ShellSyntaxError("No escaped character");
                    }

                    // in quotes only the quote itself or the escape character may be escaped
                    if (Quotes.Contains(escapedState) && c != state && c != escapedState)
                    {
                        token.Append(state);
                    }

                    token.Append(c);
                    state = escapedState;
                }
                else
                {
                    // 'a' (a word) or 'c' (punctuation)
                    if (atEnd)
                    {
                        state = '\0';
                        break;
                    }

                    if (Whitespace.Contains(c))
                    {
                        state = ' ';
                        if (token.Length > 0 || quoted)
                        {
                            break;
                        }

                        continue;
                    }

                    if (state == 'c')
                    {
                        if (punctuation.Contains(c))
                        {
                            token.Append(c);
                        }
                        else
                        {
                            pushback.Push(c);
                            state = ' ';
                            break;
                        }
                    }
                    else if (Quotes.Contains(c))
                    {
                        state = c;
                    }
                    else if (c == '\\')
                    {
                        escapedState = 'a';
                        state = c;
                    }
                    else if (!punctuation.Contains(c))
                    {
                        token.Append(c);
                    }
                    else
                    {
                        pushback.Push(c);
                        state = ' ';
                        if (token.Length > 0 || quoted)
                        {
                            break;
                        }

                        continue;
                    }
                }
            }

            // an empty token that was not quoted is the end of the input
            if (token.Length == 0 && !quoted)
            {
                ended = true;
            }
            else
            {
                tokens.Add(token.ToString());
            }
        }

        return tokens;
    }
}
