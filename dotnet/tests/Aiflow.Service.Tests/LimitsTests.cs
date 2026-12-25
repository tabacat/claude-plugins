using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Limits;

namespace Aiflow.Service.Tests;

/// <summary>The opencode usage endpoint: a fixed answer or a failure; records each request and its Authorization header.</summary>
public sealed class FakeUsageHttp : HttpMessageHandler
{
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    public string Body { get; set; } = "{}";

    /// <summary>The request fails as a refused connection.</summary>
    public bool Down { get; set; }

    /// <summary>The request ends as the timeout of HttpClient ends it.</summary>
    public bool TimedOut { get; set; }

    /// <summary>The <c>retry-after</c> of the answer, null: none.</summary>
    public TimeSpan? RetryAfter { get; set; }

    public List<(string Url, string? Authorization)> Requests { get; } = [];

    /// <summary>The headers of the last request, one <c>name: value</c> line each.</summary>
    public string LastHeaders { get; private set; } = string.Empty;

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString()));
        LastHeaders = string.Join("\n", request.Headers.Select(h => $"{h.Key}: {string.Join(" ", h.Value)}"));
        if (Down)
        {
            throw new HttpRequestException("connection refused");
        }

        if (TimedOut)
        {
            throw new TaskCanceledException("the request timed out", new TimeoutException());
        }

        var response = new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
        if (RetryAfter is { } wait)
        {
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(wait);
        }

        return response;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(Send(request, cancellationToken));
}

/// <summary>The window states against the clock: idle, out, high, pace, ok, the target and the run-out time.</summary>
public sealed class LimitStatesTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    // a 5-hour window half gone: elapsed 0.5, target 50
    private static JsonObject Half(double used, bool limited = false, int warn = 90) =>
        LimitStates.Window("five_hour", new LimitWindowData("five_hour", used, Now.AddHours(2.5), limited), Now, warn);

    private static DateTimeOffset? At(JsonNode? node) => Time.ParseIso(JsonRead.AsString(node));

    [Fact]
    public void Use_behind_the_window_is_ok_with_the_target_and_no_run_out_time()
    {
        var w = Half(20);

        Assert.Equal(("ok", 50, 0.5), (JsonRead.AsString(w["state"]), (int)w["target_percent"]!, (double)w["elapsed"]!));
        Assert.Equal(Now.AddHours(-2.5), At(w["started_at"]));
        Assert.Equal(Now.AddHours(2.5), At(w["resets_at"]));
        Assert.Equal(18000, (long)w["window_seconds"]!);
        Assert.Null(w["runs_out_at"]);
    }

    [Fact]
    public void Use_ahead_of_the_window_is_pace_with_the_time_it_runs_out()
    {
        var w = Half(60);

        // 40 % left at 120 % of the window per window: 5 h × 40 / 120 = 100 min
        Assert.Equal("pace", JsonRead.AsString(w["state"]));
        Assert.Equal(Now.AddMinutes(100), At(w["runs_out_at"]));
    }

    [Fact]
    public void Use_a_little_ahead_is_still_ok_but_shows_when_it_would_run_out()
    {
        var w = Half(52); // rate 104 %, but within target + 3

        Assert.Equal("ok", JsonRead.AsString(w["state"]));
        Assert.NotNull(At(w["runs_out_at"]));
    }

    [Fact]
    public void Threshold_and_the_end_of_the_limit()
    {
        Assert.Equal("high", JsonRead.AsString(Half(92)["state"]));
        Assert.Equal("pace", JsonRead.AsString(Half(92, warn: 95)["state"]));
        Assert.Null(Half(92)["runs_out_at"]);
        Assert.Equal("out", JsonRead.AsString(Half(100)["state"]));
        Assert.Equal("out", JsonRead.AsString(Half(40, limited: true)["state"]));
    }

    [Fact]
    public void Lowest_threshold_of_80_marks_high_earlier()
    {
        Assert.Equal("high", JsonRead.AsString(Half(82, warn: 80)["state"]));
        Assert.Equal("pace", JsonRead.AsString(Half(82)["state"]));
    }

    [Fact]
    public void Window_not_started_or_past_its_reset_is_idle_and_a_missing_one_has_no_data()
    {
        var passed = LimitStates.Window("five_hour", new LimitWindowData("five_hour", 80, Now.AddMinutes(-1)), Now, 90);
        var fresh = LimitStates.Window("week", new LimitWindowData("week", 0, Now.AddDays(7), NotStarted: true), Now, 90);
        var none = LimitStates.Window("week", null, Now, 90);

        Assert.Equal(("idle", "0"), (JsonRead.AsString(passed["state"]), passed["used_percent"]!.ToJsonString()));
        Assert.Null(passed["resets_at"]);
        Assert.Equal("idle", JsonRead.AsString(fresh["state"]));
        Assert.Equal("no_data", JsonRead.AsString(none["state"]));
        Assert.Null(none["used_percent"]);
    }

    [Fact]
    public void Month_is_the_billing_month_that_ends_at_the_reset()
    {
        Assert.Equal(TimeSpan.FromDays(28), LimitStates.Length("month", new DateTimeOffset(2026, 3, 15, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal(TimeSpan.FromDays(7), LimitStates.Length("week", null));
    }

    [Fact]
    public void Provider_state_is_the_worst_window_and_none_without_windows()
    {
        var p = new ProviderData("claude", "Claude", null, "claude_code", "ok", null, Now,
            [new LimitWindowData("five_hour", 10, Now.AddHours(2.5)), new LimitWindowData("week", 93, Now.AddDays(1))]);
        var empty = new ProviderData("claude", "Claude", null, "claude_code", "no_data", LimitReasons.NoSnapshot, null, []);

        var limits = LimitStates.Limits([p, empty], Now, 90);
        var providers = (JsonArray)limits["providers"]!;

        Assert.Equal(90, (int)limits["warn_percent"]!);
        Assert.Equal("high", JsonRead.AsString(providers[0]!["state"]));
        Assert.Equal(["five_hour", "week"], ((JsonArray)providers[0]!["windows"]!).Select(w => JsonRead.AsString(w!["id"])));
        Assert.Null(providers[1]!["state"]);
        Assert.NotNull(JsonRead.AsString(providers[1]!["note"]));
        Assert.Equal(3, ((JsonArray)LimitStates.Provider(OpencodeUsage.NoKey(), Now, 90)["windows"]!).Count);
    }
}

/// <summary>The Claude snapshot: the windows of the holder sessions brought into one file, and the file read back.</summary>
public sealed class ClaudeSnapshotTests : ServiceCase
{
    private void Write(JsonNode? rateLimits) =>
        AiflowJson.Write(ClaudeSnapshot.PathOf(Home), new JsonObject { ["captured_at"] = Time.Iso(Clock.Now), ["rate_limits"] = rateLimits });

    [Fact]
    public void No_file_and_the_marker_have_no_data_with_their_reason()
    {
        Assert.Equal(("no_data", LimitReasons.NoSnapshot), (ClaudeSnapshot.Read(Home).Status, ClaudeSnapshot.Read(Home).Reason));

        Write(null);

        var marker = ClaudeSnapshot.Read(Home);
        Assert.Equal(("no_data", LimitReasons.NoSubscription, Clock.Now), (marker.Status, marker.Reason, marker.FetchedAt));
    }

    [Fact]
    public void Windows_come_with_the_reset_of_unix_seconds()
    {
        var reset = Clock.Now.AddHours(3);
        Write(new JsonObject
        {
            ["five_hour"] = new JsonObject { ["used_percentage"] = 41.5, ["resets_at"] = reset.ToUnixTimeSeconds() },
            ["seven_day"] = new JsonObject { ["used_percentage"] = 12, ["resets_at"] = reset.AddDays(2).ToUnixTimeSeconds() },
        });

        var p = ClaudeSnapshot.Read(Home);

        Assert.Equal(("ok", "claude_code"), (p.Status, p.Source));
        Assert.Equal(new[] { ("five_hour", 41.5, reset), ("week", 12.0, reset.AddDays(2)) },
            p.Windows.Select(w => (w.Id, w.UsedPercent, w.ResetsAt!.Value)));
    }

    [Fact]
    public void Damaged_file_is_an_error()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ClaudeSnapshot.PathOf(Home))!);
        File.WriteAllText(ClaudeSnapshot.PathOf(Home), "{not json");

        Assert.Equal(("error", LimitReasons.BadResponse), (ClaudeSnapshot.Read(Home).Status, ClaudeSnapshot.Read(Home).Reason));
    }

    [Theory]
    [InlineData("1e300")]
    [InlineData("-5")]
    [InlineData("\"NaN\"")]
    [InlineData("\"Infinity\"")]
    public void Reset_outside_the_calendar_is_an_error_not_an_exception(string resetsAt)
    {
        Write(new JsonObject
        {
            ["five_hour"] = new JsonObject { ["used_percentage"] = 10, ["resets_at"] = JsonNode.Parse(resetsAt) },
        });

        Assert.Equal(("error", LimitReasons.BadResponse), (ClaudeSnapshot.Read(Home).Status, ClaudeSnapshot.Read(Home).Reason));
    }

    [Fact]
    public void Missing_window_is_left_out_and_shows_no_data()
    {
        Write(new JsonObject
        {
            ["five_hour"] = new JsonObject { ["used_percentage"] = 10, ["resets_at"] = Clock.Now.AddHours(1).ToUnixTimeSeconds() },
        });

        var p = ClaudeSnapshot.Read(Home);
        var windows = (JsonArray)LimitStates.Provider(p, Clock.Now, 90)["windows"]!;

        Assert.Equal("five_hour", Assert.Single(p.Windows).Id);
        Assert.Equal(["ok", "no_data"], windows.Select(w => JsonRead.AsString(w!["state"])));
    }

    // a record as the holder of Claude writes it; without a time: the adapter of an older version
    private static JsonObject Record(DateTimeOffset? at, params (string Key, double Percent, long Reset)[] windows)
    {
        var state = new JsonObject
        {
            ["rate_limits"] = new JsonObject(windows.Select(w => KeyValuePair.Create(w.Key,
            (JsonNode?)new JsonObject { ["percent"] = w.Percent, ["resets_at"] = w.Reset })))
        };
        if (at is { } t)
        {
            state["rate_limits_at"] = t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        }

        return new JsonObject { ["tool"] = "claude", ["adapter_state"] = state };
    }

    private (string Id, double Used, long? Reset)[] InFile() =>
        [.. ClaudeSnapshot.Read(Home).Windows.Select(w => (w.Id, w.UsedPercent, w.ResetsAt?.ToUnixTimeSeconds()))];

    [Fact]
    public void Windows_of_all_claude_sessions_come_together_the_newest_last()
    {
        var reset = Clock.Now.AddHours(3).ToUnixTimeSeconds();
        var week = Clock.Now.AddDays(3).ToUnixTimeSeconds();
        var other = Record(Clock.Now.AddMinutes(9), ("five_hour", 99, reset));
        other["tool"] = "codex";
        var reviewer = Record(Clock.Now.AddMinutes(2), ("five_hour", 41.5, reset));
        reviewer["launch_fixed"] = true;

        ClaudeSnapshot.Take(Home, [reviewer, Record(Clock.Now, ("five_hour", 40, reset), ("seven_day", 12, week)),
            Record(null, ("five_hour", 80, reset)), other, new JsonObject { ["tool"] = "claude" }]);

        Assert.Equal([("five_hour", 41.5, reset), ("week", 12.0, week)], InFile()); // the week stays from the older one
        Assert.Equal(("ok", Clock.Now.AddMinutes(2)), (ClaudeSnapshot.Read(Home).Status, ClaudeSnapshot.Read(Home).FetchedAt));
    }

    [Fact]
    public void Redeemed_limit_reset_lowers_the_week_though_its_reset_time_stays()
    {
        var week = Clock.Now.AddDays(4).ToUnixTimeSeconds();
        void Take(int minutes, double percent) =>
            ClaudeSnapshot.Take(Home, [Record(Clock.Now.AddMinutes(minutes), ("seven_day", percent, week))]);

        Take(0, 62);
        Take(30, 1);
        Assert.Equal(("week", 1.0, (long?)week), Assert.Single(InFile()));
        Take(20, 62); // a session that last answered before the reset
        Assert.Equal(1, Assert.Single(InFile()).Used);
        Take(40, 2);
        Assert.Equal(2, Assert.Single(InFile()).Used);
    }

    [Fact]
    public void Small_dip_within_a_window_and_a_stale_window_change_nothing()
    {
        var reset = Clock.Now.AddHours(1).ToUnixTimeSeconds();
        void Take(int minutes, double percent, long resetsAt) =>
            ClaudeSnapshot.Take(Home, [Record(Clock.Now.AddMinutes(minutes), ("five_hour", percent, resetsAt))]);

        Take(0, 40, reset);
        Take(1, 37, reset + 20); // the same window, seen by a session that had not seen the 40
        Assert.Equal(40, Assert.Single(InFile()).Used);
        Take(2, 90, reset - 5 * 3600); // the previous window
        Assert.Equal(40, Assert.Single(InFile()).Used);
        Take(-5, 95, reset); // a record older than the file
        Assert.Equal(40, Assert.Single(InFile()).Used);
        Take(3, 2, reset + 5 * 3600); // the next window
        Assert.Equal(("five_hour", 2.0, (long?)(reset + 5 * 3600)), Assert.Single(InFile()));
        Take(4, 1, 0); // a window that has not started has no reset time
        Assert.Equal(("five_hour", 1.0, (long?)null), Assert.Single(InFile()));
    }

    [Fact]
    public void Snapshot_is_written_only_when_it_changes_and_replaces_a_damaged_file_and_a_marker()
    {
        var record = Record(Clock.Now.AddMilliseconds(700), ("five_hour", 12, Clock.Now.AddHours(1).ToUnixTimeSeconds()));
        ClaudeSnapshot.Take(Home, []);
        Assert.False(File.Exists(ClaudeSnapshot.PathOf(Home)));

        ClaudeSnapshot.Take(Home, [record]);
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(ClaudeSnapshot.PathOf(Home), old);
        ClaudeSnapshot.Take(Home, [record]);
        Assert.Equal(old, File.GetLastWriteTimeUtc(ClaudeSnapshot.PathOf(Home)));

        File.WriteAllText(ClaudeSnapshot.PathOf(Home), "{not json");
        ClaudeSnapshot.Take(Home, [record]);
        Assert.Equal(12, Assert.Single(InFile()).Used);
        AiflowJson.Write(ClaudeSnapshot.PathOf(Home), new JsonObject { ["captured_at"] = Time.Iso(Clock.Now.AddDays(1)), ["rate_limits"] = null });
        ClaudeSnapshot.Take(Home, [record]);
        Assert.Equal(12, Assert.Single(InFile()).Used);
    }
}

/// <summary>The opencode Go usage request and its answers.</summary>
public sealed class OpencodeUsageTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private static string Usage(int rolling, DateTimeOffset rollingReset, string status = "ok") => AiflowJson.Line(new JsonObject
    {
        ["usage"] = new JsonObject
        {
            ["rolling"] = new JsonObject { ["status"] = status, ["percent"] = rolling, ["resetsAt"] = Time.Iso(rollingReset) },
            ["weekly"] = new JsonObject { ["status"] = "ok", ["percent"] = 30, ["resetsAt"] = Time.Iso(Now.AddDays(3)) },
            ["monthly"] = new JsonObject { ["status"] = "ok", ["percent"] = 10, ["resetsAt"] = Time.Iso(Now.AddDays(20)) },
        },
    });

    [Fact]
    public void Answer_gives_three_windows_and_the_key_goes_as_bearer()
    {
        var http = new FakeUsageHttp { Body = Usage(45, Now.AddHours(2), "rate-limited") };

        var p = OpencodeUsage.Fetch("sk-test", http, Now, null);

        Assert.Equal((OpencodeUsage.Url, "Bearer sk-test"), Assert.Single(http.Requests));
        Assert.Equal(("ok", (string?)null, "Go", Now), (p.Status, p.Reason, p.Plan, p.FetchedAt!.Value));
        Assert.Equal(["five_hour", "week", "month"], p.Windows.Select(w => w.Id));
        Assert.True(p.Windows[0].RateLimited);
        Assert.Equal(45, p.Windows[0].UsedPercent);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "{}", LimitReasons.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, "{}", LimitReasons.NotCovered)]
    [InlineData(HttpStatusCode.InternalServerError, "{}", LimitReasons.BadResponse)]
    [InlineData(HttpStatusCode.OK, "{\"usage\": {}}", LimitReasons.BadResponse)]
    [InlineData(HttpStatusCode.OK, "<html>", LimitReasons.BadResponse)]
    public void Refusals_and_unreadable_answers_are_errors_with_their_reason(HttpStatusCode status, string body, string reason)
    {
        var p = OpencodeUsage.Fetch("sk-test", new FakeUsageHttp { Status = status, Body = body }, Now, null);

        Assert.Equal(("error", reason), (p.Status, p.Reason));
        Assert.Empty(p.Windows);
    }

    [Fact]
    public void Error_keeps_the_last_windows_and_their_time()
    {
        var last = OpencodeUsage.Parse(Usage(45, Now.AddHours(2)), Now.AddMinutes(-5), null)!;

        var p = OpencodeUsage.Fetch("sk-test", new FakeUsageHttp { Down = true }, Now, last);

        Assert.Equal(("error", LimitReasons.Network, Now.AddMinutes(-5)), (p.Status, p.Reason, p.FetchedAt!.Value));
        Assert.Equal(last.Windows, p.Windows);
    }

    [Fact]
    public void Timeout_is_a_network_error_and_the_client_waits_ten_seconds()
    {
        var http = new FakeUsageHttp { TimedOut = true };

        var p = OpencodeUsage.Fetch("sk-test", http, Now, null);

        Assert.Equal(("error", LimitReasons.Network), (p.Status, p.Reason));
        Assert.Equal(TimeSpan.FromSeconds(10), OpencodeUsage.Timeout);
    }

    [Fact]
    public void Zero_with_a_full_window_ahead_has_not_started_unless_it_showed_use_before()
    {
        var full = OpencodeUsage.Parse(Usage(0, Now.AddHours(5).AddSeconds(30)), Now, null)!;
        var running = OpencodeUsage.Parse(Usage(0, Now.AddHours(2)), Now, null)!;
        var before = new ProviderData("opencode", "opencode", "Go", "opencode_api", "ok", null, Now,
            [new LimitWindowData("five_hour", 3, Now.AddHours(5).AddSeconds(30))]);
        var again = OpencodeUsage.Parse(Usage(0, Now.AddHours(5).AddSeconds(30)), Now, before)!;

        Assert.True(full.Windows[0].NotStarted);
        Assert.False(running.Windows[0].NotStarted);
        Assert.False(again.Windows[0].NotStarted);
        Assert.False(full.Windows[1].NotStarted); // 30 % used
    }
}

/// <summary>The Claude usage endpoint: the login file, the request, its answers; the merge with the snapshot.</summary>
public sealed class ClaudeUsageTests : ServiceCase
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private static string Usage(double fiveHour, DateTimeOffset reset) => AiflowJson.Line(new JsonObject
    {
        ["five_hour"] = new JsonObject { ["utilization"] = fiveHour, ["resets_at"] = Time.Iso(reset) },
        ["seven_day"] = null,
    });

    [Fact]
    public void Answer_gives_the_windows_and_the_token_goes_as_bearer_with_the_oauth_headers()
    {
        var http = new FakeUsageHttp { Body = Usage(37.5, Now.AddHours(2)) };

        var answer = ClaudeUsage.Fetch("tok-1", http);

        Assert.Equal((ClaudeUsage.Url, "Bearer tok-1"), Assert.Single(http.Requests));
        Assert.Contains("anthropic-beta: oauth-2025-04-20", http.LastHeaders, StringComparison.Ordinal);
        Assert.Contains("User-Agent: claude-cli/", http.LastHeaders, StringComparison.Ordinal);
        Assert.Equal((ClaudeUsage.Outcome.Ok, (string?)null), (answer.Outcome, answer.Reason));
        var w = Assert.Single(answer.Windows); // the null week is left out
        Assert.Equal(("five_hour", 37.5, Now.AddHours(2)), (w.Id, w.UsedPercent, w.ResetsAt!.Value));
    }

    [Fact]
    public void Window_without_a_reset_has_not_started_and_a_body_that_is_not_the_usage_is_refused()
    {
        var idle = ClaudeUsage.Parse("""{"five_hour": {"utilization": 0, "resets_at": null}, "seven_day": {"utilization": 4, "resets_at": null}}""");

        Assert.Equal([("five_hour", (DateTimeOffset?)null), ("week", null)], idle!.Select(w => (w.Id, w.ResetsAt)));
        Assert.Null(ClaudeUsage.Parse("<html>"));
        Assert.Null(ClaudeUsage.Parse("{}"));
        Assert.Null(ClaudeUsage.Parse("""{"five_hour": {"utilization": "a lot"}}"""));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ClaudeUsage.Outcome.NoLogin, LimitReasons.NoLogin)]
    [InlineData(HttpStatusCode.Forbidden, ClaudeUsage.Outcome.NoLogin, LimitReasons.NoLogin)]
    [InlineData(HttpStatusCode.TooManyRequests, ClaudeUsage.Outcome.RateLimited, LimitReasons.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, ClaudeUsage.Outcome.Failed, LimitReasons.BadResponse)]
    public void Refusals_have_their_outcome_and_reason(HttpStatusCode status, ClaudeUsage.Outcome outcome, string reason)
    {
        var answer = ClaudeUsage.Fetch("tok-1", new FakeUsageHttp { Status = status });

        Assert.Equal((outcome, reason, (int)status), (answer.Outcome, answer.Reason, answer.Status!.Value));
        Assert.Empty(answer.Windows);
    }

    [Fact]
    public void Retry_after_of_a_429_is_kept_and_a_dead_network_is_a_network_failure()
    {
        var limited = ClaudeUsage.Fetch("tok-1", new FakeUsageHttp { Status = HttpStatusCode.TooManyRequests, RetryAfter = TimeSpan.FromSeconds(90) });
        var down = ClaudeUsage.Fetch("tok-1", new FakeUsageHttp { Down = true });

        Assert.Equal(TimeSpan.FromSeconds(90), limited.RetryAfter);
        Assert.Equal((ClaudeUsage.Outcome.Failed, LimitReasons.Network), (down.Outcome, down.Reason));
    }

    [Fact]
    public void Login_comes_from_the_credentials_file_and_never_shows_the_token()
    {
        var dir = Path.Combine(Project.Tmp, "claude-config");
        Directory.CreateDirectory(dir);
        Assert.Null(ClaudeUsage.ReadLogin(dir));

        File.WriteAllText(ClaudeUsage.CredentialsPath(dir), "{broken");
        Assert.Null(ClaudeUsage.ReadLogin(dir));

        AiflowJson.Write(ClaudeUsage.CredentialsPath(dir), new JsonObject
        {
            ["claudeAiOauth"] = new JsonObject { ["accessToken"] = "tok-secret", ["expiresAt"] = Now.ToUnixTimeMilliseconds() },
        });
        var login = ClaudeUsage.ReadLogin(dir)!;

        Assert.Equal(("tok-secret", Now), (login.Token, login.ExpiresAt!.Value));
        Assert.DoesNotContain("tok-secret", login.ToString(), StringComparison.Ordinal);
        Assert.Equal(".claude", Path.GetFileName(ClaudeUsage.ConfigDir(_ => null)));
        Assert.Equal("cfg", ClaudeUsage.ConfigDir(name => name == "CLAUDE_CONFIG_DIR" ? "cfg" : null));
    }

    [Fact]
    public void Later_reset_wins_whatever_the_capture_time_and_the_same_window_takes_the_larger_use()
    {
        var reset = Now.AddHours(2);
        var snapOld = new LimitWindowData("five_hour", 90, reset.AddHours(-5)); // the window before
        var poll = new LimitWindowData("five_hour", 20, reset);
        var snapSame = new LimitWindowData("five_hour", 25, reset.AddSeconds(30));

        Assert.Same(poll, LimitsMonitor.Choose(snapOld, Now, poll, Now.AddMinutes(-4))!.Value.Window);
        var same = LimitsMonitor.Choose(snapSame, Now.AddMinutes(-1), poll, Now)!.Value;
        Assert.Equal((25.0, reset), (same.Window.UsedPercent, same.Window.ResetsAt!.Value)); // the poll's reset, the larger use
        Assert.Same(snapSame, same.Source);
        Assert.Null(LimitsMonitor.Choose(null, Now, null, Now));
    }

    [Fact]
    public void After_a_redeemed_reset_the_newer_capture_wins_from_either_source()
    {
        var full = new LimitWindowData("week", 62, Now.AddDays(4));
        var empty = new LimitWindowData("week", 1, Now.AddDays(4));

        Assert.Same(empty, LimitsMonitor.Choose(full, Now.AddMinutes(-5), empty, Now)!.Value.Window);
        Assert.Same(empty, LimitsMonitor.Choose(empty, Now, full, Now.AddMinutes(-5))!.Value.Window);
        Assert.Equal(62, LimitsMonitor.Choose(empty, Now.AddMinutes(-5), full, Now)!.Value.Window.UsedPercent);
    }

    [Fact]
    public void Merge_shows_the_api_source_when_a_poll_window_is_shown_and_why_the_poll_gave_none()
    {
        var reset = Now.AddHours(2);
        var snapshot = new ProviderData("claude", "Claude", null, ClaudeSnapshot.Source, "ok", null, Now.AddMinutes(-10),
            [new LimitWindowData("five_hour", 10, reset)]);
        var poll = new ProviderData("claude", "Claude", null, ClaudeSnapshot.ApiSource, "ok", null, Now,
            [new LimitWindowData("five_hour", 30, reset), new LimitWindowData("week", 5, Now.AddDays(3))]);
        var none = new ProviderData("claude", "Claude", null, ClaudeSnapshot.Source, "no_data", LimitReasons.NoSnapshot, null, []);

        var merged = LimitsMonitor.Merge(snapshot, poll, null);
        var failing = LimitsMonitor.Merge(snapshot, poll, LimitReasons.Network);
        var noLogin = LimitsMonitor.Merge(none, null, LimitReasons.NoLogin);

        Assert.Equal((ClaudeSnapshot.ApiSource, "ok"), (merged.Source, merged.Status));
        Assert.Equal([30.0, 5.0], merged.Windows.Select(w => w.UsedPercent));
        Assert.Equal(("error", LimitReasons.Network, 2), (failing.Status, failing.Reason, failing.Windows.Count)); // last data stay
        Assert.Equal((ClaudeSnapshot.Source, LimitReasons.NoLogin), (noLogin.Source, noLogin.Reason));
        Assert.Equal(ClaudeSnapshot.Source, LimitsMonitor.Merge(snapshot, null, LimitReasons.NoLogin).Source); // statusline data stay
    }
}

/// <summary>The settings of the whole machine and the opencode key file.</summary>
public sealed class GlobalSettingsTests : ServiceCase
{
    [Fact]
    public void Defaults_without_a_file_and_for_invalid_values()
    {
        Assert.Equal(new GlobalSettings.Values("panel", true, 90, true, "pause", true), GlobalSettings.Read());

        AiflowJson.Write(GlobalSettings.ConfigPath(), new JsonObject
        {
            ["session_open"] = "window",
            ["limits_warn_percent"] = 85,
            ["console_keep_tabs"] = "yes",
            ["desktop_notify"] = false,
        });

        Assert.Equal(new GlobalSettings.Values("panel", true, 90, true, "pause", false), GlobalSettings.Read());
    }

    [Fact]
    public void Set_checks_the_value_and_keeps_the_other_keys()
    {
        AiflowJson.Write(GlobalSettings.ConfigPath(), new JsonObject { ["projects"] = new JsonArray("x") });

        Assert.NotNull(GlobalSettings.Set(GlobalSettings.LimitsWarnPercent, 85));
        Assert.NotNull(GlobalSettings.Set(GlobalSettings.LimitsWarnPercent, "90"));
        Assert.NotNull(GlobalSettings.Set(GlobalSettings.SessionOpen, "window"));
        Assert.NotNull(GlobalSettings.Set(GlobalSettings.LimitsOnExhausted, "stop"));
        Assert.NotNull(GlobalSettings.Set(GlobalSettings.LimitsPaceNotify, "true"));
        Assert.NotNull(GlobalSettings.Set("desktop_notify", false));
        Assert.Null(GlobalSettings.Set(GlobalSettings.LimitsWarnPercent, 95.0));
        Assert.Null(GlobalSettings.Set(GlobalSettings.SessionOpen, "terminal"));
        Assert.Null(GlobalSettings.Set(GlobalSettings.ConsoleKeepTabs, false));
        Assert.Null(GlobalSettings.Set(GlobalSettings.LimitsPaceNotify, false));
        Assert.Null(GlobalSettings.Set(GlobalSettings.LimitsOnExhausted, "ask"));
        Assert.NotNull(GlobalSettings.Set(GlobalSettings.ClaudeUsagePoll, "off"));
        Assert.True(GlobalSettings.Read().ClaudeUsagePoll); // absent: on

        Assert.Equal(new GlobalSettings.Values("terminal", false, 95, false, "ask", true), GlobalSettings.Read());
        Assert.Null(GlobalSettings.Set(GlobalSettings.ClaudeUsagePoll, false));
        Assert.False(GlobalSettings.Read().ClaudeUsagePoll);
        Assert.Null(GlobalSettings.Set(GlobalSettings.ClaudeUsagePoll, true));
        Assert.Equal(
            """{"projects": ["x"], "limits_warn_percent": 95, "session_open": "terminal", "console_keep_tabs": false, "limits_pace_notify": false, "limits_on_exhausted": "ask", "claude_usage_poll": true}""",
            AiflowJson.Line(AiflowJson.Read(GlobalSettings.ConfigPath())));
    }

    [Fact]
    public void Set_leaves_a_damaged_config_as_it_is()
    {
        File.WriteAllText(GlobalSettings.ConfigPath(), "{\"projects\": [");

        Assert.NotNull(GlobalSettings.Set(GlobalSettings.SessionOpen, "terminal"));
        Assert.Equal("{\"projects\": [", File.ReadAllText(GlobalSettings.ConfigPath()));
    }

    [Fact]
    public void Key_lives_in_its_own_file_and_an_empty_key_deletes_it()
    {
        Assert.False(GlobalSettings.KeySet());

        GlobalSettings.WriteKey("  sk-secret\n");

        Assert.Equal("sk-secret", GlobalSettings.ReadKey());
        Assert.Equal(Path.Combine(Home, "opencode-go.key"), GlobalSettings.KeyPath());
        Assert.False(File.Exists(GlobalSettings.ConfigPath()));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(GlobalSettings.KeyPath()));
        }

        GlobalSettings.WriteKey(string.Empty);

        Assert.False(File.Exists(GlobalSettings.KeyPath()));
        Assert.Null(GlobalSettings.ReadKey());
    }
}

/// <summary>The monitor of the service: the fetch cadence, the notifications once per state and the pause of the queues.</summary>
public sealed class LimitsMonitorTests : ServiceCase
{
    private readonly FakeUsageHttp _http = new();
    private readonly List<string> _hurried = [];
    private readonly List<Action> _deferred = [];

    /// <summary>The fetch runs at once, unless <see cref="Defer"/>: then it waits in <see cref="_deferred"/>.</summary>
    private bool Defer { get; set; }

    private LimitsMonitor Monitor(params string[] roots) => new(Seams with { LimitsHttp = () => _http }, Home,
        () => roots.Length > 0 ? roots : [Root], _hurried.Add,
        () => "aiflow://panel", work =>
        {
            if (Defer)
            {
                _deferred.Add(work);
            }
            else
            {
                work();
            }
        }, LogText.WriteLine);

    private void Snapshot(double fiveHour, DateTimeOffset reset) => AiflowJson.Write(ClaudeSnapshot.PathOf(Home), new JsonObject
    {
        ["captured_at"] = Time.Iso(Clock.Now),
        ["rate_limits"] = new JsonObject
        {
            ["five_hour"] = new JsonObject { ["used_percentage"] = fiveHour, ["resets_at"] = reset.ToUnixTimeSeconds() },
        },
    });

    private string Usage(int percent) => AiflowJson.Line(new JsonObject
    {
        ["usage"] = new JsonObject
        {
            ["rolling"] = new JsonObject { ["status"] = "ok", ["percent"] = percent, ["resetsAt"] = Time.Iso(Clock.Now.AddHours(2)) },
        },
    });

    [Fact]
    public void Limits_of_the_panel_come_from_the_session_records()
    {
        Assert.Null(GlobalSettings.Set(GlobalSettings.ClaudeUsagePoll, false));
        var monitor = Monitor();
        Aiflow.Tools.Sessions.HostedSessions.Write(new JsonObject
        {
            ["sid"] = "claude-1a2b3c4d",
            ["tool"] = "claude",
            ["adapter_state"] = new JsonObject
            {
                ["rate_limits"] = new JsonObject
                {
                    ["five_hour"] = new JsonObject { ["percent"] = 33.5, ["resets_at"] = Clock.Now.AddHours(2).ToUnixTimeSeconds() },
                },
                ["rate_limits_at"] = Time.Iso(Clock.Now),
            },
        });

        monitor.Tick();

        var claude = Provider(monitor.Limits(), "claude");
        Assert.Equal(("claude_code", "ok"), (JsonRead.AsString(claude["source"]), JsonRead.AsString(claude["status"])));
        Assert.Equal(33.5, (double)claude["windows"]![0]!["used_percent"]!);
    }

    private List<JsonObject> Commands() => Taken(Store);

    private static JsonObject Provider(JsonNode? limits, string id) =>
        (JsonObject)((JsonArray)limits!["providers"]!).Single(p => JsonRead.AsString(p!["id"]) == id)!;

    private List<string> Texts() => [.. Shown.SelectMany(b => b).Select(t => t.Text)];

    [Fact]
    public void Exhausted_claude_limit_notifies_once_and_pauses_every_project_until_the_reset()
    {
        var reset = Clock.Now.AddMinutes(40);
        Snapshot(100, reset);
        using var other = new Testing.TempProject();
        var monitor = Monitor(Root, other.Root);

        monitor.Tick();
        monitor.Tick();

        var text = Assert.Single(Texts());
        Assert.Contains("Claude", text, StringComparison.Ordinal);
        Assert.Contains("пауз", text, StringComparison.Ordinal);
        foreach (var store in new[] { Store, other.Store })
        {
            var command = Assert.Single(Taken(store));
            Assert.Equal(("limit_pause", reset), (JsonRead.AsString(command["cmd"]), Time.ParseIso(JsonRead.AsString(command["until"]))!.Value));
        }

        Assert.Equal([Root, other.Root], _hurried);
    }

    [Fact]
    public void Ask_notifies_without_a_pause_and_desktop_notify_off_pauses_without_a_notification()
    {
        Snapshot(100, Clock.Now.AddMinutes(40));
        Assert.Null(GlobalSettings.Set(GlobalSettings.LimitsOnExhausted, "ask"));

        Monitor().Tick();

        Assert.DoesNotContain("пауз", Assert.Single(Texts()), StringComparison.Ordinal);
        Assert.Empty(Commands());

        Shown.Clear();
        Assert.Null(GlobalSettings.Set(GlobalSettings.LimitsOnExhausted, "pause"));
        var cfg = (JsonObject)AiflowJson.Read(GlobalSettings.ConfigPath())!;
        cfg["desktop_notify"] = false;
        AiflowJson.Write(GlobalSettings.ConfigPath(), cfg);

        Monitor().Tick();

        Assert.Empty(Shown);
        Assert.Single(Commands());
    }

    private static JsonArray Holds(LimitsMonitor monitor) => (JsonArray)monitor.Limits()!["holds"]!;

    [Fact]
    public void Threshold_of_the_pause_holds_the_subscription_once_and_shows_who_waits()
    {
        Assert.Null(GlobalSettings.SetApproval("claude", "five_hour", 80));
        Snapshot(92, Clock.Now.AddHours(1)); // over the warning too: one notification for both
        using var other = new Testing.TempProject();
        var monitor = Monitor(Root, other.Root);
        Assert.Empty(Holds(monitor));

        monitor.Tick();
        monitor.Tick();
        foreach (var (store, id, state) in new[] { (Store, "a", "new"), (other.Store, "b", "in_progress"), (other.Store, "c", "done") })
        {
            store.SaveTask(new JsonObject { ["id"] = id, ["state"] = state, ["limit_hold"] = new JsonObject { ["provider"] = "claude" } });
        }

        Clock.Now += TimeSpan.FromHours(3); // the window has reset, a new monitor is a restart of the service
        monitor = Monitor(Root, other.Root);
        monitor.Tick();

        var toast = Assert.Single(Shown.SelectMany(b => b));
        Assert.True(toast.Loud);
        Assert.Contains("92% лимита 5 часов", toast.Text, StringComparison.Ordinal);
        Assert.Contains("разрешения", toast.Text, StringComparison.Ordinal);
        var hold = Assert.Single(Holds(monitor))!;
        Assert.Equal(("claude", "Claude", 2), (JsonRead.AsString(hold["provider"]), JsonRead.AsString(hold["name"]), (int)hold["waiting"]!));
        var window = Assert.Single((JsonArray)hold["windows"]!)!;
        Assert.Equal(("five_hour", 92.0, 80), (JsonRead.AsString(window["id"]), (double)window["used_percent"]!, (int)window["threshold_percent"]!));
        Assert.Empty(Commands()); // no pause of the queue

        monitor.Allow("claude", ["five_hour"]);
        Assert.Empty(Holds(monitor));
        Assert.Equal([Root, other.Root], _hurried);
    }

    [Fact]
    public void Hold_without_desktop_notifications_is_silent_and_an_off_threshold_ends_it()
    {
        AiflowJson.Write(GlobalSettings.ConfigPath(), new JsonObject { ["desktop_notify"] = false });
        Assert.Null(GlobalSettings.SetApproval("claude", "five_hour", 80));
        Snapshot(85, Clock.Now.AddHours(1));
        var monitor = Monitor();

        monitor.Tick();
        Assert.Empty(Shown);
        Assert.Single(Holds(monitor));

        Assert.Null(GlobalSettings.SetApproval("claude", "five_hour", null));
        monitor.Tick();
        Assert.Empty(Holds(monitor));
    }

    [Fact]
    public void High_use_notifies_and_pace_only_when_it_is_on()
    {
        Snapshot(70, Clock.Now.AddHours(2.5)); // half the window, 70 %: pace
        Assert.Null(GlobalSettings.Set(GlobalSettings.LimitsPaceNotify, false));
        var monitor = Monitor();

        monitor.Tick();
        Assert.Empty(Shown);

        Assert.Null(GlobalSettings.Set(GlobalSettings.LimitsPaceNotify, true));
        monitor.Tick();
        Assert.Single(Texts());

        Snapshot(95, Clock.Now.AddHours(2.5));
        File.SetLastWriteTimeUtc(ClaudeSnapshot.PathOf(Home), DateTime.UtcNow.AddMinutes(1)); // a new snapshot
        monitor.Tick();
        Assert.Equal(2, Texts().Count);
        Assert.Contains("95%", Texts()[1], StringComparison.Ordinal);
        Assert.Empty(Commands());
    }

    [Fact]
    public void Opencode_is_fetched_at_most_every_five_minutes_and_at_once_after_a_key_change()
    {
        _http.Body = Usage(25);
        var monitor = Monitor();
        Assert.Equal(LimitReasons.NoKey, JsonRead.AsString(Provider(monitor.Limits(), "opencode")["reason"]));

        GlobalSettings.WriteKey("sk-test");
        monitor.Tick();
        monitor.Tick();
        Clock.Now += TimeSpan.FromMinutes(4);
        monitor.Tick();

        Assert.Single(_http.Requests);
        var opencode = Provider(monitor.Limits(), "opencode");
        Assert.Equal(("ok", "ok"), (JsonRead.AsString(opencode["status"]), JsonRead.AsString(opencode["state"])));

        Clock.Now += TimeSpan.FromMinutes(1);
        monitor.Tick();
        monitor.KeyChanged();
        Assert.Equal(3, _http.Requests.Count);

        Assert.Equal("ok", JsonRead.AsString(Provider(monitor.Refresh(), "opencode")["status"]));
        Assert.Equal(4, _http.Requests.Count);

        GlobalSettings.WriteKey(string.Empty);
        monitor.KeyChanged();
        Assert.Equal(LimitReasons.NoKey, JsonRead.AsString(Provider(monitor.Limits(), "opencode")["reason"]));
        Assert.DoesNotContain("sk-test", AiflowJson.Line(monitor.Limits()), StringComparison.Ordinal);
    }

    [Fact]
    public void Two_fetches_never_run_at_the_same_time()
    {
        _http.Body = Usage(25);
        GlobalSettings.WriteKey("sk-test");
        Defer = true;
        var monitor = Monitor();

        monitor.Tick();
        Clock.Now += TimeSpan.FromMinutes(6);
        monitor.Tick();
        monitor.Refresh();

        var started = Assert.Single(_deferred);
        Assert.Empty(_http.Requests);
        var waiting = Provider(monitor.Limits(), "opencode");
        Assert.Equal("no_data", JsonRead.AsString(waiting["status"]));
        Assert.Null(waiting["reason"]);

        started();

        Assert.Single(_http.Requests);
        Assert.Equal("ok", JsonRead.AsString(Provider(monitor.Limits(), "opencode")["status"]));
    }

    [Fact]
    public void Answer_of_the_old_key_is_dropped_and_the_new_key_is_fetched_when_it_ends()
    {
        _http.Body = Usage(25);
        GlobalSettings.WriteKey("sk-old");
        Defer = true;
        var monitor = Monitor();
        monitor.Tick();

        GlobalSettings.WriteKey("sk-new");
        monitor.KeyChanged();
        Assert.Single(_deferred); // one fetch at a time

        _deferred[0]();

        Assert.Equal("no_data", JsonRead.AsString(Provider(monitor.Limits(), "opencode")["status"]));
        Assert.Equal(2, _deferred.Count);

        _deferred[1]();

        Assert.Equal(["Bearer sk-old", "Bearer sk-new"], _http.Requests.Select(r => r.Authorization));
        Assert.Equal("ok", JsonRead.AsString(Provider(monitor.Limits(), "opencode")["status"]));
    }

    [Fact]
    public void States_are_computed_on_each_read_against_the_clock_not_at_the_snapshot()
    {
        Snapshot(60, Clock.Now.AddHours(2.5));
        var monitor = Monitor();

        var early = (JsonObject)Provider(monitor.Limits(), "claude")["windows"]![0]!;
        Clock.Now += TimeSpan.FromHours(2);
        var late = (JsonObject)Provider(monitor.Limits(), "claude")["windows"]![0]!;

        Assert.Equal(("pace", 50, 0.5), (JsonRead.AsString(early["state"]), (int)early["target_percent"]!, (double)early["elapsed"]!));
        Assert.NotNull(early["runs_out_at"]);
        Assert.Equal(("ok", 90, 0.9), (JsonRead.AsString(late["state"]), (int)late["target_percent"]!, (double)late["elapsed"]!));
        Assert.Null(late["runs_out_at"]);

        Clock.Now += TimeSpan.FromHours(1); // past the reset
        Assert.Equal("idle", JsonRead.AsString(Provider(monitor.Limits(), "claude")["windows"]![0]!["state"]));
    }

    [Fact]
    public void Garbage_snapshot_neither_stops_the_monitor_nor_throws()
    {
        AiflowJson.Write(ClaudeSnapshot.PathOf(Home), new JsonObject
        {
            ["captured_at"] = Time.Iso(Clock.Now),
            ["rate_limits"] = new JsonObject { ["five_hour"] = new JsonObject { ["used_percentage"] = 50, ["resets_at"] = 1e300 } },
        });

        var monitor = Monitor();
        monitor.Tick();

        Assert.Equal("error", JsonRead.AsString(Provider(monitor.Limits(), "claude")["status"]));
    }

    [Fact]
    public void Failed_fetch_shows_the_reason_and_keeps_the_last_data()
    {
        _http.Body = Usage(25);
        GlobalSettings.WriteKey("sk-test");
        var monitor = Monitor();
        monitor.Tick();

        _http.Status = HttpStatusCode.Unauthorized;
        monitor.Refresh();

        var opencode = Provider(monitor.Limits(), "opencode");
        Assert.Equal(("error", LimitReasons.Unauthorized), (JsonRead.AsString(opencode["status"]), JsonRead.AsString(opencode["reason"])));
        Assert.Equal(25.0, (double)opencode["windows"]![0]!["used_percent"]!);
        Assert.DoesNotContain("sk-test", LogText.ToString(), StringComparison.Ordinal);
    }

    private string ClaudeConfig => Path.Combine(Project.Tmp, "claude-config");

    private void Login(string token = "tok-secret", double expiresInHours = 1)
    {
        Directory.CreateDirectory(ClaudeConfig);
        var path = ClaudeUsage.CredentialsPath(ClaudeConfig);
        AiflowJson.Write(path, new JsonObject
        {
            ["claudeAiOauth"] = new JsonObject
            {
                ["accessToken"] = token,
                ["expiresAt"] = Clock.Now.AddHours(expiresInHours).ToUnixTimeMilliseconds(),
            },
        });
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(_logins++)); // each login is a new file
    }

    private int _logins;

    private static string ClaudeBody(double fiveHour, DateTimeOffset reset) => AiflowJson.Line(new JsonObject
    {
        ["five_hour"] = new JsonObject { ["utilization"] = fiveHour, ["resets_at"] = Time.Iso(reset) },
        ["seven_day"] = null,
    });

    private static JsonObject FiveHour(JsonObject claude) => (JsonObject)claude["windows"]![0]!;

    [Fact]
    public void Claude_is_polled_every_five_minutes_and_at_once_on_a_refresh_and_its_newer_value_is_shown()
    {
        var reset = Clock.Now.AddHours(2.5);
        Snapshot(10, reset);
        Login();
        _http.Body = ClaudeBody(30, reset);
        var monitor = Monitor();

        monitor.Tick();
        Clock.Now += TimeSpan.FromMinutes(4);
        monitor.Tick();

        Assert.Equal((ClaudeUsage.Url, "Bearer tok-secret"), Assert.Single(_http.Requests));
        var claude = Provider(monitor.Limits(), "claude");
        Assert.Equal((ClaudeSnapshot.ApiSource, "ok", 30.0),
            (JsonRead.AsString(claude["source"]), JsonRead.AsString(claude["status"]), (double)FiveHour(claude)["used_percent"]!));

        Clock.Now += TimeSpan.FromMinutes(1);
        monitor.Tick();
        monitor.Refresh();
        Assert.Equal(3, _http.Requests.Count);
        Assert.DoesNotContain("tok-secret", AiflowJson.Line(monitor.Limits()), StringComparison.Ordinal);
        Assert.DoesNotContain("tok-secret", LogText.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Redeemed_reset_is_shown_and_a_limit_used_up_again_notifies_and_pauses_again()
    {
        var reset = Clock.Now.AddHours(2.5);
        Login();
        _http.Body = ClaudeBody(100, reset);
        var monitor = Monitor();
        monitor.Tick();
        Assert.Single(Texts());
        Assert.Single(Commands());

        Clock.Now += TimeSpan.FromMinutes(5);
        _http.Body = ClaudeBody(0, reset);
        monitor.Tick();
        var shown = FiveHour(Provider(monitor.Limits(), "claude"));
        Assert.Equal(("ok", 0.0, reset),
            (JsonRead.AsString(shown["state"]), (double)shown["used_percent"]!, Time.ParseIso(JsonRead.AsString(shown["resets_at"]))!.Value));

        Clock.Now += TimeSpan.FromMinutes(5);
        _http.Body = ClaudeBody(100, reset);
        monitor.Tick();
        monitor.Tick();
        Assert.Equal(2, Texts().Count);
        Assert.Equal("limit_pause", JsonRead.AsString(Assert.Single(Commands())["cmd"]));
    }

    [Fact]
    public void Redeemed_reset_ends_the_permission_of_its_window()
    {
        Assert.Null(GlobalSettings.SetApproval("claude", "five_hour", 80));
        var reset = Clock.Now.AddHours(2.5);
        Login();
        _http.Body = ClaudeBody(85, reset);
        var monitor = Monitor();
        monitor.Tick();
        monitor.Allow("claude", ["five_hour"]);
        monitor.Tick();
        Assert.Empty(Holds(monitor));

        foreach (var used in new[] { 0, 85 })
        {
            Clock.Now += TimeSpan.FromMinutes(5);
            _http.Body = ClaudeBody(used, reset);
            monitor.Tick();
            Assert.Equal(used == 0 ? 0 : 1, Holds(monitor).Count);
        }
    }

    [Fact]
    public void Small_dip_is_not_shown_and_a_stale_snapshot_does_not_beat_the_poll()
    {
        var reset = Clock.Now.AddHours(2.5);
        Login();
        _http.Body = ClaudeBody(40, reset);
        var monitor = Monitor();
        monitor.Tick();

        Snapshot(90, reset.AddHours(-5)); // the window before, captured later
        File.SetLastWriteTimeUtc(ClaudeSnapshot.PathOf(Home), DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(40.0, (double)FiveHour(Provider(monitor.Limits(), "claude"))["used_percent"]!);

        Clock.Now += TimeSpan.FromMinutes(5);
        _http.Body = ClaudeBody(35, reset.AddSeconds(20)); // the same window, a lower answer
        monitor.Tick();
        Assert.Equal(40.0, (double)FiveHour(Provider(monitor.Limits(), "claude"))["used_percent"]!);

        Clock.Now += TimeSpan.FromMinutes(5);
        _http.Body = ClaudeBody(2, reset.AddHours(5)); // the next window
        monitor.Tick();
        Assert.Equal(2.0, (double)FiveHour(Provider(monitor.Limits(), "claude"))["used_percent"]!);
    }

    [Fact]
    public void Refused_login_stops_the_poll_until_the_credentials_change_and_keeps_the_statusline_data()
    {
        var reset = Clock.Now.AddHours(2.5);
        Snapshot(10, reset);
        Login();
        _http.Status = HttpStatusCode.Unauthorized;
        var monitor = Monitor();

        monitor.Tick();
        Clock.Now += TimeSpan.FromMinutes(10);
        monitor.Tick();
        monitor.Refresh();

        Assert.Single(_http.Requests);
        var claude = Provider(monitor.Limits(), "claude");
        Assert.Equal((ClaudeSnapshot.Source, 10.0), (JsonRead.AsString(claude["source"]), (double)FiveHour(claude)["used_percent"]!));

        _http.Status = HttpStatusCode.OK;
        _http.Body = ClaudeBody(20, reset);
        Login("tok-new");
        monitor.Refresh();

        Assert.Equal("Bearer tok-new", _http.Requests[^1].Authorization);
        Assert.Equal(20.0, (double)FiveHour(Provider(monitor.Limits(), "claude"))["used_percent"]!);
    }

    [Fact]
    public void Expired_token_or_no_login_makes_no_request()
    {
        var monitor = Monitor();
        monitor.Tick();
        Assert.Equal(LimitReasons.NoLogin, JsonRead.AsString(Provider(monitor.Limits(), "claude")["reason"]));

        Login(expiresInHours: -1);
        monitor.Refresh();

        Assert.Empty(_http.Requests);
    }

    [Fact]
    public void Too_many_requests_waits_the_retry_after_else_doubles_up_to_thirty_minutes()
    {
        Login(expiresInHours: 24);
        _http.Status = HttpStatusCode.TooManyRequests;
        var monitor = Monitor();
        monitor.Tick();

        // minutes until the next request
        int Wait()
        {
            var before = _http.Requests.Count;
            var minutes = 0;
            while (_http.Requests.Count == before && minutes < 60)
            {
                Clock.Now += TimeSpan.FromMinutes(1);
                minutes++;
                monitor.Tick();
            }

            return minutes;
        }

        Assert.Equal([10, 20, 30, 30], [Wait(), Wait(), Wait(), Wait()]);
        Assert.Equal(LimitReasons.RateLimited, JsonRead.AsString(Provider(monitor.Limits(), "claude")["reason"]));

        _http.RetryAfter = TimeSpan.FromMinutes(12);
        Wait(); // this answer asks for 12 minutes
        Clock.Now += TimeSpan.FromMinutes(11);
        monitor.Refresh(); // a refresh does not break the wait
        var count = _http.Requests.Count;
        Assert.Equal(1, Wait());
        Assert.Equal(count + 1, _http.Requests.Count);
    }

    [Fact]
    public void Poll_off_makes_no_request_and_shows_the_statusline_only()
    {
        Snapshot(10, Clock.Now.AddHours(2.5));
        Login();
        Assert.Null(GlobalSettings.Set(GlobalSettings.ClaudeUsagePoll, false));
        var monitor = Monitor();

        monitor.Tick();
        monitor.Refresh();

        Assert.Empty(_http.Requests);
        Assert.Equal(ClaudeSnapshot.Source, JsonRead.AsString(Provider(monitor.Limits(), "claude")["source"]));
    }

    [Fact]
    public void Two_claude_polls_never_run_at_the_same_time()
    {
        Login();
        _http.Body = ClaudeBody(30, Clock.Now.AddHours(2));
        Defer = true;
        var monitor = Monitor();

        monitor.Tick();
        Clock.Now += TimeSpan.FromMinutes(6);
        monitor.Tick();

        Assert.Single(_deferred)();
        Assert.Single(_http.Requests);
    }
}
