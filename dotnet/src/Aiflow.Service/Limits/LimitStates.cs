using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Limits;

/// <summary>
/// The <c>limits</c> object of <c>/api/state</c>, computed from what the sources gave against the current clock, so a
/// stale snapshot still shows the right elapsed share and a passed reset as <c>idle</c>.
/// <code>
/// limits: { warn_percent, providers: [ {
///   id: "claude"|"opencode"|"codex", name, plan: string|null, source: "claude_code"|"claude_api"|"opencode_api"|"codex_app_server",
///   status: "ok"|"no_data"|"error", reason: null|"no_snapshot"|"no_subscription"|"no_key"|"unauthorized"|"not_covered"|"network"|"bad_response"|"no_login"|"rate_limited"|"no_limits"|"unavailable",
///   note: string|null (localized), fetched_at: ISO|null, state: worst window state among ok/pace/high/out, or null,
///   windows: [ { id: "five_hour"|"week"|"month", state: "no_data"|"idle"|"ok"|"pace"|"high"|"out",
///     used_percent: 0..100|null, resets_at: ISO|null, window_seconds, started_at: ISO|null,
///     elapsed: 0..1|null, target_percent: int|null, runs_out_at: ISO|null } ] } ],
///   holds: [ { provider, name, at, windows: [ { id, used_percent, threshold_percent, resets_at } ], waiting } ] }
/// </code>
/// Codex is there only while it is enabled and found, and after a read only with the windows that its plan has.
/// <c>holds</c> (added by <see cref="LimitsMonitor"/>): the subscriptions that wait for the permission of the user
/// (<see cref="LimitHolds"/>), with the use at their thresholds; <c>waiting</c>: the tasks of all projects that stand.
/// <c>idle</c>: the window has not started (a Claude window whose reset passed restarts with the next request; an
/// opencode window not started at the fetch); it shows used 0 and no times. <c>out</c>: used ≥ 100 or the source says
/// rate-limited; <c>high</c>: used ≥ the warning threshold; <c>pace</c>: the use runs ahead of the window (used / elapsed
/// &gt; 100 and used &gt; target + 3); else <c>ok</c>. <c>runs_out_at</c>: when the use at its rate reaches 100 %, only
/// in <c>ok</c> / <c>pace</c>, rounded to the minute.
/// </summary>
public static class LimitStates
{
    /// <summary>The window ids of a provider, in display order.</summary>
    public static IReadOnlyList<string> WindowIds(string provider) =>
        Subscriptions.Find(provider)?.Windows ?? ["five_hour", "week"];

    /// <summary>The states that count for the provider state, from the best to the worst.</summary>
    private static readonly string[] Ranked = ["ok", "pace", "high", "out"];

    /// <summary>The whole <c>limits</c> object.</summary>
    public static JsonObject Limits(IEnumerable<ProviderData> providers, DateTimeOffset now, int warnPercent) => new()
    {
        ["warn_percent"] = warnPercent,
        ["providers"] = new JsonArray([.. providers.Select(p => (JsonNode)Provider(p, now, warnPercent))]),
    };

    /// <summary>One provider with its windows.</summary>
    public static JsonObject Provider(ProviderData p, DateTimeOffset now, int warnPercent)
    {
        var windows = WindowIds(p.Id)
            .Where(id => !p.Complete || p.Windows.Any(w => w.Id == id))
            .Select(id => Window(id, p.Windows.FirstOrDefault(w => w.Id == id), now, warnPercent))
            .ToList();
        return new JsonObject
        {
            ["id"] = p.Id,
            ["name"] = p.Name,
            ["plan"] = p.Plan,
            ["source"] = p.Source,
            ["status"] = p.Status,
            ["reason"] = p.Reason,
            ["note"] = p.Id == Subscriptions.Codex ? CodexNote(p) : Note(p.Reason),
            ["fetched_at"] = p.FetchedAt is { } at ? Time.Iso(at) : null,
            ["state"] = Worst(windows),
            ["windows"] = new JsonArray([.. windows]),
        };
    }

    /// <summary>The length of a window: 5 h, 7 days, or the billing month that ends at <paramref name="resetsAt"/>.</summary>
    public static TimeSpan Length(string id, DateTimeOffset? resetsAt) => id switch
    {
        "five_hour" => TimeSpan.FromHours(5),
        "week" => TimeSpan.FromDays(7),
        _ => resetsAt is { } r ? r - r.AddMonths(-1) : TimeSpan.FromDays(30),
    };

    /// <summary>One window against the clock; <paramref name="w"/> null: the source has no such window.</summary>
    public static JsonObject Window(string id, LimitWindowData? w, DateTimeOffset now, int warnPercent)
    {
        var length = Length(id, w?.ResetsAt);
        var output = new JsonObject
        {
            ["id"] = id,
            ["state"] = "no_data",
            ["used_percent"] = null,
            ["resets_at"] = null,
            ["window_seconds"] = (long)length.TotalSeconds,
            ["started_at"] = null,
            ["elapsed"] = null,
            ["target_percent"] = null,
            ["runs_out_at"] = null,
        };
        if (w is null)
        {
            return output;
        }

        if (w.NotStarted || w.ResetsAt is not { } resets || resets <= now)
        {
            output["state"] = "idle";
            output["used_percent"] = 0;
            return output;
        }

        var used = Math.Clamp(w.UsedPercent, 0, 100);
        var started = resets - length;
        var elapsed = Math.Clamp((now - started).TotalSeconds / length.TotalSeconds, 0, 1);
        var target = (int)Math.Round(elapsed * 100, MidpointRounding.AwayFromZero);
        var rate = elapsed > 0 ? used / elapsed : 0;
        string state;
        if (used >= 100 || w.RateLimited)
        {
            state = "out";
        }
        else if (used >= warnPercent)
        {
            state = "high";
        }
        else if (rate > 100 && used > target + 3)
        {
            state = "pace";
        }
        else
        {
            state = "ok";
        }

        output["state"] = state;
        output["used_percent"] = Math.Round(used, 1);
        output["resets_at"] = Time.Iso(resets);
        output["started_at"] = Time.Iso(started);
        output["elapsed"] = Math.Round(elapsed, 4);
        output["target_percent"] = target;
        if (state is "ok" or "pace" && rate > 100 && used < 100)
        {
            var left = (100 - used) / rate * length.TotalSeconds;
            var at = now.AddSeconds(left);
            var minute = new DateTimeOffset(at.Year, at.Month, at.Day, at.Hour, at.Minute, 0, at.Offset);
            output["runs_out_at"] = Time.Iso(at.Second >= 30 ? minute.AddMinutes(1) : minute);
        }

        return output;
    }

    /// <summary>The worst window state among ok/pace/high/out; ties go to the larger used − target. Null: none.</summary>
    public static string? Worst(IEnumerable<JsonObject> windows)
    {
        JsonObject? worst = null;
        foreach (var w in windows)
        {
            var rank = Array.IndexOf(Ranked, JsonRead.AsString(w["state"]));
            if (rank < 0)
            {
                continue;
            }

            var best = worst is null ? -1 : Array.IndexOf(Ranked, JsonRead.AsString(worst["state"]));
            if (rank > best || (rank == best && Ahead(w) > Ahead(worst!)))
            {
                worst = w;
            }
        }

        return worst is null ? null : JsonRead.AsString(worst["state"]);
    }

    private static double Ahead(JsonObject w) =>
        ((double?)w["used_percent"] ?? 0) - ((int?)w["target_percent"] ?? 0);

    private static string? CodexNote(ProviderData p) => p.Reason switch
    {
        LimitReasons.NoLogin => L("нет входа ChatGPT в Codex на этом компьютере: выполните codex login",
            "Codex has no ChatGPT login on this computer: run codex login"),
        LimitReasons.NoLimits => L("вход по ключу API: лимитов подписки нет", "login with an API key: there are no subscription limits"),
        LimitReasons.Unavailable => L("провайдер из настроек Codex не сообщает расход подписки",
            "the provider in the settings of Codex does not tell the usage of the subscription"),
        LimitReasons.Network or LimitReasons.BadResponse when p.Windows.Count == 0 => L("Codex не сообщил расход", "Codex did not tell the usage"),
        LimitReasons.Network or LimitReasons.BadResponse => L("Codex не сообщил новый расход; показаны последние данные",
            "Codex did not tell the new usage; the last data are shown"),
        null when p.Complete && p.Windows.Count == 0 => L("у этого плана нет лимитов на 5 часов и на неделю",
            "this plan has no limits of 5 hours and of a week"),
        _ => null,
    };

    /// <summary>The localized note of a reason of Claude or opencode, null without one.</summary>
    public static string? Note(string? reason) => reason switch
    {
        LimitReasons.NoSnapshot => L("данных ещё нет: они придут с первым ответом сессии Claude Code",
            "no data yet: they come with the first answer of a Claude Code session"),
        LimitReasons.NoSubscription => L("лимиты показываются только для подписки Pro, Max или Ultra",
            "limits are shown only for a Pro, Max or Ultra subscription"),
        LimitReasons.NoKey => L("ключ opencode Go не задан", "no opencode Go key is set"),
        LimitReasons.Unauthorized => L("ключ opencode Go не принят", "the opencode Go key was refused"),
        LimitReasons.NotCovered => L("ключ не входит в подписку opencode Go", "the key is not covered by opencode Go"),
        LimitReasons.Network => L("источник не ответил; показаны последние данные", "the source did not answer; the last data are shown"),
        LimitReasons.BadResponse => L("непонятный ответ источника", "the source gave an answer that cannot be read"),
        LimitReasons.NoLogin => L("нет входа Claude Code на этом компьютере: точные данные не запрашиваются",
            "no Claude Code login on this computer: exact data are not requested"),
        LimitReasons.RateLimited => L("Claude просит реже спрашивать расход; показаны последние данные",
            "Claude asked to ask for the usage less often; the last data are shown"),
        _ => null,
    };
}
