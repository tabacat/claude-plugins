using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.View;

/// <summary>
/// The short texts of the status table and the statistics (<c>fmt_when</c>, <c>fmt_tokens</c>, <c>fmt_hit</c>,
/// <c>fmt_hours</c> of <c>aiflow_view.py</c>). The local zone and "now" come from the <see cref="TimeProvider"/>.
/// </summary>
public static class Formats
{
    /// <summary>
    /// <c>fmt_when</c>: a date for the status table in local time: today the time, else the day and month (and the
    /// year when it is not this one); <c>—</c> for no time.
    /// </summary>
    public static string When(string? s, TimeProvider? clock = null)
    {
        if (Time.ParseIso(s) is not { } at)
        {
            return "—";
        }

        clock ??= TimeProvider.System;
        var d = TimeZoneInfo.ConvertTime(at, clock.LocalTimeZone);
        var today = TimeZoneInfo.ConvertTime(Time.Now(clock), clock.LocalTimeZone);
        if (d.Date == today.Date)
        {
            return d.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        return d.ToString(d.Year == today.Year ? "dd.MM" : "dd.MM.yyyy", CultureInfo.InvariantCulture);
    }

    /// <summary><c>fmt_tokens</c>: <c>999</c>, <c>1k</c>, <c>1.5M</c>.</summary>
    public static string Tokens(long n) =>
        n >= 1_000_000 ? ExactNumbers.Fixed(n / 1_000_000.0, 1) + "M"
        : n >= 1000 ? ExactNumbers.Fixed(n / 1000.0, 0) + "k"
        : n.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// <c>fmt_hit</c>: the share of cache hits by the usage (a dictionary by model): the sums first, then the
    /// division; no input is <c>—</c>.
    /// </summary>
    public static string Hit(JsonObject? models)
    {
        var total = new JsonObject();
        foreach (var k in (string[])["input", "cache_read", "cache_write"])
        {
            long sum = 0;
            foreach (var (_, node) in models ?? [])
            {
                if (node is JsonObject u)
                {
                    sum += Count(u[k]);
                }
            }

            total[k] = sum;
        }

        return Usage.CacheHitRate(total) is { } rate ? ExactNumbers.Fixed(rate, 1) + "%" : "—";
    }

    /// <summary><c>fmt_hours</c>: minutes below an hour, hours below 48, days after that.</summary>
    public static string Hours(double? h)
    {
        if (h is not { } hours)
        {
            return "—";
        }

        if (hours < 1)
        {
            var minutes = ExactNumbers.Fixed(hours * 60, 0);
            return Lang.L($"{minutes} мин", $"{minutes} min");
        }

        if (hours < 48)
        {
            var text = ExactNumbers.Fixed(hours, 1);
            return Lang.L($"{text} ч", $"{text} h");
        }

        var days = ExactNumbers.Fixed(hours / 24, 1);
        return Lang.L($"{days} дн", $"{days} d");
    }

    /// <summary><c>int(x or 0)</c> of a JSON value; a value Python cannot convert (never written by the engine) is 0.</summary>
    internal static long Count(JsonNode? node) => JsonRead.Truthy(node) ? JsonRead.Int(node) ?? 0 : 0;
}
