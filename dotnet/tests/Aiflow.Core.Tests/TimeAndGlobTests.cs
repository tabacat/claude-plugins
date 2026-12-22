namespace Aiflow.Core.Tests;

/// <summary><c>iso</c>, <c>parse_iso</c>, <c>after</c>, <c>age_minutes</c>, <c>glob_to_re</c>, <c>path_matches</c>.</summary>
public sealed class TimeAndGlobTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IsoHasWholeSecondsAndANumericOffset()
    {
        Assert.Equal("2026-12-13T12:00:00+00:00", Time.Iso(Noon.AddTicks(1234567)));
        Assert.Equal("2026-12-13T12:00:00+00:00", Time.Iso(new FixedClock(Noon)));
        Assert.Equal("2026-12-13T15:00:00+03:00", Time.Iso(Noon.ToOffset(TimeSpan.FromHours(3))));
    }

    [Fact]
    public void ParseIsoReadsZOffsetsAndNaiveTimeAsUtc()
    {
        Assert.Equal(Noon, Time.ParseIso("2026-12-13T12:00:00+00:00"));
        Assert.Equal(Noon, Time.ParseIso("2026-12-13T12:00:00Z"));
        Assert.Equal(Noon, Time.ParseIso("2026-12-13T12:00:00"));
        Assert.Equal(Noon, Time.ParseIso("2026-12-13T15:00:00+03:00"));
        Assert.Equal(Noon.AddTicks(1234560), Time.ParseIso("2026-12-13T12:00:00.123456+00:00"));
        Assert.Equal(Noon.AddHours(-12), Time.ParseIso("2026-12-13"));
        Assert.Null(Time.ParseIso(null));
        Assert.Null(Time.ParseIso(""));
        Assert.Null(Time.ParseIso("yesterday"));
        Assert.Null(Time.ParseIso("2026-13-40T00:00:00"));
    }

    [Fact]
    public void AfterAndAgeMinutes()
    {
        Assert.True(Time.After("2026-12-13T12:00:01Z", "2026-12-13T12:00:00Z"));
        Assert.False(Time.After("2026-12-13T12:00:00Z", "2026-12-13T12:00:00+00:00"));
        Assert.True(Time.After("2026-12-13T12:00:00Z", null));
        Assert.False(Time.After(null, "2026-12-13T12:00:00Z"));

        var clock = new FixedClock(Noon.AddMinutes(90));
        Assert.Equal(90, Time.AgeMinutes("2026-12-13T12:00:00+00:00", clock));
        Assert.Equal(1e9, Time.AgeMinutes("not a time", clock));
    }

    [Theory]
    [InlineData("src/Migrations/001.cs", "**/migrations/**", true)]
    [InlineData("migrations/001.sql", "**/migrations/**", true)]
    [InlineData(".github/workflows/ci.yml", ".github/**", true)]
    [InlineData("web/.env.local", "**/*.env*", true)]
    [InlineData("tsconfig.base.json", "tsconfig*.json", true)]
    [InlineData("src/tsconfig.json", "tsconfig*.json", false)]
    [InlineData(".\\design\\a.css", "design/**", true)]
    [InlineData("a/b.c", "a/?.c", true)]
    [InlineData("a/bb.c", "a/?.c", false)]
    [InlineData("a+b/x", "a+b/*", true)]
    public void PathMatchesGlobs(string path, string pattern, bool expected) =>
        Assert.Equal(expected, Globs.PathMatches(path, [pattern]));
}
