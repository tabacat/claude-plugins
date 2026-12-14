using System.Text;
using System.Text.RegularExpressions;

namespace Aiflow.Args;

/// <summary>
/// argparse's <c>HelpFormatter</c>: the usage line, the help of a parser and the wrapping of both. One difference:
/// a hidden sub-command (<c>help=SUPPRESS</c>) has no line in the help, where Python 3.12 prints
/// <c>==SUPPRESS==</c> (see <c>dotnet/BUGS.md</c>).
/// </summary>
internal static partial class HelpFormatter
{
    private const int IndentIncrement = 2;

    /// <summary><c>format_usage</c>: <c>usage: …\n</c>.</summary>
    public static string Usage(ArgParser parser, int width) => Finish(FormatUsage(parser, width));

    /// <summary><c>format_help</c>: usage, description, positional arguments and options.</summary>
    public static string Help(ArgParser parser, int width)
    {
        var output = new StringBuilder(FormatUsage(parser, width));
        if (parser.Description is { } description)
        {
            output.Append(Fill(description, Math.Max(width, 11), string.Empty)).Append("\n\n");
        }

        var positionals = parser.Actions.Where(a => a.OptionStrings.Count == 0).ToList();
        var optionals = parser.Actions.Where(a => a.OptionStrings.Count > 0).ToList();
        var maxLength = 0;
        foreach (var a in positionals.Concat(optionals).Where(a => !a.Hidden))
        {
            maxLength = Math.Max(maxLength, Invocation(a).Length + IndentIncrement);
            foreach (var sub in a.ChoiceActions)
            {
                maxLength = Math.Max(maxLength, Invocation(sub).Length + (2 * IndentIncrement));
            }
        }

        var layout = new Layout(width, Math.Min(24, Math.Max(width - 20, IndentIncrement * 2)), maxLength);
        foreach (var (title, actions) in new[] { ("positional arguments", positionals), ("options", optionals) })
        {
            var items = string.Concat(actions.Where(a => !a.Hidden).Select(a => FormatAction(a, IndentIncrement, layout)));
            if (items.Length > 0)
            {
                output.Append('\n').Append(title).Append(":\n").Append(items).Append('\n');
            }
        }

        return Finish(output.ToString());
    }

    /// <summary><c>textwrap.fill</c> of the text with its whitespace collapsed (<c>_fill_text</c>).</summary>
    public static string Fill(string text, int width, string indent) =>
        string.Join('\n', TextWrap.Wrap(Collapse(text), width - indent.Length).Select(l => indent + l));

    private sealed record Layout(int Width, int MaxHelpPosition, int ActionMaxLength);

    // HelpFormatter.format_help: no runs of blank lines, one line end at the end
    private static string Finish(string help)
    {
        if (help.Length == 0)
        {
            return help;
        }

        return LongBreak().Replace(help, "\n\n").Trim('\n') + "\n";
    }

    private static string Collapse(string text) => Whitespace().Replace(text, " ").Trim(' ');

    private static string FormatUsage(ArgParser parser, int width)
    {
        const string prefix = "usage: ";
        var prog = parser.Prog;
        var optionals = parser.Actions.Where(a => a.OptionStrings.Count > 0).ToList();
        var positionals = parser.Actions.Where(a => a.OptionStrings.Count == 0).ToList();
        var actionUsage = ActionsUsage([.. optionals, .. positionals]);
        var usage = string.Join(' ', new[] { prog, actionUsage }.Where(s => s.Length > 0));
        var textWidth = width;
        if (prefix.Length + usage.Length > textWidth)
        {
            var optParts = UsagePart().Matches(ActionsUsage(optionals)).Select(m => m.Value).ToList();
            var posParts = UsagePart().Matches(ActionsUsage(positionals)).Select(m => m.Value).ToList();

            List<string> Lines(List<string> parts, string indent, string? linePrefix = null)
            {
                var lines = new List<string>();
                var line = new List<string>();
                var lineLength = (linePrefix?.Length ?? indent.Length) - 1;
                foreach (var part in parts)
                {
                    if (lineLength + 1 + part.Length > textWidth && line.Count > 0)
                    {
                        lines.Add(indent + string.Join(' ', line));
                        line = [];
                        lineLength = indent.Length - 1;
                    }

                    line.Add(part);
                    lineLength += part.Length + 1;
                }

                if (line.Count > 0)
                {
                    lines.Add(indent + string.Join(' ', line));
                }

                if (linePrefix is not null)
                {
                    lines[0] = lines[0][indent.Length..];
                }

                return lines;
            }

            List<string> result;
            if (prefix.Length + prog.Length <= 0.75 * textWidth)
            {
                var indent = new string(' ', prefix.Length + prog.Length + 1);
                if (optParts.Count > 0)
                {
                    result = Lines([prog, .. optParts], indent, prefix);
                    result.AddRange(Lines(posParts, indent));
                }
                else if (posParts.Count > 0)
                {
                    result = Lines([prog, .. posParts], indent, prefix);
                }
                else
                {
                    result = [prog];
                }
            }
            else
            {
                var indent = new string(' ', prefix.Length);
                result = Lines([.. optParts, .. posParts], indent);
                if (result.Count > 1)
                {
                    result = [.. Lines(optParts, indent), .. Lines(posParts, indent)];
                }

                result.Insert(0, prog);
            }

            usage = string.Join('\n', result);
        }

        return prefix + usage + "\n\n";
    }

    // _format_actions_usage (aiflow has no mutually exclusive groups)
    private static string ActionsUsage(List<ArgAction> actions)
    {
        var parts = new List<string>();
        foreach (var a in actions.Where(a => !a.Hidden))
        {
            if (a.OptionStrings.Count == 0)
            {
                parts.Add(FormatArgs(a, a.Dest));
                continue;
            }

            var part = a.Nargs == Nargs.Zero
                ? a.OptionStrings[0]
                : $"{a.OptionStrings[0]} {FormatArgs(a, a.Dest.ToUpperInvariant())}";
            parts.Add(a.Required ? part : $"[{part}]");
        }

        var text = string.Join(' ', parts);
        text = OpenSpace().Replace(text, "$1");
        text = SpaceClose().Replace(text, "$1");
        text = EmptyBrackets().Replace(text, string.Empty);
        return text.Trim();
    }

    private static string FormatAction(ArgAction action, int indent, Layout layout)
    {
        var helpPosition = Math.Min(layout.ActionMaxLength + 2, layout.MaxHelpPosition);
        var helpWidth = Math.Max(layout.Width - helpPosition, 11);
        var actionWidth = helpPosition - indent - 2;
        var header = Invocation(action);
        var pad = new string(' ', indent);
        var output = new StringBuilder();
        var indentFirst = 0;
        if (string.IsNullOrEmpty(action.Help))
        {
            output.Append(pad).Append(header).Append('\n');
        }
        else if (header.Length <= actionWidth)
        {
            output.Append(pad).Append(header.PadRight(actionWidth)).Append("  ");
        }
        else
        {
            output.Append(pad).Append(header).Append('\n');
            indentFirst = helpPosition;
        }

        if (!string.IsNullOrEmpty(action.Help) && action.Help.Trim().Length > 0)
        {
            var lines = TextWrap.Wrap(Collapse(action.Help), helpWidth);
            output.Append(' ', indentFirst).Append(lines[0]).Append('\n');
            foreach (var line in lines.Skip(1))
            {
                output.Append(' ', helpPosition).Append(line).Append('\n');
            }
        }
        else if (output[^1] != '\n')
        {
            output.Append('\n');
        }

        foreach (var sub in action.ChoiceActions.Where(s => !s.Hidden))
        {
            output.Append(FormatAction(sub, indent + IndentIncrement, layout));
        }

        return output.ToString();
    }

    // _format_action_invocation
    private static string Invocation(ArgAction a)
    {
        if (a.OptionStrings.Count == 0)
        {
            return Metavar(a, a.Dest);
        }

        if (a.Nargs == Nargs.Zero)
        {
            return string.Join(", ", a.OptionStrings);
        }

        var args = FormatArgs(a, a.Dest.ToUpperInvariant());
        return string.Join(", ", a.OptionStrings.Select(s => $"{s} {args}"));
    }

    private static string Metavar(ArgAction a, string fallback) =>
        a.Metavar ?? (a.Choices is { } c ? "{" + string.Join(',', c) + "}" : fallback);

    // _format_args
    private static string FormatArgs(ArgAction a, string fallback)
    {
        var m = Metavar(a, fallback);
        return a.Nargs switch
        {
            Nargs.One => m,
            Nargs.Optional => $"[{m}]",
            Nargs.ZeroOrMore => $"[{m} ...]",
            Nargs.OneOrMore => $"{m} [{m} ...]",
            Nargs.Parser => $"{m} ...",
            _ => string.Empty,
        };
    }

    [GeneratedRegex(@"\n\n\n+")]
    private static partial Regex LongBreak();

    [GeneratedRegex(@"[\t\n\x0b\x0c\r ]+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\(.*?\)+(?=\s|$)|\[.*?\]+(?=\s|$)|\S+")]
    private static partial Regex UsagePart();

    [GeneratedRegex(@"([\[(]) ")]
    private static partial Regex OpenSpace();

    [GeneratedRegex(@" ([\])])")]
    private static partial Regex SpaceClose();

    [GeneratedRegex(@"[\[(] *[\])]")]
    private static partial Regex EmptyBrackets();
}
