using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Testing;

namespace Aiflow.Tests.Hooks;

/// <summary><c>aiflow hook inbox</c>: the amendment of the user reaches the working session once.</summary>
public sealed class InboxHookTests : HookCase
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    public InboxHookTests() => SeamsTime = new FixedClock(Now);

    private string Inbox => Path.Combine(Home, "inbox", $"{SessionId}.json");

    private string Delivered => Path.Combine(Home, "inbox-delivered");

    [Fact]
    public void AfterAToolCallTheAmendmentComesAsContext()
    {
        Put("The user amended task a: синяя кнопка");
        var output = Specific(Call("PostToolUse"));
        Assert.Equal("PostToolUse", Py.Str(output["hookEventName"]));
        Assert.Equal("[aiflow] The user amended task a: синяя кнопка", Py.Str(output["additionalContext"]));
        Assert.False(File.Exists(Inbox));
        Assert.Null(Call("PostToolUse")); // taken once
    }

    [Fact]
    public void BeforeTheEndOfTheTurnItBlocksTheStop()
    {
        Put("ещё правка");
        var answer = Call("Stop");
        Assert.Equal("block", Py.Str(answer!["decision"]));
        Assert.Equal("[aiflow] ещё правка", Py.Str(answer["reason"]));
    }

    [Fact]
    public void TheDeliveredFileKeepsTheItemWithItsTime()
    {
        Put("правка");
        Call("PostToolUse");
        var file = Path.Combine(Delivered, $"{SessionId}-{Now.ToUnixTimeMilliseconds()}.json");
        var item = (JsonObject)PyJson.Read(file)!;
        Assert.Equal(("правка", "a", "2026-12-14T10:00:00+00:00"), (Py.Str(item["text"]), Py.Str(item["task"]), Py.Str(item["at"])));
        Assert.Single(Directory.EnumerateFiles(Delivered));
    }

    [Fact]
    public void NoFileOrABadSessionSaysNothing()
    {
        Assert.Null(Call("PostToolUse"));
        Put("правка");
        Assert.Null(Hook("inbox", new JsonObject { ["session_id"] = "../" + SessionId, ["hook_event_name"] = "Stop" }));
        Assert.True(File.Exists(Inbox));
        Assert.False(Directory.Exists(Delivered));
    }

    private void Put(string text) => PyJson.Write(Inbox, new JsonObject { ["task"] = "a", ["text"] = text });

    private JsonObject? Call(string evt) => Hook("inbox", new JsonObject { ["session_id"] = SessionId, ["hook_event_name"] = evt });
}
