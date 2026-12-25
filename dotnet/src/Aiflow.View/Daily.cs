using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.View;

/// <summary>
/// The statistics by day for the panel charts. The day is the person's day in the local zone of the clock.
/// </summary>
public static class Daily
{
    public static IReadOnlyList<string> Roles { get; } = ["planner", "designer", "worker", "reviewer", "coordinator"];

    /// <summary>The token sums for the cache hit share: all, the Claude sessions, the reviewer.</summary>
    public static IReadOnlyList<string> Cache { get; } = ["cache", "cache_claude", "cache_reviewer"];

    private static readonly string[] CacheKinds = ["input", "cache_read", "cache_write"];

    /// <summary>The date in the local time of the clock (<c>2026-12-14</c>); null for no time.</summary>
    public static string? LocalDay(string? at, TimeProvider? clock = null)
    {
        if (Time.ParseIso(at) is not { } t)
        {
            return null;
        }

        var zone = (clock ?? TimeProvider.System).LocalTimeZone;
        return TimeZoneInfo.ConvertTime(t, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The statistics by day for the last <paramref name="days"/> days: tasks (created, finished, cancelled), the price
    /// and the tokens by role (planner, designer, worker, reviewer, coordinator). The price is by the API prices as in the token
    /// usage; the tokens are input + output + cache write, as on the board. <c>models</c> of a day has both by role and
    /// model, <c>finished_tasks</c> what each model used in each task finished in the period.
    /// </summary>
    public static JsonObject Build(Store store, int days = 30, IReadOnlyList<JsonObject>? tasks = null,
        TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        var zone = clock.LocalTimeZone;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Time.Now(clock), zone).DateTime);
        var first = today.AddDays(-(Math.Max(1, days) - 1));
        var dates = Enumerable.Range(0, today.DayNumber - first.DayNumber + 1)
            .Select(i => first.AddDays(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
        var rows = dates.ToDictionary(d => d, d => new Row(d), StringComparer.Ordinal);
        var prices = Prices.Table();
        var unpriced = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);  // a resumed session copies the old one's history: a message counts once

        // a log not changed since the start of the period (with a day to spare for the zones) adds nothing
        var midnight = first.ToDateTime(TimeOnly.MinValue);
        var since = new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)) - TimeSpan.FromDays(1);

        void Spend(string role, string? day, string model, JsonObject u, double? cost = null)
        {
            if (day is null || !rows.TryGetValue(day, out var r))
            {
                return;
            }

            if (cost is null)
            {
                cost = Prices.UsageCost(model, u, prices);
                if (cost is null)
                {
                    unpriced.Add(model);
                    cost = 0.0;
                }
            }

            var i = Roles.ToList().IndexOf(role);
            var tokens = Formats.Count(u["input"]) + Formats.Count(u["output"]) + Formats.Count(u["cache_write"]);
            r.Cost[i] += cost.Value;
            r.Tokens[i] += tokens;
            if (tokens > 0 || cost.Value > 0)
            {
                var key = (i, Usage.ModelName(model));
                var had = r.Models.GetValueOrDefault(key);
                r.Models[key] = (had.Tokens + tokens, had.Cost + cost.Value);
            }

            foreach (var part in (string[])["cache", role == "reviewer" ? "cache_reviewer" : "cache_claude"])
            {
                for (var k = 0; k < CacheKinds.Length; k++)
                {
                    r.Caches[part][k] += Formats.Count(u[CacheKinds[k]]);
                }
            }
        }

        void SpendSession(string role, string? sessionId)
        {
            foreach (var (mid, message) in Transcripts.SessionMessages(sessionId, since, clock))
            {
                if (seen.Add(mid))
                {
                    Spend(role, LocalDay(message.At, clock), message.Model, message.Usage());
                }
            }
        }

        var finished = new JsonArray();
        foreach (var t in tasks ?? store.Tasks())
        {
            var kind = JsonRead.AsString(t["kind"]);
            var talk = kind is not null && TaskStates.TalkKinds.Contains(kind);
            var state = JsonRead.AsString(t["state"]);
            var terminal = state is not null && TaskStates.Terminal.Contains(state);
            if (At(rows, LocalDay(JsonRead.AsString(t["created_at"]), clock)) is { } created && !talk)
            {
                created.Created++;
            }

            var end = (t["history"] as JsonArray ?? []).OfType<JsonObject>()
                .LastOrDefault(h => JsonRead.AsString(h["to"]) is { } to && TaskStates.Terminal.Contains(to))?["at"];
            var endAt = JsonRead.Truthy(end) ? JsonRead.AsString(end) : terminal ? JsonRead.AsString(t["state_at"]) : null;
            if (At(rows, LocalDay(endAt, clock)) is { } ended && terminal && !talk)
            {
                if (state == "cancelled")
                {
                    ended.Cancelled++;
                }
                else
                {
                    ended.Finished++;
                    finished.Add(FinishedTask(t, endAt!, prices));
                    foreach (var (role, n) in Usage.TaskTokensByRole(t))  // all the tokens of the task: on the day it ended
                    {
                        ended.FinishedTokens[role] += Formats.Count(n);
                    }
                }
            }

            // lines: on the day the PR was merged; a question or discussion whose PR is merged changed the code too
            var pl = JsonRead.Or(t["pr_lines"], null) as JsonObject ?? [];
            if (At(rows, LocalDay(JsonRead.AsString(pl["merged_at"]), clock)) is { } merged && SameValue(pl["pr"], t["pr"])
                && IsInt(pl["additions"]) is { } added && IsInt(pl["deletions"]) is { } deleted)
            {
                merged.Added += added;
                merged.Deleted += deleted;
                merged.Prs++;
                foreach (var part in LineKinds.All)  // a PR without the split counts only in the totals
                {
                    merged.AddedKinds[part] += IsInt(((pl["kinds"] as JsonObject)?[part] as JsonObject)?["added"]) ?? 0;
                }
            }

            foreach (var (role, list) in JsonRead.Or(t["sessions"], null) as JsonObject ?? [])
            {
                foreach (var e in (list as JsonArray ?? []).OfType<JsonObject>())
                {
                    SpendSession(role is "planner" or DesignStage.Role ? role : "worker", JsonRead.AsString(e["session_id"]));
                }
            }

            foreach (var run in Usage.ReviewerRuns(store, JsonRead.Str(t["id"])))
            {
                // a reported cost is kept; a cost of 0 (a subscription model) is priced from the tokens
                var model = JsonRead.Truthy(run["model"]) ? JsonRead.Str(run["model"]) : "opencode";
                var day = LocalDay(JsonRead.AsString(run["at"]), clock);
                var cost = Prices.RunCost(run, model, prices);
                if (cost is null && day is not null && rows.ContainsKey(day))
                {
                    unpriced.Add(model);
                }

                Spend("reviewer", day, model, run, cost ?? 0);
            }
        }

        foreach (var sessionId in Usage.CoordinatorSessions(store).Select(p => p.Key))
        {
            SpendSession("coordinator", sessionId);
        }

        var output = new JsonArray();
        foreach (var d in dates)
        {
            output.Add(rows[d].ToJson());
        }

        return new JsonObject
        {
            ["days"] = dates.Count,
            ["rows"] = output,
            ["unpriced"] = new JsonArray(TextTools.Sorted(unpriced).Select(m => (JsonNode?)m).ToArray()),
            ["finished_tasks"] = finished,
        };
    }

    // a finished task without its id and title: what each model used in each role
    private static JsonObject FinishedTask(JsonObject t, string at, IReadOnlyDictionary<string, Price> prices)
    {
        var roles = new JsonObject();
        var byModel = Usage.TaskByModel(t, prices);
        foreach (var role in Roles)
        {
            if (!byModel.TryGetValue(role, out var used))
            {
                continue;
            }

            var models = new JsonObject();
            foreach (var (model, use) in used)
            {
                models[model] = new JsonObject
                {
                    ["output"] = use.Output,
                    ["tokens"] = use.Tokens,
                    ["all_tokens"] = use.AllTokens,
                    ["cost"] = use.Cost is { } c ? JsonValue.Create(ExactNumbers.Round(c, 4)) : null,
                };
            }

            roles[role] = models;
        }

        return new JsonObject { ["at"] = at, ["models"] = roles };
    }

    private static Row? At(Dictionary<string, Row> rows, string? day) => day is not null && rows.TryGetValue(day, out var r) ? r : null;

    // two JSON values are the same: 7 equals 7.0, null equals null
    private static bool SameValue(JsonNode? a, JsonNode? b) =>
        a is null || b is null
            ? a is null && b is null
            : a is JsonValue x && b is JsonValue y && x.GetValueKind() == JsonValueKind.Number && y.GetValueKind() == JsonValueKind.Number
                ? JsonRead.Float(x) == JsonRead.Float(y)
                : JsonNode.DeepEquals(a, b);

    // the value of a JSON integer (not a float, not a bool), else null
    private static long? IsInt(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && long.TryParse(AiflowJson.NumberText(v), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;

    private sealed class Row(string date)
    {
        public long Created { get; set; }

        public long Finished { get; set; }

        public long Cancelled { get; set; }

        public double[] Cost { get; } = new double[Roles.Count];

        public long[] Tokens { get; } = new long[Roles.Count];

        public Dictionary<string, long> FinishedTokens { get; } = new() { ["planner"] = 0, ["designer"] = 0, ["worker"] = 0, ["reviewer"] = 0 };

        /// <summary>By the index of the role and the model.</summary>
        public Dictionary<(int Role, string Model), (long Tokens, double Cost)> Models { get; } = [];

        public Dictionary<string, long[]> Caches { get; } = Daily.Cache.ToDictionary(c => c, _ => new long[3]);

        public long Added { get; set; }

        public long Deleted { get; set; }

        public long Prs { get; set; }

        /// <summary>The added lines by <see cref="LineKinds"/>.</summary>
        public Dictionary<string, long> AddedKinds { get; } = LineKinds.All.ToDictionary(k => k, _ => 0L);

        public JsonObject ToJson()
        {
            var cost = new JsonObject();
            var tokens = new JsonObject();
            for (var i = 0; i < Roles.Count; i++)
            {
                cost[Roles[i]] = ExactNumbers.Round(Cost[i], 4);
                tokens[Roles[i]] = Tokens[i];
            }

            var finishedTokens = new JsonObject();
            foreach (var (role, n) in FinishedTokens)
            {
                finishedTokens[role] = n;
            }

            var models = new JsonObject();
            foreach (var ((i, model), (n, c)) in Models.OrderBy(p => p.Key.Role))
            {
                if (models[Roles[i]] is not JsonObject byModel)
                {
                    models[Roles[i]] = byModel = [];
                }

                byModel[model] = new JsonObject { ["tokens"] = n, ["cost"] = ExactNumbers.Round(c, 4) };
            }

            var row = new JsonObject
            {
                ["date"] = date,
                ["created"] = Created,
                ["finished"] = Finished,
                ["cancelled"] = Cancelled,
                ["cost"] = cost,
                ["tokens"] = tokens,
                ["finished_tokens"] = finishedTokens,
                ["models"] = models,
            };
            foreach (var part in Daily.Cache)
            {
                row[part] = new JsonObject
                {
                    ["input"] = Caches[part][0],
                    ["cache_read"] = Caches[part][1],
                    ["cache_write"] = Caches[part][2],
                };
            }

            var kinds = new JsonObject();
            foreach (var kind in LineKinds.All)
            {
                kinds[kind] = AddedKinds[kind];
            }

            row["lines"] = new JsonObject { ["added"] = Added, ["deleted"] = Deleted, ["prs"] = Prs, ["kinds"] = kinds };
            return row;
        }
    }
}
