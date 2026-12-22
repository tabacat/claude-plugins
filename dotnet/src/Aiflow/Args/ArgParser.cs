using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Aiflow.Args;

/// <summary>
/// The parser ended the command: help or the version (exit 0, text on stdout) or a usage error (exit 2, the usage
/// and <c>prog: error: …</c> on stderr), as argparse exits with <c>SystemExit</c>.
/// </summary>
public sealed class ArgExit(int code, string stdout, string stderr) : Exception(stderr.Length > 0 ? stderr : stdout)
{
    public int Code { get; } = code;

    public string Stdout { get; } = stdout;

    public string Stderr { get; } = stderr;
}

/// <summary>The parsed values by <c>dest</c> (argparse's <c>Namespace</c>).</summary>
public sealed class ParsedArgs
{
    internal Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);

    /// <summary>The value of <paramref name="dest"/>: null, a string, a bool, a long, a double or a list of strings.</summary>
    public object? this[string dest]
    {
        get => Values.GetValueOrDefault(dest);
        set => Values[dest] = value;
    }

    public string? Str(string dest) => this[dest] as string;

    public bool Flag(string dest) => this[dest] is true;

    public long? Int(string dest) => this[dest] as long?;

    public double? Float(string dest) => this[dest] as double?;

    public IReadOnlyList<string> List(string dest) => this[dest] as IReadOnlyList<string> ?? [];
}

/// <summary>An error of one argument (<c>argparse.ArgumentError</c>).</summary>
internal sealed class ArgumentError(ArgAction? action, string message) : Exception(message)
{
    /// <summary><c>str(err)</c>: <c>argument NAME: message</c>, or the message alone.</summary>
    public string Text => ArgParser.ActionName(action) is { } name ? $"argument {name}: {Message}" : Message;
}

/// <summary>
/// A command-line parser that behaves as Python's <c>argparse.ArgumentParser</c> (3.12) for the features aiflow uses:
/// positional and optional arguments, <c>nargs</c> <c>?</c>, <c>*</c>, <c>+</c>, flags, <c>choices</c>, <c>int</c>
/// and <c>float</c> types, required options, abbreviations of long options, sub-commands, help and version. The
/// texts of usage, help and errors are argparse's (<see cref="HelpFormatter"/>).
/// </summary>
public sealed partial class ArgParser
{
    /// <summary><c>argparse.SUPPRESS</c>: as help, it hides an argument or a sub-command.</summary>
    public const string Suppress = "==SUPPRESS==";

    private const string UnrecognizedKey = "_UNRECOGNIZED_ARGS_ATTR";

    private readonly List<ArgAction> _actions = [];
    private readonly List<KeyValuePair<string, ArgAction>> _optionStrings = [];
    private readonly Dictionary<string, ArgAction> _optionMap = new(StringComparer.Ordinal);

    public ArgParser(string prog, string? description = null)
    {
        Prog = prog;
        Description = description;
        AddAction(new ArgAction(["-h", "--help"], Suppress, ArgKind.Help, Nargs.Zero) { Help = "show this help message and exit" });
    }

    public string Prog { get; }

    public string? Description { get; }

    internal IReadOnlyList<ArgAction> Actions => _actions;

    /// <summary>
    /// <c>add_argument</c>: <paramref name="name"/> is a positional name, or an option string (<c>--name</c>).
    /// <paramref name="noneDefault"/> gives a flag the default <c>None</c> instead of its bool.
    /// </summary>
    public ArgAction Add(string name, string? help = null, ArgKind kind = ArgKind.Store, Nargs? nargs = null,
        bool required = false, IReadOnlyList<string>? choices = null, ArgType type = ArgType.String, object? @default = null,
        string? dest = null, string? metavar = null, bool noneDefault = false, string? version = null)
    {
        var option = name.StartsWith('-');
        dest ??= option ? name.TrimStart('-').Replace('-', '_') : name;
        var count = nargs ?? (kind is ArgKind.Store or ArgKind.Append ? Nargs.One : Nargs.Zero);
        var def = kind switch
        {
            ArgKind.StoreTrue => noneDefault ? null : false,
            ArgKind.StoreFalse => noneDefault ? null : true,
            _ => @default,
        };
        return AddAction(new ArgAction(option ? [name] : [], kind is ArgKind.Version ? Suppress : dest, kind, count)
        {
            Help = help,
            // _get_positional_kwargs: a positional is required unless it may be empty
            Required = required || (!option && count is not (Nargs.Optional or Nargs.ZeroOrMore)),
            Choices = choices,
            Type = type,
            Default = def,
            Metavar = metavar,
            Version = version,
        });
    }

    /// <summary><c>add_subparsers(dest=…, required=…)</c>: the argument of the sub-commands.</summary>
    public ArgAction AddSubparsers(string dest, bool required, IEnumerable<string>? groups = null) =>
        AddAction(new ArgAction([], dest, ArgKind.Parsers, Nargs.Parser) { Required = required, Choices = [], GroupOrder = [.. groups ?? []] });

    /// <summary>
    /// <c>add_parser</c>: a sub-command of <paramref name="subparsers"/>, with the program name <c>"prog name"</c>.
    /// <paramref name="help"/> null: not listed in the help; <see cref="Suppress"/>: hidden. A listed sub-command of
    /// subparsers that were given groups names its <paramref name="group"/>.
    /// </summary>
    public ArgParser AddParser(ArgAction subparsers, string name, string? help = null, string? group = null)
    {
        var parser = new ArgParser($"{Prog} {name}", help is null or Suppress ? null : help);
        subparsers.Parsers.Add(new(name, parser));
        subparsers.Choices = [.. subparsers.Parsers.Select(p => p.Key)];
        if (help is not null)
        {
            if (help != Suppress && subparsers.GroupOrder.Count > 0 && (group is null || !subparsers.GroupOrder.Contains(group)))
            {
                throw new InvalidOperationException($"The command {name} is in the group {group ?? "(none)"}, which is not declared");
            }

            subparsers.ChoiceActions.Add(new ArgAction([], name, ArgKind.Store, Nargs.Zero) { Help = help, Metavar = name, Group = group });
        }

        return parser;
    }

    /// <summary>
    /// <c>parse_args</c>: the values, or <see cref="ArgExit"/> for help, the version or a usage error.
    /// <paramref name="width"/> is the width of the help (<c>COLUMNS - 2</c>).
    /// </summary>
    public ParsedArgs Parse(IReadOnlyList<string> args, int width)
    {
        var ns = new ParsedArgs();
        var extras = ParseKnown(args, ns, width);
        if (extras.Count > 0)
        {
            throw Error("unrecognized arguments: " + string.Join(' ', extras), width);
        }

        return ns;
    }

    /// <summary><c>error</c>: the usage and <c>prog: error: message</c> on stderr, exit 2.</summary>
    public ArgExit Error(string message, int width) =>
        new(2, string.Empty, HelpFormatter.Usage(this, width) + $"{Prog}: error: {message}\n");

    /// <summary><c>format_help</c>.</summary>
    public string FormatHelp(int width) => HelpFormatter.Help(this, width);

    /// <summary><c>_get_action_name</c>.</summary>
    internal static string? ActionName(ArgAction? a)
    {
        if (a is null)
        {
            return null;
        }

        if (a.OptionStrings.Count > 0)
        {
            return string.Join('/', a.OptionStrings);
        }

        if (a.Metavar is not null and not Suppress)
        {
            return a.Metavar;
        }

        if (a.Dest != Suppress)
        {
            return a.Dest;
        }

        return a.Choices is { Count: > 0 } c ? "{" + string.Join(',', c) + "}" : null;
    }

    /// <summary>Python's <c>repr</c> of a string.</summary>
    internal static string Repr(string s)
    {
        var quote = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
        var output = new StringBuilder().Append(quote);
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\':
                    output.Append(@"\\");
                    break;
                case '\n':
                    output.Append(@"\n");
                    break;
                case '\r':
                    output.Append(@"\r");
                    break;
                case '\t':
                    output.Append(@"\t");
                    break;
                default:
                    if (c == quote)
                    {
                        output.Append('\\').Append(c);
                    }
                    else if (c < ' ' || c == '\x7f')
                    {
                        output.Append(CultureInfo.InvariantCulture, $"\\x{(int)c:x2}");
                    }
                    else
                    {
                        output.Append(c);
                    }

                    break;
            }
        }

        return output.Append(quote).ToString();
    }

    private ArgAction AddAction(ArgAction action)
    {
        _actions.Add(action);
        foreach (var s in action.OptionStrings)
        {
            _optionStrings.Add(new(s, action));
            _optionMap[s] = action;
        }

        return action;
    }

    // parse_known_args: the defaults, the parse, the unrecognized strings of the sub-commands
    private List<string> ParseKnown(IReadOnlyList<string> args, ParsedArgs ns, int width)
    {
        foreach (var a in _actions)
        {
            if (a.Dest != Suppress && !ns.Values.ContainsKey(a.Dest))
            {
                ns.Values[a.Dest] = a.Default;
            }
        }

        List<string> extras;
        try
        {
            extras = new ParseRun(this, [.. args], ns, width).Run();
        }
        catch (ArgumentError e)
        {
            throw Error(e.Text, width);
        }

        if (ns.Values.Remove(UnrecognizedKey, out var more) && more is List<string> list)
        {
            extras.AddRange(list);
        }

        return extras;
    }

    private sealed record OptionTuple(ArgAction? Action, string OptionString, string? Sep, string? ExplicitArg);

    /// <summary>One run of <c>_parse_known_args</c>.</summary>
    private sealed class ParseRun(ArgParser parser, List<string> args, ParsedArgs ns, int width)
    {
        private readonly Dictionary<int, List<OptionTuple>> _optionIndices = [];
        private readonly HashSet<ArgAction> _seen = [];
        private readonly List<string> _extras = [];
        private readonly List<ArgAction> _positionals = [.. parser._actions.Where(a => a.OptionStrings.Count == 0)];
        private string _pattern = string.Empty;

        public List<string> Run()
        {
            var pattern = new StringBuilder();
            for (var i = 0; i < args.Count; i++)
            {
                if (args[i] == "--")
                {
                    pattern.Append('-').Append('A', args.Count - i - 1);
                    break;
                }

                var tuples = parser.ParseOptional(args[i]);
                if (tuples is null)
                {
                    pattern.Append('A');
                }
                else
                {
                    _optionIndices[i] = tuples;
                    pattern.Append('O');
                }
            }

            _pattern = pattern.ToString();
            var start = 0;
            var maxOption = _optionIndices.Count > 0 ? _optionIndices.Keys.Max() : -1;
            while (start <= maxOption)
            {
                var next = _optionIndices.Keys.Where(k => k >= start).Min();
                if (start != next)
                {
                    var end = ConsumePositionals(start);
                    if (end > start)
                    {
                        start = end;
                        continue;
                    }

                    start = end;
                }

                if (!_optionIndices.ContainsKey(start))
                {
                    _extras.AddRange(args[start..next]);
                    start = next;
                }

                start = ConsumeOptional(start);
            }

            var stop = ConsumePositionals(start);
            _extras.AddRange(args[stop..]);
            var required = parser._actions.Where(a => !_seen.Contains(a) && a.Required).Select(a => ActionName(a)!).ToList();
            if (required.Count > 0)
            {
                throw new ArgumentError(null, "the following arguments are required: " + string.Join(", ", required));
            }

            return _extras;
        }

        private int ConsumeOptional(int start)
        {
            var tuples = _optionIndices[start];
            if (tuples.Count > 1)
            {
                throw new ArgumentError(null,
                    $"ambiguous option: {args[start]} could match {string.Join(", ", tuples.Select(t => t.OptionString))}");
            }

            var (action, optionString, sep, explicitArg) = tuples[0];
            var taken = new List<(ArgAction Action, List<string> Args, string OptionString)>();
            int stop;
            while (true)
            {
                if (action is null)
                {
                    _extras.Add(args[start]);
                    return start + 1;
                }

                if (explicitArg is not null)
                {
                    var count = MatchArgument(action, "A");
                    if (count == 0 && optionString[1] != '-' && explicitArg.Length > 0)
                    {
                        if (!string.IsNullOrEmpty(sep) || explicitArg[0] == '-')
                        {
                            throw new ArgumentError(action, $"ignored explicit argument {Repr(explicitArg)}");
                        }

                        taken.Add((action, [], optionString));
                        var prefix = optionString[0];
                        optionString = $"{prefix}{explicitArg[0]}";
                        if (parser._optionMap.TryGetValue(optionString, out var nextAction))
                        {
                            action = nextAction;
                            explicitArg = explicitArg[1..];
                            if (explicitArg.Length == 0)
                            {
                                sep = explicitArg = null;
                            }
                            else if (explicitArg[0] == '=')
                            {
                                sep = "=";
                                explicitArg = explicitArg[1..];
                            }
                            else
                            {
                                sep = string.Empty;
                            }
                        }
                        else
                        {
                            _extras.Add(prefix + explicitArg);
                            stop = start + 1;
                            break;
                        }
                    }
                    else if (count == 1)
                    {
                        stop = start + 1;
                        taken.Add((action, [explicitArg], optionString));
                        break;
                    }
                    else
                    {
                        throw new ArgumentError(action, $"ignored explicit argument {Repr(explicitArg)}");
                    }
                }
                else
                {
                    var from = start + 1;
                    var count = MatchArgument(action, _pattern[from..]);
                    stop = from + count;
                    taken.Add((action, args[from..stop], optionString));
                    break;
                }
            }

            foreach (var (a, strings, _) in taken)
            {
                TakeAction(a, strings);
            }

            return stop;
        }

        private int ConsumePositionals(int start)
        {
            var counts = MatchPartial(_positionals, _pattern[start..]);
            for (var j = 0; j < counts.Count; j++)
            {
                var action = _positionals[j];
                var strings = args.GetRange(start, counts[j]);
                if (action.Nargs == Nargs.Parser)
                {
                    if (_pattern[start] == '-')
                    {
                        strings.Remove("--");
                    }
                }
                else if (_pattern.IndexOf('-', start, counts[j]) >= 0)
                {
                    strings.Remove("--");
                }

                start += counts[j];
                TakeAction(action, strings);
            }

            _positionals.RemoveRange(0, counts.Count);
            return start;
        }

        private void TakeAction(ArgAction action, List<string> strings)
        {
            _seen.Add(action);
            var value = parser.GetValues(action, strings);
            switch (action.Kind)
            {
                case ArgKind.Store:
                    ns.Values[action.Dest] = value;
                    break;
                case ArgKind.StoreTrue:
                    ns.Values[action.Dest] = true;
                    break;
                case ArgKind.StoreFalse:
                    ns.Values[action.Dest] = false;
                    break;
                case ArgKind.Append:
                    // a new list each time, as argparse copies the default
                    ns.Values[action.Dest] = new List<string>(ns.Values.GetValueOrDefault(action.Dest) as List<string> ?? []) { (string)value! };
                    break;
                case ArgKind.Help:
                    throw new ArgExit(0, parser.FormatHelp(width), string.Empty);
                case ArgKind.Version:
                    throw new ArgExit(0, HelpFormatter.Fill(action.Version ?? string.Empty, width, string.Empty) + "\n", string.Empty);
                case ArgKind.Parsers:
                    var values = (List<string>)value!;
                    ns.Values[action.Dest] = values[0];
                    var sub = action.Parsers.First(p => p.Key == values[0]).Value;
                    var subNs = new ParsedArgs();
                    var subExtras = sub.ParseKnown(values[1..], subNs, width);
                    foreach (var (key, v) in subNs.Values)
                    {
                        ns.Values[key] = v;
                    }

                    if (subExtras.Count > 0)
                    {
                        if (ns.Values.GetValueOrDefault(UnrecognizedKey) is not List<string> list)
                        {
                            ns.Values[UnrecognizedKey] = list = [];
                        }

                        list.AddRange(subExtras);
                    }

                    break;
            }
        }
    }

    // _parse_optional: the option tuples of a string, or null for a positional string
    private List<OptionTuple>? ParseOptional(string arg)
    {
        if (arg.Length == 0 || arg[0] != '-')
        {
            return null;
        }

        if (_optionMap.TryGetValue(arg, out var exact))
        {
            return [new(exact, arg, null, null)];
        }

        if (arg.Length == 1)
        {
            return null;
        }

        var eq = arg.IndexOf('=');
        if (eq >= 0 && _optionMap.TryGetValue(arg[..eq], out var withArg))
        {
            return [new(withArg, arg[..eq], "=", arg[(eq + 1)..])];
        }

        var tuples = OptionTuples(arg);
        if (tuples.Count > 0)
        {
            return tuples;
        }

        if (NegativeNumber().IsMatch(arg) || arg.Contains(' '))
        {
            return null;
        }

        return [new(null, arg, null, null)];
    }

    // _get_option_tuples: the abbreviations a string can be
    private List<OptionTuple> OptionTuples(string arg)
    {
        var result = new List<OptionTuple>();
        var eq = arg.IndexOf('=');
        var prefix = eq >= 0 ? arg[..eq] : arg;
        string? sep = eq >= 0 ? "=" : null;
        var explicitArg = eq >= 0 ? arg[(eq + 1)..] : null;
        if (arg[1] == '-')
        {
            foreach (var (s, a) in _optionStrings)
            {
                if (s.StartsWith(prefix, StringComparison.Ordinal))
                {
                    result.Add(new(a, s, sep, explicitArg));
                }
            }
        }
        else
        {
            var shortPrefix = arg[..2];
            foreach (var (s, a) in _optionStrings)
            {
                if (s == shortPrefix)
                {
                    result.Add(new(a, s, string.Empty, arg[2..]));
                }
                else if (s.StartsWith(prefix, StringComparison.Ordinal))
                {
                    result.Add(new(a, s, sep, explicitArg));
                }
            }
        }

        return result;
    }

    private static int MatchArgument(ArgAction action, string pattern)
    {
        var match = Regex.Match(pattern, "^" + NargsPattern(action));
        if (!match.Success)
        {
            throw new ArgumentError(action, action.Nargs switch
            {
                Nargs.Optional => "expected at most one argument",
                Nargs.OneOrMore => "expected at least one argument",
                _ => "expected one argument",
            });
        }

        return match.Groups[1].Length;
    }

    private static List<int> MatchPartial(List<ArgAction> actions, string pattern)
    {
        for (var i = actions.Count; i > 0; i--)
        {
            var match = Regex.Match(pattern, "^" + string.Concat(actions.Take(i).Select(NargsPattern)));
            if (!match.Success)
            {
                continue;
            }

            var result = match.Groups.Values.Skip(1).Select(g => g.Length).ToList();
            if (match.Length < pattern.Length && pattern[match.Length] == 'O')
            {
                while (result.Count > 0 && result[^1] == 0)
                {
                    result.RemoveAt(result.Count - 1);
                }
            }

            return result;
        }

        return [];
    }

    private static string NargsPattern(ArgAction action)
    {
        var option = action.OptionStrings.Count > 0;
        return action.Nargs switch
        {
            Nargs.One => option ? "([A])" : "(-*A-*)",
            Nargs.Optional => option ? "(A?)" : "(-*A?-*)",
            Nargs.ZeroOrMore => option ? "(A*)" : "(-*[A-]*)",
            Nargs.OneOrMore => option ? "(A+)" : "(-*A[A-]*)",
            Nargs.Parser => option ? "(A[AO]*)" : "(-*A[-AO]*)",
            _ => option ? "([AO]{0})" : "((?:-*A){0}-*)",
        };
    }

    // _get_values: the strings of an argument as its value
    private object? GetValues(ArgAction action, List<string> strings)
    {
        if (strings.Count == 0 && action.Nargs == Nargs.Optional)
        {
            var value = action.OptionStrings.Count > 0 ? null : action.Default;
            if (value is string s)
            {
                value = Convert(action, s);
                Check(action, value);
            }

            return value;
        }

        if (strings.Count == 0 && action.Nargs == Nargs.ZeroOrMore && action.OptionStrings.Count == 0)
        {
            return action.Default ?? new List<string>();
        }

        if (strings.Count == 1 && action.Nargs is Nargs.One or Nargs.Optional)
        {
            var value = Convert(action, strings[0]);
            Check(action, value);
            return value;
        }

        var list = strings.Select(s => (string)Convert(action, s)).ToList();
        if (action.Nargs == Nargs.Parser)
        {
            if (action.Choices is { } known && !known.Contains(list[0]))
            {
                throw new ArgumentError(null, $"unknown command {Repr(list[0])}\nrun '{Prog} -h' for the list of commands");
            }

            Check(action, list[0]);
        }
        else
        {
            foreach (var v in list)
            {
                Check(action, v);
            }
        }

        return list;
    }

    private static object Convert(ArgAction action, string s)
    {
        switch (action.Type)
        {
            case ArgType.Int:
                return ArgNumbers.Int(s) ?? throw new ArgumentError(action, $"invalid int value: {Repr(s)}");
            case ArgType.Float:
                return ArgNumbers.Float(s) ?? throw new ArgumentError(action, $"invalid float value: {Repr(s)}");
            default:
                return s;
        }
    }

    private static void Check(ArgAction action, object? value)
    {
        if (action.Choices is { } choices && !choices.Contains(value as string))
        {
            var text = System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? "None";
            throw new ArgumentError(action, $"invalid choice: {Repr(text)} (choose from {string.Join(", ", choices)})");
        }
    }

    [GeneratedRegex(@"^-\d+$|^-\d*\.\d+$")]
    private static partial Regex NegativeNumber();
}
