using Aiflow.Hooks;

namespace Aiflow.Tests.Hooks;

/// <summary><see cref="ShellLexer"/>: the posix mode of <c>shlex</c> with <c>whitespace_split</c> and no comments.</summary>
public sealed class ShellLexerTests
{
    private static List<string> All(string text) => ShellLexer.Split(text, ShellLexer.AllPunctuation);

    private static List<string> Fence(string text) => ShellLexer.Split(text, ShellLexer.FencePunctuation);

    [Fact]
    public void WordsAndOperatorsAreTokens()
    {
        Assert.Equal(["git", "grep", "-n", "X", "--", "src", "|", "head", "-3"], All("git grep -n X -- src | head -3"));
        Assert.Equal(["a", "&&", "b", ";", "c", "||", "d", "|&", "e"], All("a&&b; c ||d |& e"));
        Assert.Equal(["ls", "2", ">", "/dev/null"], All("ls 2>/dev/null"));
        Assert.Equal(["echo", "x", ">>", "log", "2", ">&", "1"], All("echo x >>log 2>&1"));
        Assert.Equal(["(", "cd", "a", ")"], All("(cd a)"));
    }

    [Fact]
    public void FenceModeKeepsRedirectionsInTheWords()
    {
        Assert.Equal(["echo", "x", ">>out.txt", "2>", "&", "1", "&&", "rm", "a"], Fence("echo x >>out.txt 2>&1 && rm a"));
        Assert.Equal(["echo", "x", ">", "y"], Fence("echo x > y"));
    }

    [Fact]
    public void QuotesAndEscapes()
    {
        Assert.Equal(["grep", "-rn", "class Foo|class Bar", "."], All("grep -rn 'class Foo|class Bar' ."));
        // inside double quotes a backslash escapes only a quote and itself
        Assert.Equal(["echo", "a \"b\" \\c \\$d \\"], All("echo \"a \\\"b\\\" \\c \\$d \\\\\""));
        Assert.Equal(["echo", "a b"], All("echo a\\ b"));
        Assert.Equal(["x", ""], All("x ''"));
        Assert.Equal(["pre'quoted'post"], All("pre\"'quoted'\"post"));
        Assert.Equal(["a|b"], All("a'|'b"));
    }

    [Fact]
    public void HashIsAnOrdinaryCharacter()
    {
        Assert.Equal(["git", "grep", "X", "#", "explore", "failed:", "why"], All("git grep X # explore failed: why"));
        Assert.Equal(["a#b"], All("a#b"));
    }

    [Fact]
    public void UnclosedQuoteOrTrailingEscapeCannotBeParsed()
    {
        Assert.Equal("No closing quotation", Assert.Throws<ShellSyntaxError>(() => All("git grep -n 'X -- src")).Message);
        Assert.Equal("No escaped character", Assert.Throws<ShellSyntaxError>(() => All("echo x\\")).Message);
        Assert.Empty(All("   "));
    }
}
