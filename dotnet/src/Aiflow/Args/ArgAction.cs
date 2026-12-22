namespace Aiflow.Args;

/// <summary>How many command-line strings an argument takes.</summary>
public enum Nargs
{
    /// <summary>Exactly one.</summary>
    One,

    /// <summary>Zero or one.</summary>
    Optional,

    /// <summary>Any number.</summary>
    ZeroOrMore,

    /// <summary>One or more.</summary>
    OneOrMore,

    /// <summary>A sub-command and everything after it.</summary>
    Parser,

    /// <summary>None: a flag.</summary>
    Zero,
}

/// <summary>What an argument does when it is met.</summary>
public enum ArgKind
{
    Store,
    StoreTrue,
    StoreFalse,

    /// <summary>Every use adds its value to a list.</summary>
    Append,
    Help,
    Version,
    Parsers,
}

/// <summary>The type of the value of an argument: the text as it is, <c>long</c> or <c>double</c>.</summary>
public enum ArgType
{
    String,
    Int,
    Float,
}

/// <summary>One argument of a parser.</summary>
public sealed class ArgAction
{
    internal ArgAction(IReadOnlyList<string> optionStrings, string dest, ArgKind kind, Nargs nargs)
    {
        OptionStrings = optionStrings;
        Dest = dest;
        Kind = kind;
        Nargs = nargs;
    }

    /// <summary>The spellings of an option (<c>-h</c>, <c>--help</c>); empty for a positional argument.</summary>
    public IReadOnlyList<string> OptionStrings { get; }

    /// <summary>The name of the value; <see cref="ArgParser.Suppress"/> for help and version.</summary>
    public string Dest { get; }

    public ArgKind Kind { get; }

    public Nargs Nargs { get; }

    public bool Required { get; init; }

    public IReadOnlyList<string>? Choices { get; internal set; }

    public ArgType Type { get; init; }

    /// <summary>The value without the argument: null, a string, a bool, a long or a double.</summary>
    public object? Default { get; init; }

    /// <summary>The help text: null without help; <see cref="ArgParser.Suppress"/> hides the argument.</summary>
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

    /// <summary>The help lines of the sub-commands: only those added with help.</summary>
    internal List<ArgAction> ChoiceActions { get; } = [];
}
