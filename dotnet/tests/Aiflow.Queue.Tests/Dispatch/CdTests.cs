using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>The CD label of a project: the workflows of the last merge, cached in <c>queue.json</c>.</summary>
public sealed class CdTests : ProjectCase
{
    private MergeCheck _answer = new("ok", string.Empty, 2, false);

    private int _reads;

    protected override Dispatcher NewDispatcher() => new(Store, Claude, Gh, Spawners, mergeInspect: (_, _) =>
    {
        _reads++;
        return _answer;
    });

    private void Merged(string tid, int pr, double minutesAgo = 5)
    {
        Add(tid, new JsonObject { ["state"] = "merged", ["pr"] = pr, ["state_at"] = Ago(minutesAgo) });
        var t = Task(tid);
        t["history"] = new JsonArray(new JsonObject { ["at"] = Ago(minutesAgo), ["from"] = "in_review", ["to"] = "merged" });
        Store.SaveTask(t);
    }

    private JsonObject? Cd() => Store.Queue()["cd"] as JsonObject;

    private string? CdState() => (string?)Cd()?["state"];

    private void Record(Action<JsonObject> change)
    {
        var q = Store.Queue();
        change(q);
        Store.SaveQueue(q);
    }

    private void Age(double minutes) => Record(q => q["cd"]!["at"] = Ago(minutes));

    [Fact]
    public void NoMergedTaskNoRecordAndNoRead()
    {
        Add("a");
        Tick();
        Assert.Null(Cd());
        Assert.Equal(0, _reads);
    }

    [Theory]
    [InlineData("ok", "ok", true)]
    [InlineData("failed", "fail", true)]
    [InlineData("wait", "running", false)]
    public void TheStateOfTheLastMergeIsWritten(string found, string expected, bool settled)
    {
        Merged("a", 7);
        _answer = new MergeCheck(found, string.Empty, 2, false);
        Tick();
        Assert.Equal((expected, settled, "a"), (CdState(), (bool)Cd()!["settled"]!, (string?)Cd()!["task"]));
        Assert.Equal(7, (int)Cd()!["pr"]!);
    }

    [Fact]
    public void NoRunsInAProjectThatDoesNotWaitIsSettledNone()
    {
        SetConfig(new JsonObject { ["wait_workflows"] = false });
        Merged("a", 7);
        _answer = new MergeCheck("ok", string.Empty, 0, false);
        Tick();
        Assert.Equal(("none", true), (CdState(), (bool)Cd()!["settled"]!));
        Age(60);
        Tick();
        Assert.Equal(1, _reads);
    }

    [Fact]
    public void NoRunsYetInAProjectThatDoesNotWaitIsNotSettled()
    {
        SetConfig(new JsonObject { ["wait_workflows"] = false });
        Merged("a", 7);
        _answer = new MergeCheck("wait", string.Empty, 0, false);
        Tick();
        Assert.Equal(("none", false), (CdState(), (bool)Cd()!["settled"]!));
        Age(2);
        _answer = new MergeCheck("failed", string.Empty, 1, false);
        Tick();
        Assert.Equal("fail", CdState());
    }

    [Fact]
    public void NoRunsInAProjectThatWaitsFollowsTheGate()
    {
        Merged("a", 7);
        _answer = new MergeCheck("wait", string.Empty, 0, false);
        Tick();
        Assert.Equal("running", CdState());
    }

    [Fact]
    public void UnreadKeepsTheOldRecordAndWritesNothingNew()
    {
        Merged("a", 7);
        Tick();
        Record(q => q["cd"]!["state"] = "fail");
        Age(11);
        var before = Cd()!.ToJsonString();
        _answer = new MergeCheck("wait", string.Empty, 0, true);
        Tick();
        Assert.Equal(before, Cd()!.ToJsonString());
        Assert.Equal(2, _reads);
    }

    [Fact]
    public void UnreadWithoutARecordStaysEmpty()
    {
        Merged("a", 7);
        _answer = new MergeCheck("wait", string.Empty, 0, true);
        Tick();
        Assert.Null(Cd());
        Tick();
        Assert.Equal(1, _reads); // a failed read is not repeated on every pass
    }

    [Fact]
    public void OkIsNotReadAgain()
    {
        Merged("a", 7);
        Tick();
        Age(600);
        Tick();
        Assert.Equal(1, _reads);
    }

    [Fact]
    public void RunningIsReadAgainAfterAMinute()
    {
        Merged("a", 7);
        _answer = new MergeCheck("wait", string.Empty, 1, false);
        Tick();
        Tick();
        Assert.Equal(1, _reads);
        Age(2);
        _answer = new MergeCheck("ok", string.Empty, 1, false);
        Tick();
        Assert.Equal(("ok", 2), (CdState(), _reads));
    }

    [Fact]
    public void FailIsReadAgainAfterTenMinutes()
    {
        Merged("a", 7);
        _answer = new MergeCheck("failed", string.Empty, 1, false);
        Tick();
        Age(9);
        Tick();
        Assert.Equal(1, _reads);
        Age(11);
        _answer = new MergeCheck("ok", string.Empty, 1, false);
        Tick();
        Assert.Equal(("ok", 2), (CdState(), _reads));
    }

    [Fact]
    public void ANewMergeIsReadAtOnce()
    {
        Merged("a", 7, 30);
        Tick();
        Merged("b", 8, 1);
        _answer = new MergeCheck("failed", string.Empty, 1, false);
        Tick();
        Assert.Equal(("b", "fail", 2), ((string?)Cd()!["task"], CdState(), _reads));
    }
}
