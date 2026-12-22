namespace Aiflow.Tests.Hooks;

/// <summary><c>aiflow hook &lt;name&gt;</c>: never breaks the session that runs it: exit 0 whatever comes.</summary>
public sealed class HookCommandTests : HookCase
{
    [Theory]
    [InlineData("search-guard")]
    [InlineData("message-guard")]
    [InlineData("prompt")]
    [InlineData("inbox")]
    [InlineData("session-end")]
    public void EachHookTakesAnyInputSilently(string name)
    {
        Assert.Equal(string.Empty, HookText(name, string.Empty));
        Assert.Equal(string.Empty, HookText(name, "{\"broken\""));
        Assert.Equal(string.Empty, HookText(name, "\"a string\""));
        Assert.Equal(string.Empty, HookText(name, "{}"));
        Assert.Equal(string.Empty, HookText(name, "{\"session_id\": 5, \"tool_name\": [], \"prompt\": {}, \"cwd\": null}"));
    }

    [Fact]
    public void AnUnknownHookIsNamedOnStderrAndStillExitsZero()
    {
        var (code, output, err) = RunWithInput("{}", "hook", "nope");
        Assert.Equal((0, string.Empty), (code, output));
        Assert.Equal("aiflow hook: unknown hook `nope`; known: search-guard, message-guard, prompt, inbox, statusline, session-end\n", err);
        var none = RunWithInput("{}", "hook");
        Assert.Equal(0, none.Code);
        Assert.Contains("known: search-guard, message-guard, prompt, inbox, statusline, session-end", none.Err);
    }
}
