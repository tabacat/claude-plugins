using System.Globalization;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>
/// Time stamps of the state files (<c>now</c>, <c>iso</c>, <c>parse_iso</c>, <c>after</c>, <c>age_minutes</c> of
/// <c>aiflow_core.py</c>). Python is the source of truth: UTC with <c>+00:00</c>, whole seconds.
/// </summary>
public static partial class Time
{
    /// <summary><c>now()</c>: the current UTC time of <paramref name="clock"/> (default the system clock).</summary>
    public static DateTimeOffset Now(TimeProvider? clock = null) => (clock ?? TimeProvider.System).GetUtcNow();

    /// <summary><c>iso()</c>: now as <c>2026-12-13T20:45:00+00:00</c>.</summary>
    public static string Iso(TimeProvider? clock = null) => Iso(Now(clock));

    /// <summary><c>iso(t)</c>: <c>isoformat(timespec="seconds")</c> in the offset of <paramref name="t"/>.</summary>
    public static string Iso(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>
    /// <c>parse_iso</c>: <c>datetime.fromisoformat</c> with <c>Z</c> read as <c>+00:00</c>; a time without an offset is
    /// UTC; anything else is null.
    /// </summary>
    public static DateTimeOffset? ParseIso(string? s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return null;
        }

        var m = IsoPattern().Match(s.Replace("Z", "+00:00", StringComparison.Ordinal));
        if (!m.Success)
        {
            return null;
        }

        try
        {
            var date = new DateTime(Part(m, "y"), Part(m, "mo"), Part(m, "d"), Part(m, "h"), Part(m, "mi"), Part(m, "s"),
                DateTimeKind.Unspecified);
            if (m.Groups["f"].Success)
            {
                var fraction = m.Groups["f"].Value.PadRight(7, '0')[..7];
                date = date.AddTicks(long.Parse(fraction, CultureInfo.InvariantCulture));
            }

            var offset = TimeSpan.Zero;
            if (m.Groups["oh"].Success)
            {
                offset = new TimeSpan(Part(m, "oh"), Part(m, "om"), 0);
                if (m.Groups["os"].Value == "-")
                {
                    offset = -offset;
                }
            }

            return new DateTimeOffset(date, offset);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary><c>after(a, b)</c>: <paramref name="a"/> is later than <paramref name="b"/>; an empty <paramref name="b"/> is always earlier.</summary>
    public static bool After(string? a, string? b)
    {
        var ta = ParseIso(a);
        var tb = ParseIso(b);
        return ta is not null && (tb is null || ta > tb);
    }

    /// <summary><c>age_minutes</c>: minutes since <paramref name="s"/>; 1e9 when it is not a time.</summary>
    public static double AgeMinutes(string? s, TimeProvider? clock = null)
    {
        var t = ParseIso(s);
        return t is { } at ? (Now(clock) - at).TotalSeconds / 60 : 1e9;
    }

    private static int Part(Match m, string name) =>
        m.Groups[name].Success ? int.Parse(m.Groups[name].Value, CultureInfo.InvariantCulture) : 0;

    // What fromisoformat reads in the files: a date, optionally a time (T or space) with seconds, a fraction and an
    // offset (+HH:MM, +HHMM or +HH:MM:SS is not used by the engine).
    [GeneratedRegex(@"^(?<y>\d{4})-(?<mo>\d{2})-(?<d>\d{2})(?:[T ](?<h>\d{2})(?::(?<mi>\d{2})(?::(?<s>\d{2})(?:\.(?<f>\d{1,6}))?)?)?(?:(?<os>[+-])(?<oh>\d{2}):?(?<om>\d{2}))?)?$")]
    private static partial Regex IsoPattern();
}
