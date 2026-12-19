using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Panel;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Limits;

/// <summary>
/// The usage limits of the service: the Claude snapshot of the statusline hook (re-read when its file changes) and the
/// opencode Go usage (fetched beside the loop, at most every 5 min, at once after a key change or a refresh; never two
/// at a time). Each round (<see cref="Tick"/>) it notifies once per provider, window, reset and state (high, pace,
/// out) and, with <c>limits_on_exhausted: pause</c>, pauses every project of the service until the Claude reset.
/// </summary>
public sealed class LimitsMonitor : IPanelLimits
{
    /// <summary>The cadence of the opencode fetch.</summary>
    public static readonly TimeSpan FetchEvery = TimeSpan.FromMinutes(5);

    private readonly object _lock = new();
    private readonly HashSet<string> _told = new(StringComparer.Ordinal);
    private readonly ServiceSeams _seams;
    private readonly string _home;
    private readonly Func<IReadOnlyList<string>> _roots;
    private readonly Action<string> _hurry;
    private readonly Func<string?> _link;
    private readonly Action<Action> _run;
    private readonly Action<string> _log;
    private ProviderData _claude;
    private DateTime? _claudeMtime;
    private ProviderData? _opencode;
    private DateTimeOffset? _fetchedAt;
    private bool _fetching;
    private long _keyGeneration;
    private string? _pausedUntil;

    /// <param name="seams">The clock, the notifications and the HTTP handler of the opencode request.</param>
    /// <param name="home">The aiflow home: <c>config.json</c>, <c>opencode-go.key</c>, <c>limits/claude.json</c>.</param>
    /// <param name="roots">The projects of the service: a pause goes to each.</param>
    /// <param name="hurry">Passes a project at once (the pause applies without waiting for the round).</param>
    /// <param name="link">The address of a click on a notification: the panel.</param>
    /// <param name="run">Runs the fetch beside the loop; null: the thread pool.</param>
    /// <param name="log">A line of the service log.</param>
    public LimitsMonitor(ServiceSeams seams, string home, Func<IReadOnlyList<string>> roots, Action<string> hurry,
        Func<string?> link, Action<Action>? run = null, Action<string>? log = null)
    {
        _seams = seams;
        _home = home;
        _roots = roots;
        _hurry = hurry;
        _link = link;
        _run = run ?? (work => ThreadPool.QueueUserWorkItem(_ => work()));
        _log = log ?? (_ => { });
        _claude = ClaudeSnapshot.Read(home);
    }

    private DateTimeOffset Now => _seams.Clock.GetUtcNow();

    /// <inheritdoc/>
    public JsonNode? Limits() => Compute(GlobalSettings.Read(_home).WarnPercent);

    /// <summary>One round: the snapshot, a due fetch, the notifications and the pause.</summary>
    public void Tick()
    {
        Fetch(force: false);
        var settings = GlobalSettings.Read(_home);
        Act(Compute(settings.WarnPercent), settings);
    }

    /// <summary><c>refresh_limits</c>: the snapshot again and the opencode usage now (on this thread); → the limits.</summary>
    public JsonObject Refresh()
    {
        if (GlobalSettings.ReadKey(_home) is { } key && Begin(force: true, out var generation))
        {
            Finish(key, generation);
        }

        return Compute(GlobalSettings.Read(_home).WarnPercent);
    }

    /// <summary>
    /// The key was set or deleted: the old data go, a new fetch starts at once. A fetch of the old key still in flight
    /// drops its answer and starts the fetch of the new key when it ends.
    /// </summary>
    public void KeyChanged()
    {
        lock (_lock)
        {
            _keyGeneration++;
            _opencode = null;
            _fetchedAt = null;
        }

        Fetch(force: true);
    }

    // a fetch beside the loop when one is due
    private void Fetch(bool force)
    {
        if (GlobalSettings.ReadKey(_home) is not { } key)
        {
            lock (_lock)
            {
                _opencode = null;
                _fetchedAt = null;
            }

            return;
        }

        if (Begin(force, out var generation))
        {
            _run(() => Finish(key, generation));
        }
    }

    // takes the fetch slot: none runs, and it is due or forced; → the key generation of the fetch
    private bool Begin(bool force, out long generation)
    {
        lock (_lock)
        {
            generation = _keyGeneration;
            if (_fetching || (!force && _fetchedAt is { } at && Now - at < FetchEvery))
            {
                return false;
            }

            _fetching = true;
            _fetchedAt = Now;
            return true;
        }
    }

    private void Finish(string key, long generation)
    {
        var stale = false;
        ProviderData? last;
        lock (_lock)
        {
            last = _opencode;
        }

        ProviderData? result = null;
        try
        {
            using var handler = _seams.LimitsHttp();
            result = OpencodeUsage.Fetch(key, handler, Now, last);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // the type only: an exception text may carry the request
            _log($"лимиты opencode: запрос не удался ({e.GetType().Name})");
            result = new ProviderData("opencode", "opencode", "Go", "opencode_api", "error", LimitReasons.Network,
                last?.FetchedAt ?? Now, last?.Windows ?? []);
        }
        finally
        {
            lock (_lock)
            {
                // a key changed or deleted meanwhile: the answer of the old key is not shown
                stale = generation != _keyGeneration;
                if (result is not null && !stale && GlobalSettings.KeySet(_home))
                {
                    _opencode = result;
                }

                _fetching = false;
            }
        }

        if (stale)
        {
            // the fetch that KeyChanged could not start while this one ran
            Fetch(force: true);
        }
    }

    private JsonObject Compute(int warn)
    {
        ProviderData claude;
        ProviderData opencode;
        lock (_lock)
        {
            var path = ClaudeSnapshot.PathOf(_home);
            DateTime? mtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
            if (mtime != _claudeMtime)
            {
                _claudeMtime = mtime;
                _claude = ClaudeSnapshot.Read(_home);
            }

            claude = _claude;
            opencode = _opencode ?? (GlobalSettings.KeySet(_home)
                ? new ProviderData("opencode", "opencode", "Go", "opencode_api", "no_data", null, null, [])
                : OpencodeUsage.NoKey());
        }

        return LimitStates.Limits([claude, opencode], Now, warn);
    }

    // the notifications and the pause of the computed limits
    private void Act(JsonObject limits, GlobalSettings.Values settings)
    {
        var toasts = new List<ToastItem>();
        foreach (var p in (limits["providers"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = Py.AsString(p["id"]) ?? string.Empty;
            var name = Py.AsString(p["name"]) ?? id;
            var outs = new List<DateTimeOffset>();
            foreach (var w in (p["windows"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var state = Py.AsString(w["state"]);
                if (state is not ("high" or "pace" or "out") || (state == "pace" && !settings.PaceNotify))
                {
                    continue;
                }

                var window = Py.AsString(w["id"]) ?? string.Empty;
                var resets = Time.ParseIso(Py.AsString(w["resets_at"]));
                if (state == "out" && resets is { } r)
                {
                    outs.Add(r);
                }

                if (!_told.Add($"{id}|{window}|{Py.AsString(w["resets_at"])}|{state}"))
                {
                    continue;
                }

                if (settings.DesktopNotify)
                {
                    var pause = id == "claude" && state == "out" && settings.OnExhausted == "pause";
                    toasts.Add(new ToastItem("aiflow", Text(name, window, state, w, resets, pause), _link(), [],
                        Loud: false, Tag: null));
                }
            }

            if (id == "claude" && outs.Count > 0 && settings.OnExhausted == "pause")
            {
                Pause(outs.Max());
            }
        }

        if (toasts.Count > 0)
        {
            _seams.ShowToasts(toasts);
        }
    }

    // limit_pause into every project of the service, once per reset
    private void Pause(DateTimeOffset until)
    {
        var at = Time.Iso(until);
        if (_pausedUntil == at)
        {
            return;
        }

        _pausedUntil = at;
        foreach (var root in _roots())
        {
            try
            {
                new Store(root, _seams.Clock).Command(new JsonObject { ["cmd"] = "limit_pause", ["until"] = at });
                _hurry(root);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log($"лимит Claude: пауза проекта {root} не записана: {e.Message}");
            }
        }

        _log($"лимит Claude исчерпан: очередь на паузе до {at}");
    }

    /// <summary>The text of a limit notification.</summary>
    public static string Text(string name, string window, string state, JsonObject w, DateTimeOffset? resets, bool pause)
    {
        var span = window switch
        {
            "five_hour" => L("5 часов", "5 hours"),
            "week" => L("недели", "the week"),
            _ => L("месяца", "the month"),
        };
        var when = resets is { } r
            ? r.ToLocalTime().ToString(window == "five_hour" ? "HH:mm" : "dd.MM HH:mm", CultureInfo.InvariantCulture)
            : "?";
        var used = ((double?)w["used_percent"] ?? 0).ToString("0", CultureInfo.InvariantCulture);
        return state switch
        {
            "out" => pause
                ? L($"{name}: лимит {span} исчерпан до {when}. Очередь на паузе до сброса",
                    $"{name}: the limit of {span} is used up until {when}. The queue is paused until the reset")
                : L($"{name}: лимит {span} исчерпан до {when}", $"{name}: the limit of {span} is used up until {when}"),
            "high" => L($"{name}: использовано {used}% лимита {span}, сброс в {when}",
                $"{name}: {used}% of the limit of {span} is used, reset at {when}"),
            _ => L($"{name}: лимит {span} расходуется быстрее времени ({used}%, сброс в {when})",
                $"{name}: the limit of {span} is used faster than time passes ({used}%, reset at {when})"),
        };
    }
}
