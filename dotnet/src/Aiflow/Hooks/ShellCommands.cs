namespace Aiflow.Hooks;

/// <summary>
/// The division of a shell line into commands, the same for the search guard and the write fence. In two steps: the
/// search guard works on the tokens between them.
/// </summary>
internal static class ShellCommands
{
    /// <summary>
    /// The tokens of a line: heredoc bodies dropped (they are data), newlines as <c>;</c>; empty when the line cannot be
    /// parsed.
    /// </summary>
    public static List<string> Tokens(string line, string punctuation)
    {
        var text = Heredocs.Strip(line).Replace("\n", " ; ", StringComparison.Ordinal);
        try
        {
            return ShellLexer.Split(text, punctuation);
        }
        catch (ShellSyntaxError)
        {
            return [];
        }
    }

    /// <summary>
    /// The parts of the tokens between the operators: the operator before each part (empty for the first) and its words.
    /// A part without words is kept: the callers need its operator.
    /// </summary>
    public static List<(string Operator, List<string> Words)> Parts(IEnumerable<string> tokens)
    {
        var parts = new List<(string, List<string>)>();
        var before = string.Empty;
        var words = new List<string>();
        foreach (var token in tokens)
        {
            if (IsOperator(token))
            {
                parts.Add((before, words));
                before = token;
                words = [];
            }
            else
            {
                words.Add(token);
            }
        }

        parts.Add((before, words));
        return parts;
    }

    // the lexer joins a run of punctuation into one token: `);` and `&&(` separate commands too
    private static bool IsOperator(string token) => token.Length > 0 && token.All(c => ";&|()".Contains(c));
}
