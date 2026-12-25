using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Limits;
using Aiflow.Tools.Sessions;

namespace Aiflow.Service.Tests;

/// <summary>
/// The Codex windows in the monitor: a fake <c>aiflow-holder codex-limits</c> answers, no Codex runs. The cadence, the
/// merge with the windows of the sessions, and the holds.
/// </summary>
public sealed class CodexLimitsTests : ServiceCase
{
    private readonly List<string[]> _reads = [];
    private readonly List<string> _hurried = [];
    private readonly List<Action> _deferred = [];
    private bool _found = true;
    private bool _defer;
    private Func<ProcessResult> _answer;

    public CodexLimitsTests()
    {
        _answer = () => Answer("ok", ("five_hour", 20), ("week", 40));
        Assert.Null(GlobalSettings.Set(GlobalSettings.ClaudeUsagePoll, false));
        Enable(true);
    }

    private static void Enable(bool on)
    {
        var config = AiflowJson.Read(GlobalSettings.ConfigPath()) as JsonObject ?? [];
        config["tools"] = new JsonObject { ["codex"] = new JsonObject { ["enabled"] = on } };
        AiflowJson.Write(GlobalSettings.ConfigPath(), config);
    }

    private LimitsMonitor Monitor() => new(
        Seams with
        {
            Which = name => _found && name == "codex" ? "/opt/codex" : null,
            Holder = home => (Path.Combine(home, "aiflow-holder"), null),
            Run = (cmd, cwd, seconds, _) =>
            {
                Assert.Equal((Home, 20), (cwd, seconds));
                _reads.Add([.. cmd]);
                return _answer();
            },
        }, Home, () => [Root], _hurried.Add, () => null, work =>
        {
            if (_defer)
            {
                _deferred.Add(work);
            }
            else
            {
                work();
            }
        }, LogText.WriteLine);

    private static ProcessResult Printed(string text) => new([], 0, text + "\n", string.Empty);

    private static ProcessResult Failed(string cause) => new([], 1, string.Empty, $"warning\n{cause}\n");

    private JsonObject Window(double percent, int days = 2) =>
        new() { ["percent"] = percent, ["resets_at"] = Clock.Now.AddDays(days).ToUnixTimeSeconds() };

    private ProcessResult Answer(string state, params (string Id, double Percent)[] windows)
    {
        var told = new JsonObject();
        foreach (var (id, percent) in windows)
        {
            told[id] = id == "week" ? Window(percent) : new JsonObject
            {
                ["percent"] = percent,
                ["resets_at"] = Clock.Now.AddHours(3).ToUnixTimeSeconds(),
            };
        }

        return Printed(AiflowJson.Line(new JsonObject { ["state"] = state, ["plan"] = state == "ok" ? "plus" : null, ["windows"] = told }));
    }

    private void Session(string sid, string window, double percent, DateTimeOffset at, string tool = "codex")
    {
        var seen = Window(percent);
        seen["at"] = Time.Iso(at);
        HostedSessions.Write(new JsonObject
        {
            ["sid"] = sid,
            ["tool"] = tool,
            ["adapter_state"] = new JsonObject { ["rate_limits"] = new JsonObject { [window] = seen } },
        });
    }

    private static JsonObject? Codex(JsonNode? limits) =>
        ((JsonArray)limits!["providers"]!).OfType<JsonObject>().SingleOrDefault(p => JsonRead.AsString(p["id"]) == "codex");

    private static (string? Status, string? Reason) Status(LimitsMonitor monitor)
    {
        var codex = Codex(monitor.Limits())!;
        return (JsonRead.AsString(codex["status"]), JsonRead.AsString(codex["reason"]));
    }

    private static string Windows(LimitsMonitor monitor) => string.Join(" ", ((JsonArray)Codex(monitor.Limits())!["windows"]!)
        .Select(w => $"{w!["id"]}={w["used_percent"]?.ToString() ?? "-"}"));

    private static string Held() => string.Join(" ", LimitHolds.Read().Select(h => h.Key));

    // the next read is due
    private void Round(LimitsMonitor monitor)
    {
        Clock.Now += LimitsMonitor.FetchEvery;
        monitor.Tick();
    }

    [Fact]
    public void Windows_come_from_the_holder_in_the_home_with_the_plan_and_the_time()
    {
        var monitor = Monitor();
        Assert.Null(Codex(monitor.Limits()));

        monitor.Tick();

        Assert.Equal([Path.Combine(Home, "aiflow-holder"), "codex-limits", "--cwd", Home, "--", "/opt/codex", "app-server"], Assert.Single(_reads));
        var codex = Codex(monitor.Limits())!;
        Assert.Equal(("Codex", "Plus", "codex_app_server", "ok", Time.Iso(Clock.Now)),
            ((string)codex["name"]!, (string)codex["plan"]!, (string)codex["source"]!, (string)codex["status"]!, (string)codex["fetched_at"]!));
        Assert.Equal("five_hour=20 week=40", Windows(monitor));
        Assert.Null(codex["note"]);
    }

    [Fact]
    public void Read_is_every_five_minutes_and_on_a_refresh_and_never_twice_at_once()
    {
        var monitor = Monitor();
        monitor.Tick();
        Clock.Now += TimeSpan.FromMinutes(4);
        monitor.Tick();
        monitor.Limits();
        Assert.Single(_reads);
        monitor.Refresh();
        Assert.Equal(2, _reads.Count);

        _defer = true;
        Round(monitor);
        Round(monitor);
        monitor.Refresh();
        Assert.Equal(2, _reads.Count);
        Assert.Single(_deferred)();
        Assert.Equal(3, _reads.Count);
        monitor.Refresh();
        Assert.Equal(4, _reads.Count);
    }

    [Fact]
    public void Codex_that_is_disabled_or_not_found_is_not_started_and_has_no_row()
    {
        Enable(false);
        var monitor = Monitor();
        monitor.Tick();
        monitor.Refresh();
        Enable(true);
        _found = false;
        monitor.Tick();
        Assert.Empty(_reads);
        Assert.Null(Codex(monitor.Limits()));

        _found = true;
        monitor.Tick();
        Assert.Equal("five_hour=20 week=40", Windows(monitor));

        // disabled while a read runs: its answer is not shown; enabled again: a read at once
        _defer = true;
        Round(monitor);
        Enable(false);
        monitor.Tick();
        Assert.Single(_deferred)();
        Assert.Null(Codex(monitor.Limits()));
        Enable(true);
        monitor.Tick();
        Assert.Equal(("no_data", null), Status(monitor));
        Assert.Equal(2, _deferred.Count);
    }

    [Fact]
    public void Codex_is_off_until_the_user_enables_it()
    {
        AiflowJson.Write(GlobalSettings.ConfigPath(), new JsonObject());
        Monitor().Tick();
        Assert.Empty(_reads);
    }

    [Fact]
    public void Window_that_the_plan_does_not_have_is_left_out_after_a_read()
    {
        _answer = () => Failed("network");
        var monitor = Monitor();
        monitor.Tick();
        Assert.Equal("five_hour=- week=-", Windows(monitor));

        _answer = () => Answer("ok", ("week", 40));
        Round(monitor);
        Assert.Equal("week=40", Windows(monitor));

        _answer = () => Answer("ok");
        Round(monitor);
        Assert.Equal(string.Empty, Windows(monitor));
        Assert.Contains("нет лимитов", (string)Codex(monitor.Limits())!["note"]!, StringComparison.Ordinal);
    }

    [Fact]
    public void Newest_value_of_each_window_wins_also_a_lower_one()
    {
        Session("codex-00000001", "week", 90, Clock.Now.AddMinutes(-1)); // before the read
        var monitor = Monitor();
        monitor.Tick();
        Assert.Equal("five_hour=20 week=40", Windows(monitor));

        Session("codex-00000001", "week", 45, Clock.Now.AddMinutes(1));
        Session("codex-00000002", "week", 30, Clock.Now.AddMinutes(2));
        Session("claude-00000003", "week", 99, Clock.Now.AddMinutes(3), tool: "claude");
        Clock.Now += TimeSpan.FromMinutes(3);
        monitor.Tick();
        Assert.Equal("five_hour=20 week=30", Windows(monitor));

        Round(monitor); // the next read is newer than both
        Assert.Equal("five_hour=20 week=40", Windows(monitor));
    }

    [Fact]
    public void Windows_of_the_sessions_count_only_over_a_good_answer()
    {
        _answer = () => Failed("network");
        var monitor = Monitor();
        monitor.Tick();
        Session("codex-00000001", "week", 90, Clock.Now.AddMinutes(1));
        Round(monitor);
        Assert.Equal("five_hour=- week=-", Windows(monitor)); // a failed read unlocks nothing

        _answer = () => Answer("ok", ("week", 40));
        Round(monitor);
        Session("codex-00000001", "week", 50, Clock.Now.AddMinutes(1));
        _answer = () => Failed("network");
        Round(monitor);
        Assert.Equal("week=50", Windows(monitor)); // later it changes nothing

        _answer = () => Answer("no_login");
        Round(monitor);
        Session("codex-00000001", "week", 60, Clock.Now.AddMinutes(1));
        Round(monitor);
        Assert.Equal("five_hour=- week=-", Windows(monitor));
    }

    [Theory]
    [InlineData("no_login", "codex login")]
    [InlineData("no_limits", "вход по ключу API: лимитов подписки нет")]
    [InlineData("unavailable", "провайдер")]
    public void State_without_windows_has_a_note_of_codex(string state, string note)
    {
        _answer = () => Answer(state);
        var monitor = Monitor();

        monitor.Tick();

        Assert.Equal(("no_data", state), Status(monitor));
        Assert.Contains(note, (string)Codex(monitor.Limits())!["note"]!, StringComparison.Ordinal);
    }

    [Fact]
    public void Failed_read_keeps_the_last_windows_and_their_time_and_the_log_has_the_cause_once()
    {
        var monitor = Monitor();
        monitor.Tick();
        var at = Time.Iso(Clock.Now);

        _answer = () => Failed("account/read: no answer in 15 s");
        Round(monitor);
        Round(monitor);
        Assert.Equal(("error", "network"), Status(monitor));
        Assert.Equal("five_hour=20 week=40", Windows(monitor));
        Assert.Equal(at, (string)Codex(monitor.Limits())!["fetched_at"]!);
        Assert.Single(LogText.ToString().Split('\n'), l => l.Contains("no answer in 15 s", StringComparison.Ordinal));

        _answer = () => throw new AiflowError("timeout 20 s");
        Round(monitor);
        Assert.Equal(("error", "network"), Status(monitor));
        Assert.Equal("five_hour=20 week=40", Windows(monitor));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"state": "else", "windows": {}}""")]
    [InlineData("""{"state": "ok"}""")]
    [InlineData("""{"state": "ok", "windows": {"week": 5}}""")]
    [InlineData("""{"state": "ok", "windows": {"week": {"percent": "much", "resets_at": 1900000000}}}""")]
    [InlineData("""{"state": "ok", "windows": {"week": {"percent": 5, "resets_at": 1e300}}}""")]
    [InlineData("""{"state": "ok", "windows": {"week": {"percent": 5, "resets_at": 0}}}""")]
    public void Answer_that_cannot_be_read_is_not_a_use_of_zero(string text)
    {
        var monitor = Monitor();
        monitor.Tick();
        _answer = () => Printed(text);

        Round(monitor);

        Assert.Equal(("error", "bad_response"), Status(monitor));
        Assert.Equal("five_hour=20 week=40", Windows(monitor));
    }

    [Theory]
    [InlineData("pro", "Pro")]
    [InlineData("edu", "Edu")]
    [InlineData("prolite", null)]
    [InlineData("unknown", null)]
    public void Plan_has_a_readable_name_or_none(string plan, string? name) =>
        Assert.Equal(name, CodexUsage.Parse($$"""{"windows": {}, "state": "ok", "plan": "{{plan}}" }""", Clock.Now)!.Plan);

    [Fact]
    public void Threshold_holds_codex_and_its_permission_lasts_until_the_reset()
    {
        Assert.Null(GlobalSettings.SetApproval("codex", "week", 40));
        var told = Answer("ok", ("week", 40));
        _answer = () => told;
        var monitor = Monitor();
        monitor.Tick();
        Assert.Equal("codex", Held());
        var hold = Assert.Single((JsonArray)monitor.Limits()!["holds"]!)!;
        Assert.Equal(("codex", "Codex"), ((string)hold["provider"]!, (string)hold["name"]!));

        monitor.Allow("codex", ["week"]);
        Round(monitor);
        Assert.Equal(string.Empty, Held());
        Assert.Equal([Root], _hurried);

        // the next week is at the threshold too
        Clock.Now += TimeSpan.FromDays(2);
        told = Answer("ok", ("week", 40));
        Round(monitor);
        Assert.Equal("codex", Held());
    }

    [Fact]
    public void Account_without_limits_ends_the_hold_of_codex_only_and_passes_the_projects()
    {
        Assert.Null(GlobalSettings.SetApproval("codex", "week", 40));
        Assert.Null(GlobalSettings.SetApproval("codex", "five_hour", 20));
        Assert.Null(GlobalSettings.SetApproval("claude", "five_hour", 80));
        AiflowJson.Write(ClaudeSnapshot.PathOf(Home), new JsonObject
        {
            ["captured_at"] = Time.Iso(Clock.Now),
            ["rate_limits"] = new JsonObject
            {
                ["five_hour"] = new JsonObject { ["used_percentage"] = 85, ["resets_at"] = Clock.Now.AddHours(4).ToUnixTimeSeconds() },
            },
        });
        var monitor = Monitor();
        monitor.Tick();
        monitor.Allow("codex", ["five_hour"]);
        _hurried.Clear();
        Assert.Equal("claude codex", string.Join(" ", LimitHolds.Read().Select(h => h.Key).Order(StringComparer.Ordinal)));

        _answer = () => Answer("no_limits");
        monitor.Refresh();

        Assert.Equal("claude", Held());
        Assert.Equal([Root], _hurried);
        Assert.Empty((JsonObject)AiflowJson.Read(LimitHolds.PathOf(Home))!["allowed"]!);
        monitor.Tick();
        Assert.Equal([Root], _hurried); // once
    }

    [Fact]
    public void Missing_data_and_a_disabled_codex_lift_no_hold()
    {
        Assert.Null(GlobalSettings.SetApproval("codex", "week", 40));
        var monitor = Monitor();
        monitor.Tick();

        foreach (var answer in new[] { () => Answer("no_login"), () => Answer("unavailable"), () => Failed("network"), () => Printed("?") })
        {
            _answer = answer;
            Round(monitor);
            Assert.Equal("codex", Held());
        }

        Enable(false);
        Round(monitor);
        Assert.Null(Codex(monitor.Limits()));
        Assert.Single((JsonArray)monitor.Limits()!["holds"]!); // its button is still there
        Assert.Empty(_hurried);
    }

    [Fact]
    public void Exhausted_codex_limit_notifies_once_and_does_not_pause_the_queue()
    {
        Assert.Null(GlobalSettings.Set(GlobalSettings.LimitsOnExhausted, "pause"));
        _answer = () => Answer("ok", ("week", 100));
        var monitor = Monitor();

        monitor.Tick();
        monitor.Tick();

        var text = Assert.Single(Shown.SelectMany(b => b)).Text;
        Assert.Contains("Codex: лимит недели исчерпан", text, StringComparison.Ordinal);
        Assert.DoesNotContain("пауз", text, StringComparison.Ordinal);
        Assert.Empty(Taken(Store));
    }

    [Fact]
    public void Without_the_holder_program_the_read_fails_and_nothing_runs()
    {
        var monitor = new LimitsMonitor(Seams with { Which = _ => "/opt/codex", Holder = _ => (null, "no holder"), Run = (_, _, _, _) => throw new InvalidOperationException() },
            Home, () => [Root], _hurried.Add, () => null, work => work(), LogText.WriteLine);

        monitor.Tick();

        Assert.Equal(("error", "network"), Status(monitor));
        Assert.Contains("no holder", LogText.ToString(), StringComparison.Ordinal);
    }
}
