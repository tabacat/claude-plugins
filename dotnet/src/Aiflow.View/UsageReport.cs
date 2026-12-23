using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.View;

/// <summary>
/// The token usage of a period for the panel page «Расход»: one row per task and model, per designer and per reviewer model of a task and
/// per coordinator model of a project, with the totals of the tiles. A Claude message counts by its own time, so a task
/// that ran across the start of the period counts only its part inside it. The values are raw: the page formats them.
/// </summary>
public static class UsageReport
{
    /// <summary>The periods of the page: this week from Monday, the last 30 days, all time.</summary>
    public static IReadOnlyList<string> Periods { get; } = ["week", "month", "all"];

    private static readonly string[] Kinds = ["input", "output", "cache_read", "cache_write"];

    /// <summary>The period of a query value: an unknown or empty value is <c>week</c>.</summary>
    public static string Period(string? value) => value is not null && Periods.Contains(value) ? value : "week";

    /// <summary>
    /// The start of <paramref name="period"/> in the local zone of the clock: Monday 00:00 of the current week, 00:00 of
    /// the day 29 days ago (in UTC), or null for all time.
    /// </summary>
    public static DateTimeOffset? Since(string period, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        return Since(period, Time.Now(clock), clock.LocalTimeZone);
    }

    /// <summary>The start of <paramref name="period"/> at <paramref name="now"/> in <paramref name="zone"/>.</summary>
    public static DateTimeOffset? Since(string period, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        DateOnly? first = Period(period) switch
        {
            "week" => today.AddDays(-(((int)today.DayOfWeek + 6) % 7)),
            "month" => today.AddDays(-29),
            _ => null,
        };
        if (first is not { } day)
        {
            return null;
        }

        var midnight = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
    }

    /// <summary>
    /// The rows of one project for <paramref name="period"/>: <c>{tasks, unpriced}</c>. A task is there only with usage in
    /// the period. A Claude row has the price by the API prices (an unknown model is in <c>unpriced</c> and costs 0); a
    /// reviewer row keeps the positive cost its run reported and prices a run with cost 0 from its tokens by the table (<c>Prices.RunCost</c>); a run with no tokens costs 0.
    /// </summary>
    public static JsonObject Build(Store store, string period = "week", IReadOnlyList<JsonObject>? tasks = null,
        TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        var since = Since(period, clock);
        // a log not changed since the start of the period (with a day to spare for the zones) adds nothing
        var logsSince = since - TimeSpan.FromDays(1);
        var prices = Prices.Table();
        var unpriced = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);  // a resumed session copies the old one's history: a message counts once
        var rows = new List<Acc>();

        bool Inside(string? at) => since is null || (Time.ParseIso(at) is { } t && t >= since);

        void Session(Dictionary<string, Acc> byModel, string? sessionId, Func<string, Acc> make)
        {
            foreach (var (mid, message) in Transcripts.SessionMessages(sessionId, logsSince, clock))
            {
                if (!Inside(message.At) || !seen.Add(mid))
                {
                    continue;
                }

                var model = message.Model;
                var u = message.Usage();
                var cost = Prices.UsageCost(model, u, prices);
                if (cost is null)
                {
                    unpriced.Add(model);
                }

                if (!byModel.TryGetValue(model, out var acc))
                {
                    byModel[model] = acc = make(model);
                }

                acc.Add(u, cost ?? 0, 1);
            }
        }

        foreach (var t in tasks ?? store.Tasks())
        {
            var id = JsonRead.Str(t["id"]);
            var own = new Dictionary<string, Acc>(StringComparer.Ordinal);
            var design = new Dictionary<string, Acc>(StringComparer.Ordinal);
            foreach (var (role, list) in JsonRead.Or(t["sessions"], null) as JsonObject ?? [])
            {
                foreach (var e in (list as JsonArray ?? []).OfType<JsonObject>())
                {
                    if (role == DesignStage.Role)
                    {
                        Session(design, JsonRead.AsString(e["session_id"]), m => new Acc(id, Lang.L($"{id} · дизайн", $"{id} · design"), role, m));
                    }
                    else
                    {
                        Session(own, JsonRead.AsString(e["session_id"]), m => new Acc(id, id, "task", m));
                    }
                }
            }

            rows.AddRange(own.Values);
            rows.AddRange(design.Values);

            var review = new Dictionary<string, Acc>(StringComparer.Ordinal);
            foreach (var run in Usage.ReviewerRuns(store, id))
            {
                if (!Inside(JsonRead.AsString(run["at"])))
                {
                    continue;
                }

                var model = JsonRead.Truthy(run["model"]) ? JsonRead.Str(run["model"]) : "opencode";
                if (!review.TryGetValue(model, out var acc))
                {
                    review[model] = acc = new Acc(id, Lang.L($"{id} · ревью", $"{id} · review"), "reviewer", $"{model} · opencode");
                }

                // a reported cost is kept, a cost of 0 is priced from the tokens; its cycles are its steps
                acc.Add(run, Prices.RunCost(run, model, prices) ?? 0, Formats.Count(run["steps"]));
            }

            rows.AddRange(review.Values);
        }

        var coordinator = new Dictionary<string, Acc>(StringComparer.Ordinal);
        foreach (var sessionId in Usage.CoordinatorSessions(store).Select(p => p.Key))
        {
            Session(coordinator, sessionId, m => new Acc(null, Lang.L("координатор", "coordinator"), "coordinator", m));
        }

        rows.AddRange(coordinator.Values);

        return new JsonObject
        {
            ["tasks"] = new JsonArray([.. Sorted(rows.Select(r => r.ToJson()))]),
            ["unpriced"] = new JsonArray([.. TextTools.Sorted(unpriced).Select(m => (JsonNode?)m)]),
        };
    }

    /// <summary>
    /// The answer of <c>/api/usage</c>: the rows of every project (<paramref name="built"/>: key, name and the result of
    /// <see cref="Build"/>), the projects most expensive first, the totals of the tiles and the unpriced models of all.
    /// <paramref name="projects"/> is the list of the project filter.
    /// </summary>
    public static JsonObject Report(string period, DateTimeOffset? since, IEnumerable<(string Key, string Name)> projects,
        IEnumerable<(string Key, string Name, JsonObject Built)> built)
    {
        var unpriced = new SortedSet<string>(StringComparer.Ordinal);
        var all = new List<JsonObject>();
        var rows = new List<(double Cost, string Name, JsonObject Row)>();
        foreach (var (key, name, b) in built)
        {
            foreach (var u in b["unpriced"] as JsonArray ?? [])
            {
                unpriced.Add(JsonRead.Str(u));
            }

            var tasks = (b["tasks"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            if (tasks.Count == 0)
            {
                continue;
            }

            all.AddRange(tasks);
            var cost = tasks.Sum(t => JsonRead.Float(t["cost"]) ?? 0);
            rows.Add((cost, name, new JsonObject
            {
                ["project"] = key,
                ["name"] = name,
                ["tasks"] = new JsonArray([.. Sorted(tasks.Select(t => (JsonObject)t.DeepClone()))]),
            }));
        }

        return new JsonObject
        {
            ["period"] = Period(period),
            ["since"] = since is { } s ? Time.Iso(s) : null,
            ["projects"] = new JsonArray([.. projects.Select(p => (JsonNode?)new JsonObject { ["key"] = p.Key, ["name"] = p.Name })]),
            ["unpriced"] = new JsonArray([.. unpriced.Select(m => (JsonNode?)m)]),
            ["totals"] = Totals(all),
            ["rows"] = new JsonArray([.. rows.OrderByDescending(r => r.Cost).ThenBy(r => r.Name, StringComparer.Ordinal)
                .Select(r => (JsonNode?)r.Row)]),
        };
    }

    /// <summary>
    /// The totals of the tiles: Claude tokens (input + output + cache write of every row but the reviewer's), the same of
    /// the reviewer and how many reviewer rows, the token kinds, the cache share in percent (null without input) and the
    /// price.
    /// </summary>
    public static JsonObject Totals(IEnumerable<JsonObject> tasks)
    {
        long claude = 0, opencode = 0, reviews = 0;
        var sums = new long[Kinds.Length];
        double cost = 0;
        foreach (var t in tasks)
        {
            var tokens = Formats.Count(t["input"]) + Formats.Count(t["output"]) + Formats.Count(t["cache_write"]);
            if (JsonRead.Str(t["kind"]) == "reviewer")
            {
                opencode += tokens;
                reviews++;
            }
            else
            {
                claude += tokens;
            }

            for (var k = 0; k < Kinds.Length; k++)
            {
                sums[k] += Formats.Count(t[Kinds[k]]);
            }

            cost += JsonRead.Float(t["cost"]) ?? 0;
        }

        var denominator = sums[0] + sums[2] + sums[3];
        return new JsonObject
        {
            ["claude_tokens"] = claude,
            ["opencode_tokens"] = opencode,
            ["opencode_tasks"] = reviews,
            ["input"] = sums[0],
            ["output"] = sums[1],
            ["cache_read"] = sums[2],
            ["cache_write"] = sums[3],
            ["cache_percent"] = denominator > 0 ? (long)Math.Round(sums[2] * 100.0 / denominator, MidpointRounding.AwayFromZero) : null,
            ["cost"] = ExactNumbers.Round(cost, 4),
        };
    }

    // the most expensive first; the same price by label, so the order does not jump between two requests
    private static IEnumerable<JsonNode?> Sorted(IEnumerable<JsonObject> tasks) =>
        tasks.OrderByDescending(t => JsonRead.Float(t["cost"]) ?? 0).ThenBy(t => JsonRead.Str(t["label"]), StringComparer.Ordinal)
            .ThenBy(t => JsonRead.Str(t["model"]), StringComparer.Ordinal);

    private sealed class Acc(string? id, string label, string kind, string model)
    {
        private readonly long[] _sums = new long[Kinds.Length];
        private long _cycles;
        private double _cost;

        public void Add(JsonObject usage, double cost, long cycles)
        {
            for (var k = 0; k < Kinds.Length; k++)
            {
                _sums[k] += Formats.Count(usage[Kinds[k]]);
            }

            _cost += cost;
            _cycles += cycles;
        }

        public JsonObject ToJson() => new()
        {
            ["id"] = id,
            ["label"] = label,
            ["kind"] = kind,
            ["model"] = model,
            ["cycles"] = _cycles,
            ["input"] = _sums[0],
            ["output"] = _sums[1],
            ["cache_read"] = _sums[2],
            ["cache_write"] = _sums[3],
            ["cost"] = ExactNumbers.Round(_cost, 4),
        };
    }
}
