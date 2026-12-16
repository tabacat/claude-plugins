using System.Text;
using System.Text.RegularExpressions;

namespace Aiflow.Args;

/// <summary>
/// The help and the usage line of a parser. The layout is not argparse's: <c>Usage:</c>, then the headings
/// <c>Arguments:</c>, the commands (grouped, or <c>Commands:</c>) and <c>Options:</c>, with the descriptions aligned.
/// A hidden argument or sub-command (<see cref="ArgParser.Suppress"/>) has no line. The texts are English whatever
/// the interface language is.
/// </summary>
internal static partial class HelpFormatter
{
    private const int IndentIncrement = 2;

    // a choices list longer than this is shown as the upper-case name of the argument, and in full in its description
    private const int LongChoices = 40;

    private const string UsagePrefix = "Usage: ";

    /// <summary>The usage line (the first line of the help), ended with a line end: what a usage error prints.</summary>
    public static string Usage(ArgParser parser, int width) => Finish(UsageText(parser, width) + "\n");

    /// <summary>The help: usage, description, arguments, commands and options.</summary>
    public static string Help(ArgParser parser, int width)
    {
        var commands = parser.Actions.FirstOrDefault(a => a.Kind == ArgKind.Parsers);
        var listed = commands?.ChoiceActions.Where(c => !c.Hidden).ToList() ?? [];
        var grouped = commands is { GroupOrder.Count: > 0 };
        var positionals = parser.Actions.Where(a => a.OptionStrings.Count == 0 && a.Kind != ArgKind.Parsers && !a.Hidden).ToList();
        var optionals = parser.Actions.Where(a => a.OptionStrings.Count > 0 && !a.Hidden).ToList();

        var output = new StringBuilder();
        var description = parser.Description is { } text ? Fill(text, Math.Max(width, 11), string.Empty) : null;
        if (grouped && description is not null)
        {
            // the root: what the program is first, then how to call it
            output.Append(description).Append("\n\n");
        }

        output.Append(UsageText(parser, width)).Append('\n');
        if (grouped)
        {
            output.Append(' ', UsagePrefix.Length).Append(parser.Prog).Append(" <command> -h      help of one command\n");
        }

        output.Append('\n');
        if (!grouped && description is not null)
        {
            output.Append(description).Append("\n\n");
        }

        var maxLength = positionals.Concat(optionals).Concat(listed).Select(a => Invocation(a).Length + IndentIncrement).DefaultIfEmpty(0).Max();
        var layout = new Layout(width, Math.Min(24, Math.Max(width - 20, IndentIncrement * 2)), maxLength);

        void Section(string title, IEnumerable<ArgAction> actions)
        {
            var items = string.Concat(actions.Select(a => FormatAction(a, IndentIncrement, layout)));
            if (items.Length > 0)
            {
                output.Append(title).Append(":\n").Append(items).Append('\n');
            }
        }

        Section("Arguments", positionals);
        if (grouped)
        {
            foreach (var group in commands!.GroupOrder)
            {
                Section(group, listed.Where(c => c.Group == group));
            }
        }
        else
        {
            Section("Commands", listed);
        }

        Section("Options", optionals);
        return Finish(output.ToString());
    }

    /// <summary>The text with its whitespace collapsed and wrapped to <paramref name="width"/>.</summary>
    public static string Fill(string text, int width, string indent) =>
        string.Join('\n', TextWrap.Wrap(Collapse(text), width - indent.Length).Select(l => indent + l));

    private sealed record Layout(int Width, int MaxHelpPosition, int ActionMaxLength);

    // no runs of blank lines, one line end at the end
    private static string Finish(string help)
    {
        if (help.Length == 0)
        {
            return help;
        }

        return LongBreak().Replace(help, "\n\n").Trim('\n') + "\n";
    }

    private static string Collapse(string text) => Whitespace().Replace(text, " ").Trim(' ');

    // "Usage: aiflow report <id> --role {planner,worker} --status STATUS [options]": the positional arguments, the
    // required options, then [options]; wrapped between the parts
    private static string UsageText(ArgParser parser, int width)
    {
        var parts = new List<string> { parser.Prog };
        foreach (var a in parser.Actions.Where(a => a.OptionStrings.Count == 0 && !a.Hidden))
        {
            parts.Add(a.Kind == ArgKind.Parsers ? "<command>" : PositionalUsage(a));
        }

        foreach (var a in parser.Actions.Where(a => a.OptionStrings.Count > 0 && a.Required && !a.Hidden))
        {
            parts.Add(a.Nargs == Nargs.Zero ? a.OptionStrings[0] : $"{a.OptionStrings[0]} {FormatArgs(a, a.Dest.ToUpperInvariant())}");
        }

        parts.Add("[options]");
        var indent = new string(' ', UsagePrefix.Length);
        var lines = new List<string>();
        var line = UsagePrefix + parts[0];
        foreach (var part in parts.Skip(1))
        {
            if (line.Length + 1 + part.Length > width)
            {
                lines.Add(line);
                line = indent + part;
            }
            else
            {
                line += " " + part;
            }
        }

        lines.Add(line);
        return string.Join('\n', lines);
    }

    private static string PositionalUsage(ArgAction a)
    {
        var m = Metavar(a, a.Dest);
        return a.Nargs switch
        {
            Nargs.Optional => $"[{m}]",
            Nargs.ZeroOrMore => $"[{m}...]",
            Nargs.OneOrMore => $"<{m}>...",
            _ => $"<{m}>",
        };
    }

    // the description of an argument; a long choices list goes here in full
    private static string? HelpOf(ArgAction a)
    {
        if (a.Choices is { } choices && a.Metavar is null && a.Kind != ArgKind.Parsers && ChoicesText(choices).Length > LongChoices)
        {
            var list = "one of: " + string.Join(", ", choices);
            return string.IsNullOrEmpty(a.Help) ? list : $"{a.Help} ({list})";
        }

        return a.Help;
    }

    private static string ChoicesText(IReadOnlyList<string> choices) => "{" + string.Join(',', choices) + "}";

    private static string FormatAction(ArgAction action, int indent, Layout layout)
    {
        var helpPosition = Math.Min(layout.ActionMaxLength + 2, layout.MaxHelpPosition);
        var helpWidth = Math.Max(layout.Width - helpPosition, 11);
        var actionWidth = helpPosition - indent - 2;
        var header = Invocation(action);
        var help = HelpOf(action);
        var pad = new string(' ', indent);
        var output = new StringBuilder();
        var indentFirst = 0;
        if (string.IsNullOrEmpty(help))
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

        if (!string.IsNullOrEmpty(help) && help.Trim().Length > 0)
        {
            var lines = TextWrap.Wrap(Collapse(help), helpWidth);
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

        return output.ToString();
    }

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

    private static string Metavar(ArgAction a, string fallback)
    {
        if (a.Metavar is not null)
        {
            return a.Metavar;
        }

        return a.Choices is { } c && ChoicesText(c) is var text && text.Length <= LongChoices ? text : fallback;
    }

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
}
