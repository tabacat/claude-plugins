using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.View.Tests;

/// <summary>The formatters of the status table and the statistics, and the helper of <c>test_cache_hit.Helper</c>.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class FormatsTests : ViewCase
{
    [Fact]
    public void WhenIsTheLocalTimeToday()
    {
        Assert.Equal("12:05", Formats.When("2026-12-14T09:05:00Z", Clock));  // 12:00 at +03:00 is now
        Assert.Equal("—", Formats.When(null, Clock));
        Assert.Equal("—", Formats.When("", Clock));
    }

    [Fact]
    public void WhenIsTheDayAndMonthThisYearAndTheYearAnotherYear()
    {
        Assert.Equal("03.06", Formats.When("2026-06-03T10:00:00Z", Clock));
        Assert.Equal("03.06.2025", Formats.When("2025-06-03T10:00:00Z", Clock));
    }

    [Fact]
    public void WhenUsesTheDayOfTheLocalZone()
    {
        // 22:00 UTC the day before is 01:00 of today at +03:00: a time, not a date
        Assert.Equal("01:00", Formats.When("2026-12-13T22:00:00Z", Clock));
        // 20:59 UTC the day before is 23:59 the day before at +03:00
        Assert.Equal("13.12", Formats.When("2026-12-13T20:59:00Z", Clock));
        // 20:59 UTC on New Year's Eve is still the old year at +03:00; a minute later it is the new one
        Assert.Equal("31.12.2025", Formats.When("2025-12-31T20:59:00Z", Clock));
        Assert.Equal("01.01", Formats.When("2025-12-31T21:00:00Z", Clock));
    }

    [Fact]
    public void TokensAreShort()
    {
        Assert.Equal("999", Formats.Tokens(999));
        Assert.Equal("1k", Formats.Tokens(1000));
        Assert.Equal("2k", Formats.Tokens(1500));  // 1.5 → half to even
        Assert.Equal("1.5M", Formats.Tokens(1_500_000));
        Assert.Equal("1.0M", Formats.Tokens(1_000_000));
    }

    [Fact]
    public void HoursAreMinutesHoursOrDays()
    {
        Assert.Equal("30 мин", Formats.Hours(0.5));
        Assert.Equal("3.0 ч", Formats.Hours(3));
        Assert.Equal("47.9 ч", Formats.Hours(47.9));
        Assert.Equal("2.0 дн", Formats.Hours(48));
        Assert.Equal("—", Formats.Hours(null));
    }

    [Fact]
    public void TheCacheShareSumsBeforeDividing()
    {
        // 100% on 10 tokens and 0% on 990 — together 1%, not 50%
        var text = Formats.Hit(J("""{"a": {"input": 0, "cache_read": 10, "cache_write": 0}, "b": {"input": 990, "cache_read": 0, "cache_write": 0}}"""));
        Assert.Equal("1.0%", text);
        Assert.Equal("—", Formats.Hit([]));
        Assert.Equal("—", Formats.Hit(null));
    }
}
