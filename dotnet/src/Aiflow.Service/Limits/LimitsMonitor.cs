using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Panel;
using Aiflow.Tools.Sessions;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Limits;

/// <summary>
/// The usage limits of the service: the Claude windows that the holder sessions saw (<see cref="ClaudeSnapshot"/>), the
/// Claude usage endpoint (<see cref="ClaudeUsage"/>, with <c>claude_usage_poll</c> on), the opencode Go usage and, while
/// Codex is enabled and found, what Codex tells (<see cref="CodexUsage"/>). The fetches run beside the loop, each in its
/// own slot: at most every 5 min, at once on a refresh (opencode also after a key change), never two of one kind at a
/// time. The Claude value shown is merged per window from the poll and the snapshot (<see cref="Choose"/>) and goes down
/// within one window only after a redeemed limit reset (<see cref="ClaudeSnapshot.WasReset"/>). A Codex window is the
/// newest value of the last good read and of the sessions after it; a failed read changes nothing. Each round
/// (<see cref="Tick"/>) it notifies once per provider, window, reset and state (high, pace, out), again after a redeemed
/// reset, and, with <c>limits_on_exhausted: pause</c>, pauses every project of the service until the Claude reset. It
/// also keeps the holds of <c>limits_approval</c> (<see cref="LimitHolds"/>): the queues, the reviews and the waiting
/// messages read them from their file. A Codex account without limits (an API key) ends the hold of Codex.
/// </summary>
public sealed class LimitsMonitor : IPanelLimits
{
    /// <summary>The cadence of the opencode fetch, of the Claude poll and of the Codex read.</summary>
    public static readonly TimeSpan FetchEvery = TimeSpan.FromMinutes(5);

    /// <summary>The longest wait after a 429 of the Claude usage endpoint without a <c>retry-after</c>.</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(30);

    /// <summary>Two reset times within this span are the same window.</summary>
    public static readonly TimeSpan SameWindow = LimitHolds.SameWindow;

    /// <summary>How long the number of the waiting tasks is kept: the panel asks for the limits every few seconds.</summary>
    private static readonly TimeSpan CountEvery = TimeSpan.FromSeconds(5);

    private readonly object _lock = new();
    private readonly object _takeLock = new();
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
    private (DateTimeOffset At, Dictionary<string, int> Tasks)? _waiting;

    // the Claude poll: the last windows that came, the state of the last fetch, its slot, the 429 wait and the
    // credentials file seen at a refused login (no fetch again until it changes)
    private ProviderData? _poll;
    private string? _pollReason;
    private DateTimeOffset? _polledAt;
    private bool _polling;
    private DateTimeOffset? _pollRetryAt;
    private TimeSpan? _backoff;
    private bool _noLogin;
    private DateTime? _noLoginMtime;

    // Codex: it is enabled and found, its last answer in this run of the service, why the last read gave none (with the
    // cause that the log has), the slot of the read, and the windows that the sessions saw
    private bool _codexOn;
    private CodexUsage.Answer? _codex;
    private string? _codexReason;
    private string? _codexCause;
    private DateTimeOffset? _codexAskedAt;
    private bool _codexReading;
    private IReadOnlyDictionary<string, CodexUsage.Seen> _codexSeen = new Dictionary<string, CodexUsage.Seen>();

    // the use shown per window and reset: only a redeemed limit reset lowers it within one window
    private readonly Dictionary<string, (DateTimeOffset Reset, double Used)> _shown = new(StringComparer.Ordinal);

    // the use per provider and window at the last round: a fall makes its notifications and pause due again
    private readonly Dictionary<string, double> _acted = new(StringComparer.Ordinal);

    /// <param name="seams">The clock, the notifications, the HTTP handler of the requests and the programs of the Codex read.</param>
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
    public JsonNode? Limits() => WithHolds(Compute(GlobalSettings.Read(_home)));

    /// <summary>One round: the snapshot, the due fetches, the holds, the notifications and the pause.</summary>
    public void Tick()
    {
        TakeSnapshot();
        Fetch(force: false);
        var settings = GlobalSettings.Read(_home);
        Poll(settings, force: false, inline: false);
        AskCodex(force: false, inline: false);
        var limits = Compute(settings);
        var held = Hold(limits);
        bool unlimited;
        lock (_lock)
        {
            unlimited = _codex?.State == LimitReasons.NoLimits && _codexReason is null;
        }

        if (unlimited)
        {
            EndCodexHold(); // when the file was busy at the read
        }

        Act(limits, settings, held);
    }

    /// <summary>
    /// <c>allow_limit</c>, the permission of the user: the windows he saw are allowed until their reset, for every
    /// project at once. Throws <see cref="IOException"/> when the file of the holds is busy.
    /// </summary>
    public void Allow(string provider, IEnumerable<string> windows)
    {
        if (LimitHolds.Allow(provider, windows, _home) is not { Count: > 0 } lifted)
        {
            return;
        }

        _log($"лимит {Subscriptions.Name(provider)}: работа разрешена до сброса ({string.Join(", ", lifted)})");
        foreach (var root in _roots())
        {
            _hurry(root);
        }
    }

    // the holds of the current use; → those that started now
    private IReadOnlyList<LimitHolds.Started> Hold(JsonObject limits)
    {
        try
        {
            var change = LimitHolds.Update(limits, GlobalSettings.ReadApproval(_home), Now, _home);
            if (change.Damaged)
            {
                _log("пауза по лимиту: файл limits/approval.json повреждён, записан заново по текущему расходу");
            }

            foreach (var hold in change.New)
            {
                _log($"лимит {Subscriptions.Name(hold.Provider)}: порог достигнут, новые ходы ждут разрешения");
            }

            return change.New;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"пауза по лимиту не записана: {e.Message}");
            return [];
        }
    }

    // a redeemed reset ends the permission of the window as its usual reset does, but keeps the reset time
    private void Forget(string provider, string window)
    {
        try
        {
            LimitHolds.Forget(provider, window, _home);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"разрешение по лимиту не снято после сброса: {e.Message}");
        }
    }

    // holds: [ { provider, name, at, windows: [ { id, used_percent, threshold_percent, resets_at } ], waiting } ]
    private JsonObject WithHolds(JsonObject limits)
    {
        var holds = new JsonArray();
        var waiting = new Dictionary<string, int>();
        var file = LimitHolds.Read(_home);
        if (file.Count > 0)
        {
            waiting = Waiting();
        }

        foreach (var provider in Subscriptions.All.Select(s => s.Id).Where(file.ContainsKey))
        {
            var windows = (JsonObject)file[provider]!["windows"]!;
            holds.Add(new JsonObject
            {
                ["provider"] = provider,
                ["name"] = Subscriptions.Name(provider),
                ["at"] = file[provider]!["at"]?.DeepClone(),
                ["windows"] = new JsonArray([.. Subscriptions.Find(provider)!.Windows.Where(windows.ContainsKey).Select(id =>
                {
                    var w = new JsonObject { ["id"] = id };
                    foreach (var key in new[] { "used_percent", "threshold_percent", "resets_at" })
                    {
                        w[key] = windows[id]![key]?.DeepClone();
                    }

                    return (JsonNode?)w;
                })]),
                ["waiting"] = waiting.GetValueOrDefault(provider),
            });
        }

        limits["holds"] = holds;
        return limits;
    }

    // how many tasks of all projects wait for each subscription (limit_hold, written by the queues)
    private Dictionary<string, int> Waiting()
    {
        lock (_lock)
        {
            if (_waiting is { } known && (Now - known.At).Duration() < CountEvery)
            {
                return known.Tasks;
            }
        }

        var counts = new Dictionary<string, int>();
        foreach (var root in _roots())
        {
            try
            {
                foreach (var t in new Store(root, _seams.Clock).Tasks())
                {
                    if (TaskStates.HeldBy(t) is { } provider)
                    {
                        counts[provider] = counts.GetValueOrDefault(provider) + 1;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or AiflowError)
            {
                // the folder of the project is not there: it has no waiting tasks
            }
        }

        lock (_lock)
        {
            _waiting = (Now, counts);
        }

        return counts;
    }

    /// <summary>
    /// <c>refresh_limits</c>: the snapshot again, the Claude, opencode and Codex usage now (on this thread); → the limits.
    /// A 429 wait and a refused login still hold; a read that already runs is not waited for.
    /// </summary>
    public JsonObject Refresh()
    {
        TakeSnapshot();
        if (GlobalSettings.ReadKey(_home) is { } key && Begin(force: true, out var generation))
        {
            Finish(key, generation);
        }

        var settings = GlobalSettings.Read(_home);
        Poll(settings, force: true, inline: true);
        AskCodex(force: true, inline: true);
        return WithHolds(Compute(settings));
    }

    // the windows that the sessions wrote since the last round: those of Claude go into the file that Compute reads
    private void TakeSnapshot()
    {
        try
        {
            lock (_takeLock)
            {
                var records = HostedSessions.All(_home);
                var seen = CodexUsage.InSessions(records);
                lock (_lock)
                {
                    _codexSeen = seen;
                }

                ClaudeSnapshot.Take(_home, records);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"лимиты Claude: снимок не записан ({e.GetType().Name})");
        }
    }

    // the Claude poll when it is on, due and allowed: beside the loop, or on this thread
    private void Poll(GlobalSettings.Values settings, bool force, bool inline)
    {
        if (!settings.ClaudeUsagePoll)
        {
            return;
        }

        var dir = _seams.ClaudeConfigDir();
        var credentials = ClaudeUsage.CredentialsPath(dir);
        DateTime? mtime;
        try
        {
            mtime = File.Exists(credentials) ? File.GetLastWriteTimeUtc(credentials) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            mtime = null;
        }

        lock (_lock)
        {
            var now = Now;
            if (_polling || (_noLogin && _noLoginMtime == mtime) || (_pollRetryAt is { } retry && now < retry)
                || (!force && _polledAt is { } at && now - at < FetchEvery))
            {
                return;
            }

            _polling = true;
            _polledAt = now;
        }

        if (inline || mtime is null) // no credentials file: nothing to ask, no work beside the loop
        {
            PollFinish(dir, mtime);
        }
        else
        {
            _run(() => PollFinish(dir, mtime));
        }
    }

    private void PollFinish(string dir, DateTime? mtime)
    {
        ClaudeUsage.Answer answer;
        try
        {
            var login = ClaudeUsage.ReadLogin(dir);
            if (login is null || (login.ExpiresAt is { } expires && expires <= Now))
            {
                answer = new ClaudeUsage.Answer(ClaudeUsage.Outcome.NoLogin, [], LimitReasons.NoLogin, null, null);
            }
            else
            {
                using var handler = _seams.LimitsHttp();
                answer = ClaudeUsage.Fetch(login.Token, handler);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // the type only: an exception text may carry the request
            _log($"лимиты Claude: запрос не удался ({e.GetType().Name})");
            answer = new ClaudeUsage.Answer(ClaudeUsage.Outcome.Failed, [], LimitReasons.Network, null, null);
        }

        if (answer.Outcome is ClaudeUsage.Outcome.Failed or ClaudeUsage.Outcome.RateLimited && answer.Status is { } status)
        {
            _log($"лимиты Claude: ответ HTTP {status}");
        }

        lock (_lock)
        {
            var now = Now;
            _polling = false;
            _noLogin = answer.Outcome == ClaudeUsage.Outcome.NoLogin;
            _noLoginMtime = _noLogin ? mtime : null;
            _pollReason = answer.Reason;
            if (answer.Outcome == ClaudeUsage.Outcome.Ok)
            {
                _poll = new ProviderData("claude", "Claude", null, ClaudeSnapshot.ApiSource, "ok", null, now, answer.Windows);
                _backoff = null;
                _pollRetryAt = null;
            }
            else if (answer.Outcome == ClaudeUsage.Outcome.RateLimited)
            {
                _backoff = answer.RetryAfter is { } wait
                    ? wait
                    : TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, (_backoff ?? FetchEvery).Ticks * 2));
                _pollRetryAt = now + _backoff;
            }
        }
    }

    // the Codex read when Codex is enabled and found and the read is due: beside the loop, or on this thread
    private void AskCodex(bool force, bool inline)
    {
        var exe = CodexUsage.Exe(_seams, _home);
        lock (_lock)
        {
            _codexOn = exe is not null;
            if (exe is null)
            {
                (_codex, _codexReason, _codexCause, _codexAskedAt) = (null, null, null, null);
                return;
            }

            var now = Now;
            if (_codexReading || (!force && _codexAskedAt is { } at && now - at < FetchEvery))
            {
                return;
            }

            _codexReading = true;
            _codexAskedAt = now;
        }

        if (inline)
        {
            CodexFinish(exe);
        }
        else
        {
            _run(() => CodexFinish(exe));
        }
    }

    private void CodexFinish(string exe)
    {
        (CodexUsage.Answer? Answer, string Reason, string Cause) read;
        try
        {
            read = CodexUsage.Read(_seams, _home, exe);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            read = (null, LimitReasons.Network, e is AiflowError ? e.Message : e.GetType().Name);
        }

        var told = false;
        lock (_lock)
        {
            _codexReading = false;
            if (!_codexOn)
            {
                return; // Codex was disabled meanwhile
            }

            if (read.Answer is { } answer)
            {
                (_codex, _codexReason, _codexCause) = (answer, null, null);
            }
            else
            {
                // no answer: the last one stays, the log has each cause once
                told = _codexCause != read.Cause;
                (_codexReason, _codexCause) = (read.Reason, read.Cause);
            }
        }

        if (told)
        {
            _log($"лимиты Codex: запрос не удался ({read.Cause})");
        }

        if (read.Answer?.State == LimitReasons.NoLimits)
        {
            EndCodexHold();
        }
    }

    // the account of Codex has no limits: nothing to wait for
    private void EndCodexHold()
    {
        try
        {
            if (!LimitHolds.Drop(Subscriptions.Codex, _home))
            {
                return;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"пауза по лимиту Codex не снята: {e.Message}");
            return;
        }

        _log("лимит Codex: у аккаунта нет лимитов подписки, пауза снята");
        foreach (var root in _roots())
        {
            _hurry(root);
        }
    }

    // the Codex provider (call under the lock); the windows of the sessions count only over a good answer
    private ProviderData CodexProvider()
    {
        var ok = _codex?.State == CodexUsage.Ok;
        return new ProviderData(Subscriptions.Codex, Subscriptions.Name(Subscriptions.Codex), _codex?.Plan, CodexUsage.Source,
            _codexReason is not null ? "error" : ok ? "ok" : "no_data", _codexReason ?? (ok ? null : _codex?.State), _codex?.At,
            ok ? CodexUsage.Merge(_codex!, _codexSeen) : [], Complete: ok);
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

    private JsonObject Compute(GlobalSettings.Values settings)
    {
        ProviderData claude;
        ProviderData opencode;
        ProviderData? codex;
        lock (_lock)
        {
            var path = ClaudeSnapshot.PathOf(_home);
            DateTime? mtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
            if (mtime != _claudeMtime)
            {
                _claudeMtime = mtime;
                _claude = ClaudeSnapshot.Read(_home);
            }

            claude = Guard(settings.ClaudeUsagePoll ? Merge(_claude, _poll, _pollReason) : _claude);
            opencode = _opencode ?? (GlobalSettings.KeySet(_home)
                ? new ProviderData("opencode", "opencode", "Go", "opencode_api", "no_data", null, null, [])
                : OpencodeUsage.NoKey());
            codex = _codexOn ? CodexProvider() : null;
        }

        return LimitStates.Limits(codex is null ? [claude, opencode] : [claude, opencode, codex], Now, settings.WarnPercent);
    }

    /// <summary>
    /// The Claude provider of the snapshot and the last poll, window by window (<see cref="Choose"/>). The
    /// source is <c>claude_api</c> when a poll window is shown; then the status and reason are those of the last poll
    /// (an error keeps its last windows). Else they are the snapshot's, except that no snapshot yet shows why the poll
    /// gave none.
    /// </summary>
    public static ProviderData Merge(ProviderData snapshot, ProviderData? poll, string? pollReason)
    {
        var fromPoll = false;
        var windows = new List<LimitWindowData>();
        foreach (var id in LimitStates.WindowIds("claude"))
        {
            var s = snapshot.Windows.FirstOrDefault(w => w.Id == id);
            var p = poll?.Windows.FirstOrDefault(w => w.Id == id);
            if (Choose(s, snapshot.FetchedAt, p, poll?.FetchedAt) is not { } chosen)
            {
                continue;
            }

            fromPoll |= ReferenceEquals(chosen.Source, p);
            windows.Add(chosen.Window);
        }

        if (fromPoll)
        {
            return new ProviderData("claude", "Claude", null, ClaudeSnapshot.ApiSource, pollReason is null ? "ok" : "error",
                pollReason, poll!.FetchedAt, windows);
        }

        if (snapshot.Reason == LimitReasons.NoSnapshot && pollReason is not null)
        {
            return snapshot with { Status = pollReason == LimitReasons.NoLogin ? "no_data" : "error", Reason = pollReason };
        }

        return snapshot with { Windows = windows };
    }

    /// <summary>
    /// One window of the snapshot <paramref name="s"/> and of the poll <paramref name="p"/>: the later reset wins (an
    /// earlier one is stale, whatever its capture time); the same window (resets within <see cref="SameWindow"/>) takes
    /// the larger use (its source is the one shown), or the newer capture after a redeemed limit reset
    /// (<see cref="ClaudeSnapshot.WasReset"/>); when either has no reset (a window not started), the newer capture.
    /// → the window to show and the one it came from; null: neither has the window.
    /// </summary>
    public static (LimitWindowData Window, LimitWindowData Source)? Choose(LimitWindowData? s, DateTimeOffset? snapAt,
        LimitWindowData? p, DateTimeOffset? pollAt)
    {
        if (s is null || p is null)
        {
            return (s ?? p) is { } only ? (only, only) : null;
        }

        var pollNewer = (pollAt ?? DateTimeOffset.MinValue) >= (snapAt ?? DateTimeOffset.MinValue);
        if (s.ResetsAt is not { } sr || p.ResetsAt is not { } pr)
        {
            var newer = pollNewer ? p : s;
            return (newer, newer);
        }

        if (pr - sr > SameWindow)
        {
            return (p, p);
        }

        if (sr - pr > SameWindow)
        {
            return (s, s);
        }

        var (newest, older) = pollNewer ? (p, s) : (s, p);
        if (ClaudeSnapshot.WasReset(older.UsedPercent, newest.UsedPercent))
        {
            return (newest, newest);
        }

        // the reset and flags of the newer capture, the use (and so the source shown) of the larger one
        var used = p.UsedPercent > s.UsedPercent ? p : s.UsedPercent > p.UsedPercent ? s : newest;
        return (newest with { UsedPercent = used.UsedPercent }, used);
    }

    // a small dip within one window is not shown: the largest seen for the same reset stays (call under the lock)
    private ProviderData Guard(ProviderData claude)
    {
        if (claude.Windows.Count == 0)
        {
            return claude;
        }

        var windows = new List<LimitWindowData>();
        foreach (var w in claude.Windows)
        {
            var shown = w;
            if (w.ResetsAt is { } reset)
            {
                if (_shown.TryGetValue(w.Id, out var seen) && (seen.Reset - reset).Duration() <= SameWindow
                    && seen.Used > w.UsedPercent && !ClaudeSnapshot.WasReset(seen.Used, w.UsedPercent))
                {
                    shown = w with { UsedPercent = seen.Used };
                }

                _shown[w.Id] = (reset, shown.UsedPercent);
            }

            windows.Add(shown);
        }

        return claude with { Windows = windows };
    }

    // the notifications and the pause of the computed limits; held: the holds that started in this round
    private void Act(JsonObject limits, GlobalSettings.Values settings, IReadOnlyList<LimitHolds.Started> held)
    {
        var toasts = new List<ToastItem>();
        if (settings.DesktopNotify)
        {
            toasts.AddRange(held.Select(h => new ToastItem("aiflow", HoldText(limits, h), _link(), [], Loud: true, Tag: null)));
        }

        foreach (var p in (limits["providers"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = JsonRead.AsString(p["id"]) ?? string.Empty;
            var name = JsonRead.AsString(p["name"]) ?? id;
            var outs = new List<DateTimeOffset>();
            foreach (var w in (p["windows"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var state = JsonRead.AsString(w["state"]);
                var window = JsonRead.AsString(w["id"]) ?? string.Empty;
                var resets = Time.ParseIso(JsonRead.AsString(w["resets_at"]));
                if (JsonRead.Float(w["used_percent"]) is { } used)
                {
                    if (_acted.TryGetValue($"{id}|{window}", out var last) && ClaudeSnapshot.WasReset(last, used))
                    {
                        _told.RemoveWhere(t => t.StartsWith($"{id}|{window}|", StringComparison.Ordinal));
                        Forget(id, window);
                        if (id == "claude" && resets is { } same && Time.Iso(same) == _pausedUntil)
                        {
                            _pausedUntil = null;
                        }
                    }

                    _acted[$"{id}|{window}"] = used;
                }

                if (state is not ("high" or "pace" or "out") || (state == "pace" && !settings.PaceNotify))
                {
                    continue;
                }

                if (state == "out" && resets is { } r)
                {
                    outs.Add(r);
                }

                if (!_told.Add($"{id}|{window}|{JsonRead.AsString(w["resets_at"])}|{state}"))
                {
                    continue;
                }

                // the notification of the hold says it already
                var said = state != "out" && held.Any(h => h.Provider == id);
                if (settings.DesktopNotify && !said)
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

    // the text about a hold that started: the use of its windows and what the user must do
    private static string HoldText(JsonObject limits, LimitHolds.Started hold)
    {
        var name = Subscriptions.Name(hold.Provider);
        var windows = (limits["providers"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(p => JsonRead.AsString(p["id"]) == hold.Provider)
            .SelectMany(p => (p["windows"] as JsonArray ?? []).OfType<JsonObject>())
            .Where(w => hold.Windows.Contains(JsonRead.AsString(w["id"])))
            .Select(w =>
            {
                var used = ((double?)w["used_percent"] ?? 0).ToString("0", CultureInfo.InvariantCulture);
                var span = Span(JsonRead.AsString(w["id"]) ?? string.Empty);
                return L($"{used}% лимита {span}", $"{used}% of the limit of {span}");
            });
        return L($"{name}: использовано {string.Join(", ", windows)}. Новые шаги на этой подписке ждут вашего разрешения в панели",
            $"{name}: {string.Join(", ", windows)} is used. New steps on this subscription wait for your permission in the panel");
    }

    private static string Span(string window) => window switch
    {
        "five_hour" => L("5 часов", "5 hours"),
        "week" => L("недели", "the week"),
        _ => L("месяца", "the month"),
    };

    /// <summary>The text of a limit notification.</summary>
    public static string Text(string name, string window, string state, JsonObject w, DateTimeOffset? resets, bool pause)
    {
        var span = Span(window);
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
