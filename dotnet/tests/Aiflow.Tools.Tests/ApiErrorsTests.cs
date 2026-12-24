using System.Text.Json.Nodes;

namespace Aiflow.Tools.Tests;

/// <summary>The reset time of the usage limit and the API errors at the end of a session.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class ApiErrorsTests : IDisposable
{
    private readonly TempEnv _env = new();

    public void Dispose() => _env.Dispose();

    [Fact]
    public void ResetTimeWithoutADateIsTheNextOne()
    {
        var said = new DateTimeOffset(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 18, 50, 0, TimeSpan.Zero),
            ApiErrors.ResetTime("You've hit your limit · resets 1:50pm (America/New_York)", said));
        // 9am New York has passed at 15:00 UTC: tomorrow
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 14, 0, 0, TimeSpan.Zero), ApiErrors.ResetTime("resets 9am (America/New_York)", said));
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 17, 0, 0, TimeSpan.Zero), ApiErrors.ResetTime("resets 12pm (America/New_York)", said));
    }

    [Fact]
    public void ResetTimeWithADate()
    {
        var said = new DateTimeOffset(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);
        // more than a day ago in this year: the next year
        Assert.Equal(new DateTimeOffset(2027, 1, 3, 14, 0, 0, TimeSpan.Zero), ApiErrors.ResetTime("resets Jan 3, 9am (America/New_York)", said));
        // within the last day: this year
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 2, 0, 0, TimeSpan.Zero),
            ApiErrors.ResetTime("resets December 13 at 9pm (America/New_York)", said));
        // summer time in New York: UTC-4
        Assert.Equal(new DateTimeOffset(2027, 7, 1, 13, 30, 0, TimeSpan.Zero), ApiErrors.ResetTime("resets Jul 1, 9:30am (America/New_York)", said));
        Assert.Null(ApiErrors.ResetTime("resets Feb 30, 9am (America/New_York)", said));
    }

    [Fact]
    public void ResetTimeWithoutAKnownZoneIsLocal()
    {
        var said = new DateTimeOffset(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);
        var local = said.ToLocalTime();
        var expected = new DateTimeOffset(local.Year, local.Month, local.Day, 23, 0, 0, local.Offset);
        if (expected <= local)
        {
            expected = expected.AddDays(1);
        }

        Assert.Equal(expected.ToUniversalTime(), ApiErrors.ResetTime("resets 11pm (Nowhere/Land)", said));
        Assert.Equal(expected.ToUniversalTime(), ApiErrors.ResetTime("Limit reached, resets 11 PM", said));
        Assert.Null(ApiErrors.ResetTime("limit reached", said));
        Assert.Null(ApiErrors.ResetTime(null, said));
    }

    [Fact]
    public void LimitAtTheEndOfTheSession()
    {
        Write("s1", Turn("user", "go"), Error("rate_limit", 429, "You've hit your limit · resets 1:50pm (America/New_York)"));
        var hit = ApiErrors.LimitError("s1")!;
        Assert.Equal("2026-12-14T15:00:00+00:00", hit.At);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 18, 50, 0, TimeSpan.Zero), hit.Reset);
        Assert.Null(ApiErrors.TransientApiError("s1"));
    }

    [Fact]
    public void TransientErrorAtTheEndOfTheSession()
    {
        Write("s2", Turn("user", "go"), Error("unknown", null, "API Error: Connection error."));
        Assert.Null(ApiErrors.LimitError("s2"));
        Assert.Equal("""{"text": "API Error: Connection error.", "at": "2026-12-14T15:00:00+00:00"}""",
            AiflowJson.Line(ApiErrors.TransientApiError("s2")));

        Write("s3", Error("invalid_request", 500, "bad gateway"));
        Assert.NotNull(ApiErrors.TransientApiError("s3"));

        Write("s4", Error("invalid_request", 400, "prompt is too long"));
        Assert.Null(ApiErrors.TransientApiError("s4"));
        Assert.Equal("""{"error": "invalid_request", "status": 400, "text": "prompt is too long", "at": "2026-12-14T15:00:00+00:00"}""",
            AiflowJson.Line(ApiErrors.LastApiError("s4")));
    }

    [Fact]
    public void ARefusedConnectionIsTransientWithoutAnErrorName()
    {
        const string Text = "API Error: Connection refused — a firewall or proxy may be blocking it (ECONNREFUSED)";
        Write("s7", Turn("user", "go"), Error(null, null, Text));
        Assert.NotNull(ApiErrors.TransientApiError("s7"));
    }

    [Fact]
    public void ALaterTurnOrANormalEndIsNoError()
    {
        Write("s5", Error("rate_limit", 429, "resets 9am"), Turn("user", "continue"));
        Assert.Null(ApiErrors.LastApiError("s5"));
        Write("s6", Turn("user", "go"), Turn("assistant", "done"));
        Assert.Null(ApiErrors.LastApiError("s6"));
        Assert.Null(ApiErrors.LastApiError("none"));
    }

    private void Write(string sid, params string[] lines) => _env.Transcript(sid + ".jsonl", string.Join("\n", lines) + "\n");

    private static string Turn(string who, string text) => AiflowJson.Line(new JsonObject
    {
        ["type"] = who,
        ["timestamp"] = "2026-12-14T14:59:00Z",
        ["message"] = new JsonObject { ["role"] = who, ["content"] = text },
    });

    private static string Error(string? error, int? status, string text) => AiflowJson.Line(new JsonObject
    {
        ["type"] = "assistant",
        ["timestamp"] = "2026-12-14T15:00:00.000Z",
        ["isApiErrorMessage"] = true,
        ["error"] = error,
        ["apiErrorStatus"] = status,
        ["message"] = new JsonObject
        {
            ["role"] = "assistant",
            ["model"] = "<synthetic>",
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        },
    });
}
