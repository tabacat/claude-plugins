using System.Text.Json.Nodes;
using Aiflow.Hooks;

namespace Aiflow.Tests.Hooks;

/// <summary>
/// The hooks run on every tool call and prompt: without work for them they answer nothing and read nothing but stdin.
/// </summary>
public sealed class HookFastExitTests : HookCase
{
    [Theory]
    [InlineData("search-guard")]
    [InlineData("inbox")]
    public void Hook_without_its_folder_has_nothing_to_do(string name)
    {
        Assert.True(HookCommand.NothingToDo(name, Home));
        Directory.CreateDirectory(Path.Combine(Home, name == "inbox" ? "inbox" : "guard"));
        Assert.True(HookCommand.NothingToDo(name, Home));
    }

    [Fact]
    public void Hook_with_a_file_in_its_folder_does_its_work()
    {
        Guard(new JsonObject { ["role"] = "worker" });
        Directory.CreateDirectory(Path.Combine(Home, "inbox"));
        File.WriteAllText(Path.Combine(Home, "inbox", "x.json"), "{}");

        Assert.False(HookCommand.NothingToDo("search-guard", Home));
        Assert.False(HookCommand.NothingToDo("inbox", Home));
        Assert.False(HookCommand.NothingToDo("prompt", Home));
    }

    [Theory]
    [InlineData("search-guard")]
    [InlineData("inbox")]
    [InlineData("statusline")]
    public void Fast_exit_gives_no_output_and_never_reads_the_config(string name)
    {
        // a broken config and a broken input: a hook that read either would still say nothing, so the test checks
        // that nothing is written either (no log, no state file)
        File.WriteAllText(Path.Combine(Root, ".aiflow", "config.json"), "{broken");
        var before = Directory.GetFileSystemEntries(Home, "*", SearchOption.AllDirectories);

        Assert.Equal(string.Empty, HookText(name, "{not json"));
        Assert.Equal(before, Directory.GetFileSystemEntries(Home, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Prompt_hook_outside_a_project_writes_nothing()
    {
        var outside = Path.Combine(Tmp, "outside");
        Directory.CreateDirectory(outside);
        var before = Directory.GetFileSystemEntries(Home, "*", SearchOption.AllDirectories);

        Assert.Null(Hook("prompt", new JsonObject { ["session_id"] = SessionId, ["prompt"] = "hello", ["cwd"] = outside }));
        Assert.Equal(before, Directory.GetFileSystemEntries(Home, "*", SearchOption.AllDirectories));
    }
}
