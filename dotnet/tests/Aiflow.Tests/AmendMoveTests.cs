using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary><c>aiflow amend --moved --to</c> (<c>MoveCommand</c> of <c>test_amend_moved.py</c>).</summary>
public sealed class AmendMoveTests : CliCase
{
    public AmendMoveTests()
    {
        Add("panel-x", new JsonObject
        {
            ["state"] = "in_progress",
            ["amendments"] = new JsonArray(Amendment(1, "first"), Amendment(2, "second")),
        });
        Add("panel-y");
    }

    [Fact]
    public void MarksTheAmendmentAsMovedAndRecordsTheEvent()
    {
        var (code, stdout, _) = Run("amend", "panel-x", "--moved", "2", "--to", "panel-y");
        Assert.Equal(0, code);
        Assert.StartsWith("panel-x: дополнение 2 вынесено в задачу panel-y", stdout);
        var items = (JsonArray)Task("panel-x")["amendments"]!;
        Assert.Null(items[0]!["moved_to"]);
        Assert.Equal("panel-y", JsonRead.Str(items[1]!["moved_to"]));
        Assert.True(JsonRead.Truthy(items[1]!["moved_at"]));
        var last = (JsonObject)((JsonArray)Task("panel-x")["history"]!)[^1]!;
        Assert.Equal("amendment_moved", JsonRead.Str(last["event"]));
        Assert.Equal([2L], ((JsonArray)last["n"]!).Select(n => JsonRead.Int(n) ?? 0));
        Assert.Equal("panel-y", JsonRead.Str(last["to"]));
    }

    [Theory]
    [InlineData("--moved и --to задаются вместе", "--moved", "1")]
    [InlineData("--moved и --to задаются вместе", "--to", "panel-y")]
    [InlineData("--moved не сочетается с текстом дополнения", "text", "--moved", "1", "--to", "panel-y")]
    [InlineData("--moved: номера дополнений через запятую", "--moved", "a", "--to", "panel-y")]
    [InlineData("--moved: нет номеров", "--moved", ",", "--to", "panel-y")]
    [InlineData("нельзя вынести дополнение в ту же задачу", "--moved", "1", "--to", "panel-x")]
    [InlineData("задачи nope нет", "--moved", "1", "--to", "nope")]
    [InlineData("у задачи panel-x нет дополнения №3", "--moved", "1,3", "--to", "panel-y")]
    public void ErrorsChangeNothing(string error, params string[] args)
    {
        var before = AiflowJson.Dumps(Task("panel-x"));
        var (code, _, stderr) = Run(["amend", "panel-x", .. args]);
        Assert.Equal(1, code);
        Assert.StartsWith($"aiflow: {error}", stderr);
        Assert.Equal(before, AiflowJson.Dumps(Task("panel-x")));
    }

    [Fact]
    public void AmendmentThatIsMovedAlreadyIsRefused()
    {
        Assert.Equal(0, Run("amend", "panel-x", "--moved", "1", "--to", "panel-y").Code);
        var (code, _, stderr) = Run("amend", "panel-x", "--moved", "1,2", "--to", "panel-y");
        Assert.Equal(1, code);
        Assert.Equal("aiflow: дополнение №1 уже вынесено в задачу panel-y\n", stderr);
        Assert.Null(((JsonArray)Task("panel-x")["amendments"]!)[1]!["moved_to"]);
    }

    [Fact]
    public void FinishedTaskIsRefused()
    {
        Patch("panel-x", new JsonObject { ["state"] = "merged" });
        var (code, _, stderr) = Run("amend", "panel-x", "--moved", "1", "--to", "panel-y");
        Assert.Equal(1, code);
        Assert.Equal("aiflow: задача panel-x уже завершена\n", stderr);
    }

    private static JsonObject Amendment(int n, string text) => new()
    {
        ["n"] = n,
        ["at"] = "2026-12-13T08:00:00+00:00",
        ["text"] = text,
        ["source"] = "cli",
        ["author"] = null,
        ["delivered_at"] = null,
    };
}
