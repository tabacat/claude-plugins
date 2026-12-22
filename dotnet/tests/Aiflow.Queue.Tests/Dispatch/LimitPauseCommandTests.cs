using System.Text.Json.Nodes;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary><c>limit_pause</c> of the service: the Claude limit ran out, the queue pauses until its reset.</summary>
public sealed class LimitPauseCommandTests : ProjectCase
{
    private JsonObject Pauses() => (JsonObject)Store.Queue()["pauses"]!;

    [Fact]
    public void Queue_pauses_until_the_reset_and_two_minutes()
    {
        var reset = DateTimeOffset.UtcNow.AddHours(2);
        Store.Command(new JsonObject { ["cmd"] = "limit_pause", ["until"] = Time.Iso(reset) });

        Tick();

        var until = Time.ParseIso(JsonRead.AsString(Pauses()["rate_limit"]!["until"]))!.Value;
        Assert.Equal(reset.AddMinutes(2), until, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Command_without_a_valid_time_is_ignored()
    {
        Store.Command(new JsonObject { ["cmd"] = "limit_pause", ["until"] = "soon" });

        Tick();

        Assert.False(Pauses().ContainsKey("rate_limit"));
    }
}
