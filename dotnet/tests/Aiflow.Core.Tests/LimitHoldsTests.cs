using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>The thresholds of <c>limits_approval</c>, the subscription of a turn and the holds until the permission.</summary>
public sealed class LimitHoldsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly string _home = Path.Combine(Path.GetTempPath(), "aiflow-holds-" + Guid.NewGuid().ToString("N"));

    public LimitHoldsTests() => Directory.CreateDirectory(_home);

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private static JsonObject Window(string id, double used, DateTimeOffset resets, string state = "ok") =>
        new() { ["id"] = id, ["state"] = state, ["used_percent"] = used, ["resets_at"] = Time.Iso(resets) };

    private static JsonObject Limits(string provider, params JsonObject[] windows) => new()
    {
        ["providers"] = new JsonArray(new JsonObject { ["id"] = provider, ["windows"] = new JsonArray([.. windows]) }),
    };

    private static JsonObject NoData => Limits("claude", new JsonObject { ["id"] = "week", ["state"] = "no_data" },
        new JsonObject { ["id"] = "five_hour", ["state"] = "idle", ["used_percent"] = 0 });

    private void Threshold(string window, int? percent, string provider = "claude") =>
        Assert.Null(GlobalSettings.SetApproval(provider, window, percent is { } p ? JsonValue.Create(p) : null, _home));

    private LimitHolds.Change Update(JsonObject limits, DateTimeOffset? now = null) =>
        LimitHolds.Update(limits, GlobalSettings.ReadApproval(_home), now ?? Now, _home);

    private string[] Held(string provider = "claude") =>
        [.. ((LimitHolds.Read(_home)[provider] as JsonObject)?["windows"] as JsonObject ?? []).Select(w => w.Key)];

    [Fact]
    public void Threshold_is_a_whole_number_of_a_known_window_and_null_switches_it_off()
    {
        AiflowJson.Write(GlobalSettings.ConfigPath(_home), new JsonObject { ["tick_seconds"] = 20 });
        Assert.NotNull(GlobalSettings.SetApproval("claude", "month", 80, _home));
        Assert.NotNull(GlobalSettings.SetApproval("other", "week", 80, _home));
        foreach (var bad in new JsonNode[] { 0, 100, 80.5, "80", true })
        {
            Assert.NotNull(GlobalSettings.SetApproval("claude", "week", bad, _home));
        }

        Assert.Empty(GlobalSettings.ReadApproval(_home));
        Threshold("week", 80);
        Threshold("five_hour", 95);
        Threshold("month", 1, "opencode");
        Assert.Equal("""{"claude": {"five_hour": 95, "week": 80}, "opencode": {"month": 1}}""",
            AiflowJson.Line(GlobalSettings.ReadApproval(_home)));

        Threshold("week", null);
        Threshold("five_hour", null);
        Assert.Equal("""{"tick_seconds": 20, "limits_approval": {"opencode": {"month": 1}}}""",
            AiflowJson.Line(AiflowJson.Read(GlobalSettings.ConfigPath(_home))));
        Threshold("month", null, "opencode");
        Assert.Equal("""{"tick_seconds": 20}""", AiflowJson.Line(AiflowJson.Read(GlobalSettings.ConfigPath(_home))));
    }

    [Fact]
    public void Invalid_thresholds_of_a_file_edited_by_hand_are_off()
    {
        File.WriteAllText(GlobalSettings.ConfigPath(_home),
            """{"limits_approval": {"claude": {"week": "80", "five_hour": 70, "month": 50}, "opencode": 5, "other": {"week": 9}}}""");

        Assert.Equal("""{"claude": {"five_hour": 70}}""", AiflowJson.Line(GlobalSettings.ReadApproval(_home)));
    }

    [Theory]
    [InlineData("claude", "claude-opus", false, "claude")]
    [InlineData("claude", null, false, "claude")]
    [InlineData("opencode", "opencode-go/glm", false, "opencode")]
    [InlineData("opencode", "deepseek/chat", true, null)]
    [InlineData("opencode", null, true, "opencode")]
    [InlineData("opencode", "", false, null)]
    [InlineData("opencode", "sonnet", true, "opencode")] // a name of Claude Code: opencode takes its default
    [InlineData("codex", "gpt", true, "codex")]
    [InlineData("codex", null, false, "codex")]
    [InlineData("custom-codex", "gpt", true, null)]
    [InlineData(null, null, true, null)]
    public void Turn_spends_the_subscription_of_its_cli_and_model(string? tool, string? model, bool key, string? expected) =>
        Assert.Equal(expected, Subscriptions.Of(tool, model, key));

    [Fact]
    public void Gate_is_open_without_a_file_and_closed_only_for_the_held_subscription()
    {
        Assert.Null(LimitGate.Read(_home).Of("claude", null));
        Threshold("week", 50, "opencode");
        Update(Limits("opencode", Window("week", 60, Now.AddDays(2))));

        Assert.Null(LimitGate.Read(_home).Of("opencode", null)); // no key: the default model is not known to be of Go
        GlobalSettings.WriteKey("sk-test", _home);
        var gate = LimitGate.Read(_home);
        Assert.Equal(["opencode"], gate.Held);
        Assert.Equal(("opencode", "opencode", null),
            (gate.Of("opencode", null), gate.Of("opencode", "opencode-go/glm"), gate.Of("claude", null)));
    }

    [Fact]
    public void Nothing_is_held_without_a_threshold_or_below_it_and_no_file_is_written()
    {
        Assert.Empty(Update(Limits("claude", Window("week", 100, Now.AddDays(2), "out"))).New);
        Threshold("week", 80);
        Update(Limits("claude", Window("week", 79.9, Now.AddDays(2)), Window("five_hour", 99, Now.AddHours(2))));

        Assert.Empty(Held());
        Assert.False(File.Exists(LimitHolds.PathOf(_home)));
    }

    [Fact]
    public void Hold_starts_once_and_stays_over_the_reset_missing_data_and_a_new_threshold()
    {
        Threshold("week", 80);
        var full = Limits("claude", Window("week", 80, Now.AddDays(2)));

        var started = Assert.Single(Update(full).New);
        Assert.Equal(("claude", "week"), (started.Provider, Assert.Single(started.Windows)));
        var hold = LimitHolds.Read(_home)["claude"]!;
        Assert.Equal((Time.Iso(Now), 80, 80.0), ((string)hold["at"]!, (int)hold["windows"]!["week"]!["threshold_percent"]!,
            (double)hold["windows"]!["week"]!["used_percent"]!));

        Assert.Empty(Update(full).New);
        Assert.Empty(Update(NoData).New);
        Assert.Empty(Update([]).New);
        Threshold("week", 95);
        Assert.Empty(Update(Limits("claude", Window("week", 3, Now.AddDays(9))), Now.AddDays(3)).New); // the next window
        Assert.Equal(["week"], Held());

        Threshold("week", null);
        Update(NoData);
        Assert.Empty(Held());
    }

    [Fact]
    public void Permission_lasts_until_the_reset_of_its_window_and_the_next_window_holds_again()
    {
        Threshold("week", 80);
        Update(Limits("claude", Window("week", 85, Now.AddDays(2))));

        Assert.Equal(["week"], LimitHolds.Allow("claude", ["week"], _home));
        Assert.Empty(Held());
        Update(Limits("claude", Window("week", 99, Now.AddDays(2).AddSeconds(50)))); // the same window: its reset moves a little
        Assert.Empty(Held());

        Assert.Single(Update(Limits("claude", Window("week", 82, Now.AddDays(9))), Now.AddDays(3)).New);
        Assert.Equal(["week"], Held());
        Assert.Empty((JsonObject)AiflowJson.Read(LimitHolds.PathOf(_home))!["allowed"]!);
    }

    [Fact]
    public void Window_reset_before_its_time_ends_its_permission_and_no_hold()
    {
        Threshold("week", 80);
        Threshold("five_hour", 70);
        var both = Limits("claude", Window("week", 85, Now.AddDays(2)), Window("five_hour", 75, Now.AddHours(2)));
        Update(both);
        LimitHolds.Allow("claude", ["week"], _home);

        LimitHolds.Forget("claude", "week", _home);
        LimitHolds.Forget("claude", "five_hour", _home);
        Assert.Equal(["five_hour"], Held());
        Update(both);
        Assert.Equal(["five_hour", "week"], Held().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Permission_does_not_lift_a_window_that_the_user_did_not_see()
    {
        Threshold("week", 80);
        Threshold("five_hour", 70);
        Update(Limits("claude", Window("week", 85, Now.AddDays(2)), Window("five_hour", 10, Now.AddHours(2))));
        var both = Limits("claude", Window("week", 86, Now.AddDays(2)), Window("five_hour", 75, Now.AddHours(2)));
        Assert.Empty(Update(both).New); // one hold of the subscription, one notification

        Assert.Equal(["week"], LimitHolds.Allow("claude", ["week", "month"], _home));
        Assert.Equal(["five_hour"], Held());
        Update(both);
        Assert.Equal(["five_hour"], Held());

        LimitHolds.Allow("claude", ["five_hour"], _home);
        Update(both);
        Assert.Empty(LimitHolds.Read(_home));
        Assert.Empty(LimitHolds.Allow("claude", ["five_hour"], _home)); // a second press
    }

    [Fact]
    public void Account_without_limits_loses_its_hold_and_permissions_and_no_other_does()
    {
        Assert.False(LimitHolds.Drop("codex", _home));
        Assert.False(File.Exists(LimitHolds.PathOf(_home)));

        Threshold("week", 80);
        Threshold("week", 80, "codex");
        Threshold("five_hour", 70, "codex");
        Update(Limits("claude", Window("week", 85, Now.AddDays(2))));
        Update(Limits("codex", Window("week", 85, Now.AddDays(2)), Window("five_hour", 75, Now.AddHours(2))));
        LimitHolds.Allow("codex", ["five_hour"], _home);

        Assert.True(LimitHolds.Drop("codex", _home));
        Assert.Equal((0, 1), (Held("codex").Length, Held().Length));
        Assert.Empty((JsonObject)AiflowJson.Read(LimitHolds.PathOf(_home))!["allowed"]!);

        LimitHolds.Allow("claude", ["week"], _home);
        Assert.False(LimitHolds.Drop("codex", _home));
        Assert.True(((JsonObject)AiflowJson.Read(LimitHolds.PathOf(_home))!["allowed"]!).ContainsKey("claude"));
    }

    [Fact]
    public void Damaged_file_holds_nothing_and_is_written_again_from_the_current_use()
    {
        Threshold("week", 80);
        Directory.CreateDirectory(Path.GetDirectoryName(LimitHolds.PathOf(_home))!);
        File.WriteAllText(LimitHolds.PathOf(_home), "{\"holds\": [");
        Assert.Empty(LimitHolds.Read(_home));

        var change = Update(Limits("claude", Window("week", 85, Now.AddDays(2))));

        Assert.True(change.Damaged);
        Assert.Equal(["week"], Held());
        Assert.False(Update(NoData).Damaged);

        File.WriteAllText(LimitHolds.PathOf(_home), "?");
        Assert.True(Update(NoData).Damaged);
        Assert.IsType<JsonObject>(AiflowJson.Read(LimitHolds.PathOf(_home)));
    }
}
