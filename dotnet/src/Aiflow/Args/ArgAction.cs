namespace Aiflow.Args;

/// <summary>How many command-line strings an argument takes (<c>nargs</c> of argparse).</summary>
public enum Nargs
{
    /// <summary><c>None</c>: exactly one.</summary>
    One,

    /// <summary><c>"?"</c>: zero or one.</summary>
    Optional,

    /// <summary><c>"*"</c>: any number.</summary>
    ZeroOrMore,

    /// <summary><c>"+"</c>: one or more.</summary>
    OneOrMore,

    /// <summary><c>PARSER</c>: a sub-command and everything after it.</summary>
    Parser,

    /// <summary><c>0</c>: a flag.</summary>
    Zero,
}

/// <summary>What an argument does when it is met (the <c>action</c> of argparse).</summary>
public enum ArgKind
{
    Store,
    StoreTrue,
    StoreFalse,

    /// <summary><c>append</c>: every use adds its value to a list.</summary>
    Append,
    Help,
    Version,
    Parsers,
}

/// <summary>The <c>type</c> of an argument: the text, <c>int</c> or <c>float</c>.</summary>
public enum ArgType
{
    String,
    Int,
    Float,
}

/// <summary>One argument of a parser (<c>argparse.Action</c>).</summary>
public sealed class ArgAction
{
    internal ArgAction(IReadOnlyList<string> optionStrings, string dest, ArgKind kind, Nargs nargs)
    {
        OptionStrings = optionStrings;
        Dest = dest;
        Kind = kind;
        Nargs = nargs;
    }

    /// <summary><c>option_strings</c>: empty for a positional argument.</summary>
    public IReadOnlyList<string> OptionStrings { get; }

    /// <summary><c>dest</c>: the name of the value; <see cref="ArgParser.Suppress"/> for help and version.</summary>
    public string Dest { get; }

    public ArgKind Kind { get; }

    public Nargs Nargs { get; }

    public bool Required { get; init; }

    public IReadOnlyList<string>? Choices { get; internal set; }

    public ArgType Type { get; init; }

    /// <summary><c>default</c>: null, a string, a bool, a long or a double.</summary>
    public object? Default { get; init; }

    /// <summary><c>help</c>: null without help; <see cref="ArgParser.Suppress"/> hides the argument.</summary>
    public string? Help { get; init; }

    public string? Metavar { get; init; }

    /// <summary>The text of <c>--version</c>.</summary>
    public string? Version { get; init; }

    internal bool Hidden => Help == ArgParser.Suppress;

    /// <summary>The group of a sub-command in the help line of the sub-commands (<see cref="ChoiceActions"/>).</summary>
    internal string? Group { get; init; }

    /// <summary>The groups of the sub-commands of a <see cref="ArgKind.Parsers"/> argument, in the order of the help.</summary>
    internal List<string> GroupOrder { get; init; } = [];

    /// <summary>The sub-commands of a <see cref="ArgKind.Parsers"/> argument, in the order they were added.</summary>
    internal List<KeyValuePair<string, ArgParser>> Parsers { get; } = [];

    /// <summary>The help lines of the sub-commands (<c>_ChoicesPseudoAction</c>): only those added with help.</summary>
    internal List<ArgAction> ChoiceActions { get; } = [];
}
