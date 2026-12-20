using System.Text.Json.Nodes;
using Aiflow.Commands;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>
/// The links of <c>aiflow enqueue</c> to the sessions of the queued tasks and the wait for those sessions
/// (<c>OpenLinkTests</c> of <c>test_open_link.py</c>).
/// </summary>
public sealed class OpenLinkTests : CliCase
{
    private readonly string _key;
    private readonly FileLock _monitor;

    public OpenLinkTests()
    {
        _key = PanelLinks.ProjectKey(Root);
        _monitor = new FileLock(Path.Combine(Store.Runs, "monitor.lock")); // the service runs the passes
        Assert.True(_monitor.Acquire());
        PanelUrl = Base;
        EnqueueWait = 0.05;
    }

    [Fact]
    public void EnqueuePrintsALinkLinePerTaskAndKeepsTheSummary()
    {
        OnPoke = () =>
        {
            StartSession("a");
            StartSession("b");
        };
        var output = Enqueue(["a", "b"]);
        Assert.Contains("В очереди: 2 — a, b", output);
        foreach (var i in new[] { "a", "b" })
        {
            // only the id is visible, the link is behind it
            var url = PanelLinks.TaskOpenUrl(_key, i, Base, app: false);
            Assert.Contains($"  \u001b]8;;{url}\u001b\\{i}\u001b]8;;\u001b\\ (сессия запущена)\n", output);
        }

        Assert.Equal([_key], Pokes); // one wake, through the service pipe
        Assert.Empty(Panel.Actions); // no panel request: the panel is optional
    }

    [Fact]
    public void RegisteredProtocolStillGivesTheBrowserLink()
    {
        // a chat makes only http(s) links clickable: the aiflow:// address is for notifications only
        Links = new RegisteredProtocol();
        var output = Enqueue(["a"]);
        Assert.Contains($"  \u001b]8;;{PanelLinks.TaskOpenUrl(_key, "a", Base, app: false)}\u001b\\a\u001b]8;;\u001b\\ ", output);
        Assert.Contains($"{Base}#open=a&project=", output);
        Assert.DoesNotContain("aiflow://", output);
    }

    private sealed class RegisteredProtocol : IPanelLinks
    {
        public string PanelUrl() => Base;

        public bool ProtocolRegistered() => true;
    }

    [Fact]
    public void EnqueueWithoutAPanelHasNoLinkLinesButStillWakesTheService()
    {
        PanelUrl = string.Empty;
        var output = Enqueue(["a"]);
        Assert.DoesNotContain("#open=", output);
        Assert.Equal([_key], Pokes);
        Assert.Empty(Panel.Requests);
    }

    [Fact]
    public void BatchEnqueueWakesTheServiceOnce()
    {
        Enqueue(["a", "b", "c"]);
        Assert.Equal([_key], Pokes);
    }

    [Fact]
    public void EnqueueWithoutTheMonitorDoesNotWake()
    {
        _monitor.Release();
        Enqueue(["a"]);
        Assert.Empty(Pokes);
    }

    [Fact]
    public void SessionThatNeverStartsGivesUpAfterTheLimit()
    {
        var output = Enqueue(["a"]);
        Assert.Contains("(сессия запустится позже)", output);
        Assert.Equal([_key], Pokes);
    }

    [Fact]
    public void WaitOfTheCommandRunsOnTheClockOfTheSeams()
    {
        // the full minute of ENQUEUE_WAIT_SECONDS passes on a clock that steps one second per reading: the command
        // gives up without waiting a real minute
        EnqueueWait = 60;
        SeamsTime = new SteppingClock();
        var output = Enqueue(["a"]);
        Assert.Contains("(сессия запустится позже)", output);
        Assert.InRange(Sleeps.Count, 1, 60);
    }

    [Fact]
    public void BlockedTaskIsNotWaitedFor()
    {
        Add("base");
        Assert.Equal(0, Run("enqueue", WriteTasks(new JsonObject { ["id"] = "late", ["text"] = "L", ["depends_on"] = new JsonArray("base") })).Code);
        var sleeps = new List<TimeSpan>();
        Assert.Empty(EnqueueCommand.WaitPlannerSessions(Root, ["late"], limit: 30, poll: 5, sleep: sleeps.Add));
        Assert.Empty(sleeps);
    }

    [Fact]
    public void HeldTaskIsNotWaitedFor()
    {
        Add("h", new JsonObject { ["hold"] = new JsonObject { ["reason"] = "x" } });
        var sleeps = new List<TimeSpan>();
        Assert.Empty(EnqueueCommand.WaitPlannerSessions(Root, ["h"], limit: 30, poll: 5, sleep: sleeps.Add));
        Assert.Empty(sleeps);
    }

    [Fact]
    public void FullQueueIsNotWaitedFor()
    {
        SetConfig(new JsonObject { ["concurrency"] = 1 });
        Add("busy", new JsonObject { ["state"] = "in_progress" });
        Add("next");
        Add("chat", new JsonObject { ["kind"] = "discuss" });
        var sleeps = new List<TimeSpan>();
        Assert.Empty(EnqueueCommand.WaitPlannerSessions(Root, ["next"], limit: 30, poll: 5, sleep: sleeps.Add));
        Assert.Empty(sleeps);
        // a talk needs no slot: it is waited for until the limit
        var clock = new Queue<double>([0, 0, 100]);
        EnqueueCommand.WaitPlannerSessions(Root, ["chat"], limit: 30, poll: 5, sleep: sleeps.Add, clock: clock.Dequeue);
        Assert.Equal([TimeSpan.FromSeconds(5)], sleeps);
    }

    [Fact]
    public void TaskThatTakesTheLastSlotKeepsBeingWaitedFor()
    {
        SetConfig(new JsonObject { ["concurrency"] = 1 });
        Add("mine", new JsonObject { ["launching"] = true }); // the session starts in the last free slot
        var sleeps = new List<TimeSpan>();
        var clock = new Queue<double>([0, 0, 100]);
        EnqueueCommand.WaitPlannerSessions(Root, ["mine"], limit: 30, poll: 5, sleep: sleeps.Add, clock: clock.Dequeue);
        Assert.Single(sleeps);
        // the slot is taken by another task, this one does not start: no wait
        Add("other", new JsonObject { ["state"] = "in_progress" });
        Add("queued");
        Assert.Empty(EnqueueCommand.WaitPlannerSessions(Root, ["queued"], limit: 30, poll: 5, sleep: sleeps.Add));
        Assert.Single(sleeps);
    }

    [Fact]
    public void WaitReturnsAtOnceWhenTheSessionExists()
    {
        Add("s");
        StartSession("s");
        var sleeps = new List<TimeSpan>();
        Assert.Equal(["s"], EnqueueCommand.WaitPlannerSessions(Root, ["s"], limit: 30, poll: 5, sleep: sleeps.Add));
        Assert.Empty(sleeps);
    }

    [Fact]
    public void NoWaitDoesNotWait()
    {
        var output = Enqueue(["a"], "--no-wait");
        Assert.Empty(Sleeps);
        Assert.Contains("(сессия запустится позже)", output);
    }

    [Fact]
    public void SplitOfPrintsNoLinks()
    {
        Add("parent");
        var output = Enqueue(["part"], "--split-of", "parent");
        Assert.DoesNotContain("#open=", output);
    }

    public override void Dispose()
    {
        _monitor.Release();
        base.Dispose();
    }

    private string Enqueue(string[] ids, params string[] more)
    {
        var items = new JsonArray([.. ids.Select(i => (JsonNode?)new JsonObject { ["id"] = i, ["text"] = i.ToUpperInvariant() })]);
        var (code, stdout, stderr) = Run(["enqueue", WriteTasks(items), "--separate", .. more]);
        Assert.True(code == 0, stderr);
        return stdout;
    }

    // a monotonic clock that moves one second on each reading
    private sealed class SteppingClock : TimeProvider
    {
        private long _seconds;

        public override long TimestampFrequency => 1;

        public override long GetTimestamp() => _seconds++;
    }

    private void StartSession(string tid)
    {
        var t = Task(tid);
        t["sessions"] = new JsonObject { ["planner"] = new JsonArray(new JsonObject { ["id"] = $"bg-{tid}" }) };
        Store.SaveTask(t);
    }
}
