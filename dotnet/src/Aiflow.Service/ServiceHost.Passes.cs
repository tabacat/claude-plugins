using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Sessions;
using Aiflow.Tools.Holder;

namespace Aiflow.Service;

/// <summary>The passes over the projects of the registry: the rounds, their locks and their failures.</summary>
public sealed partial class ServiceHost
{
    private readonly object _passGate = new();
    private readonly Dictionary<string, FileLock> _held = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _nextAt = new(StringComparer.Ordinal);
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private readonly HashSet<string> _migrated = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task> _inFlight = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingHurry = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingForce = new(StringComparer.Ordinal);

    /// <summary>
    /// One round over the projects, <paramref name="tick"/>(root, forced). A hurried project is passed at once, between
    /// the projects; its usual turn in the same round does not come again. → the keys in pass order.
    /// </summary>
    public List<string> TickRound(IReadOnlyList<string> roots, bool forced, Action<string, bool> tick)
    {
        var byKey = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in roots)
        {
            byKey[PanelLinks.ProjectKey(r)] = r;
        }

        var done = new List<string>();
        void Urgent()
        {
            foreach (var k in TakeUrgent())
            {
                if (byKey.TryGetValue(k, out var root))
                {
                    tick(root, true);
                    done.Add(k);
                }
            }
        }

        foreach (var root in roots)
        {
            Urgent();
            var k = PanelLinks.ProjectKey(root);
            if (!done.Contains(k))
            {
                tick(root, forced);
                done.Add(k);
            }
        }

        Urgent();
        return done;
    }

    /// <summary>
    /// A pass of one project under its <c>monitor.lock</c>, at most once per <c>tick_seconds</c> of the service
    /// settings (<see cref="GlobalSettings"/>) unless <paramref name="forced"/>. With <paramref name="localOnly"/>,
    /// runs <see cref="ServiceSeams.FastTick"/> (when the periodic interval has not elapsed) without resetting the
    /// periodic timer, and always notifies <see cref="Feed"/> on completion. A failure is written to
    /// <c>tick_error.json</c> and notified from the second in a row. → true when the pass ran (also when it failed).
    /// </summary>
    public bool TickProject(string root, bool forced, bool many, bool localOnly = false)
    {
        var k = PanelLinks.ProjectKey(root);
        var store = new Store(root, Seams.Clock);
        if (!store.Initialized)
        {
            return false;
        }

        bool hasLock;
        lock (_passGate)
        {
            hasLock = _held.ContainsKey(k);
        }

        if (!hasLock)
        {
            var monitor = new FileLock(Path.Combine(store.Runs, "monitor.lock"), staleMinutes: 0, Seams.Clock);
            if (!monitor.Acquire())
            {
                var other = ServiceState.ForeignMonitor(store);
                bool shouldWarn;
                lock (_passGate)
                {
                    shouldWarn = other != 0 && _warned.Add(k);
                }

                if (shouldWarn)
                {
                    store.Event("error", null, Lang.L(
                        $"проект ведёт монитор сессии старой версии (pid {other}), служба его не трогает: takt stop в каталоге проекта или перезапустите ту сессию",
                        $"the project is run by a session monitor of an older version (pid {other}); the service leaves it alone: run takt stop in the project folder or restart that session"));
                }

                return false;
            }

            lock (_passGate)
            {
                if (_held.ContainsKey(k))
                {
                    monitor.Release();
                }
                else
                {
                    _held[k] = monitor;
                    _warned.Remove(k);
                }
            }
        }

        double nextAt;
        lock (_passGate)
        {
            nextAt = _nextAt.GetValueOrDefault(k, 0);
        }

        var due = Now >= nextAt;
        if (!forced && !due)
        {
            return false;
        }

        // If the periodic interval already elapsed, run a full pass instead of localOnly so we do not run two back-to-back passes.
        var fast = localOnly && !due;
        var cfg = Settings.DefaultConfig();
        var project = many ? store.ProjectName() : null;
        try
        {
            cfg = store.Config();
            var tick = fast ? (Seams.FastTick ?? Seams.Tick) : Seams.Tick;
            var events = tick(store);
            lock (_passGate)
            {
                Errors.Remove(k);
            }

            // always, not only when this service remembers the failure: after a restart the note would hang forever
            File.Delete(Path.Combine(store.Runs, TickError));
            if (events.Count > 0 || localOnly)
            {
                Sessions.Invalidate(k);
                Feed.Changed(); // the panel updates at once, not at the end of the round
            }

            Toasts.Add(ToastTexts.Items(cfg, events, project, ToastPanelOf(store)));
        }
        catch (TickBusy)
        {
            // a pass already runs (aiflow tick by hand): do not push _nextAt forward; retry a hurried pass shortly
            if (forced || localOnly)
            {
                HurryAfter(root, TimeSpan.FromSeconds(1));
            }

            return false;
        }
#pragma warning disable CA1031 // a failing project must not stop the service and the other projects
        catch (Exception e)
#pragma warning restore CA1031
        {
            Failed(store, k, cfg, e, project);
        }

        Plugins.Noted(root); // the pass is over, also a failed one: its transitions become events
        _agentChecks.Look(store);
        if (!fast)
        {
            lock (_passGate)
            {
                _nextAt[k] = Now + GlobalSettings.Read().TickSeconds;
            }
        }

        return true;
    }

    /// <summary>
    /// Renames the state folder of an earlier version (<c>runs/</c>) to <c>.takt/</c> and adds the new settings keys
    /// to <c>.takt/config.json</c>, once per start of the service.
    /// </summary>
    public void MigrateConfig(string root)
    {
        var name = Store.ProjectName(root);
        try
        {
            if (Store.MigrateStateDir(root, Seams.Clock) is { Length: > 0 } moved)
            {
                LogLine($"{name}: {moved}");
            }
        }
#pragma warning disable CA1031 // the migration is not work: a failure is logged
        catch (Exception e)
        {
            LogLine($"{name}: папка состояния не переименована в .takt/: {e.Message}");
        }

        try
        {
            var st = new Store(root, Seams.Clock);
            var added = st.MigrateConfig();
            if (added.Count > 0)
            {
                st.Event("config", null, Lang.L($"Takt {BuildInfo.Current}: в .takt/config.json добавлены настройки ",
                    $"Takt {BuildInfo.Current}: new settings added to .takt/config.json: ") + string.Join(", ", added));
                LogLine($"{name}: в .takt/config.json добавлено {string.Join(", ", added)}");
            }

            foreach (var text in st.NewAdvice().Values)
            {
                st.Event("config", null, Lang.L("настройка из прежней версии — " + text + ". Поменять: .takt/config.json",
                    "a setting from an earlier version: " + text + ". To change it: .takt/config.json"));
            }
        }
        catch (Exception e)
        {
            LogLine($"{name}: не удалось обновить .takt/config.json: {e.Message}");
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// One round of the loop: dispatches due and hurried projects (concurrently across different projects while
    /// serializing passes on the same project), then flushes notifications. With <paramref name="wait"/> true
    /// (default for synchronous callers/tests), waits for all passes started in this round before returning.
    /// </summary>
    public void Round(string startedAt, bool wait = true)
    {
        var forcedAll = _forceAll;
        _forceAll = false;
        Wake.Reset();
        Toasts.Loop();
        try
        {
            Limits.Tick();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // the limits never stop the passes; the type only, a text may carry a request
            LogLine($"лимиты: {e.GetType().Name}");
        }

        try
        {
            WaitingMessages.Send(Seams.Hosted, Seams.Clock.GetUtcNow(), LogLine);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogLine($"сообщения после лимита: {e.Message}");
        }

        var roots = Client.Projects();
        var keys = roots.Select(PanelLinks.ProjectKey).ToHashSet(StringComparer.Ordinal);
        lock (_passGate)
        {
            foreach (var k in _held.Keys.Where(k => !keys.Contains(k)).ToList())
            {
                if (_inFlight.ContainsKey(k))
                {
                    continue;
                }

                _held[k].Release();
                _held.Remove(k);
            }
        }

        var many = roots.Count > 1;
        var urgent = TakeUrgent().ToHashSet(StringComparer.Ordinal);
        var ordered = roots
            .OrderByDescending(r => urgent.Contains(PanelLinks.ProjectKey(r)))
            .ToList();
        var started = new List<Task>();

        foreach (var root in ordered)
        {
            var k = PanelLinks.ProjectKey(root);
            var isUrgent = urgent.Contains(k);
            var force = forcedAll || isUrgent;
            var localOnly = isUrgent && !forcedAll;

            Task? task = null;
            var runSync = false;
            lock (_passGate)
            {
                if (_inFlight.ContainsKey(k))
                {
                    if (isUrgent)
                    {
                        _pendingHurry.Add(k);
                    }

                    if (forcedAll)
                    {
                        _pendingForce.Add(k);
                    }

                    continue;
                }

                if (!force && Now < _nextAt.GetValueOrDefault(k, 0))
                {
                    continue;
                }

                if (wait && ordered.Count == 1)
                {
                    runSync = true;
                }
                else
                {
                    var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _inFlight[k] = tcs.Task;
                    task = tcs.Task;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            RunProjectPass(root, k, force, many, localOnly, startedAt);
                        }
                        finally
                        {
                            bool rewake;
                            lock (_passGate)
                            {
                                _inFlight.Remove(k);
                                var hadHurry = _pendingHurry.Remove(k);
                                var hadForce = _pendingForce.Remove(k);
                                rewake = hadHurry || hadForce;
                                if (hadHurry)
                                {
                                    lock (_urgentGate)
                                    {
                                        _urgent.Add(k);
                                    }
                                }

                                if (hadForce)
                                {
                                    _forceAll = true;
                                }
                            }

                            Toasts.Flush();
                            if (rewake)
                            {
                                Wake.Set();
                            }

                            tcs.TrySetResult();
                        }
                    });
                }
            }

            if (runSync)
            {
                RunProjectPass(root, k, force, many, localOnly, startedAt);
            }
            else if (task is not null)
            {
                started.Add(task);
            }
        }

        if (wait && started.Count > 0)
        {
            Task.WhenAll(started).GetAwaiter().GetResult();
        }

        Toasts.Flush();
        Plugins.PruneOrphanedVersions();
        HolderInstall.Prune(AiflowPaths.Home());
    }

    private void RunProjectPass(string root, string k, bool force, bool many, bool localOnly, string startedAt)
    {
        bool shouldMigrate;
        lock (_passGate)
        {
            shouldMigrate = _migrated.Add(k);
        }

        if (shouldMigrate)
        {
            MigrateConfig(root);
        }

        if (TickProject(root, force, many, localOnly))
        {
            try
            {
                Seams.RecordPass(startedAt);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the pass count of the node never stops the service
            }

            _node?.Poke();
        }
    }

    /// <summary>Waits up to <paramref name="timeout"/> for any in-flight per-project passes to finish.</summary>
    internal void WaitInFlight(TimeSpan timeout)
    {
        Task[] active;
        lock (_passGate)
        {
            active = [.. _inFlight.Values];
        }

        if (active.Length > 0)
        {
            Task.WhenAll(active).Wait(timeout);
        }
    }

    /// <summary>This computer joined a server: its node client starts to work with it at once.</summary>
    public void NodeJoined() => _node?.Joined();

    /// <summary>Releases the <c>monitor.lock</c> of every project this service holds.</summary>
    public void ReleaseProjects()
    {
        lock (_passGate)
        {
            foreach (var held in _held.Values)
            {
                held.Release();
            }

            _held.Clear();
        }
    }

    // project: the name in the title of the task-event toasts, null when the service runs one project
    private void Failed(Store store, string k, JsonObject cfg, Exception e, string? project)
    {
        var reason = e is AiflowError ? e.Message : $"{e.GetType().Name}: {e.Message}";
        var text = Lang.L($"сбой прохода очереди: {reason}", $"queue pass failed: {reason}");
        if (e is TaskErrors te)
        {
            // the pass went to the end, single tasks failed: the events of the others are shown as usual, and the failure
            // stays on the project card until the task passes
            text = reason;
            if (te.Events.Count > 0)
            {
                Feed.Changed();
            }

            Toasts.Add(ToastTexts.Items(cfg, te.Events, project, ToastPanelOf(store)));
        }

        JsonObject prev;
        JsonObject err;
        lock (_passGate)
        {
            prev = Errors.GetValueOrDefault(k) ?? [];
            err = Errors[k] = new JsonObject
            {
                ["text"] = text,
                ["count"] = (JsonRead.Int(prev["count"]) ?? 0) + 1,
                ["since"] = JsonRead.Truthy(prev["since"]) ? JsonRead.Str(prev["since"]) : Time.Iso(Seams.Clock),
                ["at"] = Time.Iso(Seams.Clock),
                ["notified"] = JsonRead.Truthy(prev["notified"]),
            };
        }
        try
        {
            // the panel shows the failure on the project card until a pass goes through
            AiflowJson.Write(Path.Combine(store.Runs, TickError), err);
            if (!JsonRead.Truthy(prev["text"]) || JsonRead.Str(prev["text"]) != text)
            {
                store.Event("error", null, text); // into the log once, until the error changes
            }

            Feed.Changed();
            // a notification only when the failure repeats, and not in the quiet time after a sleep
            if ((JsonRead.Int(err["count"]) ?? 0) >= TickErrorNotifyAfter && !JsonRead.Truthy(err["notified"]) && !Toasts.Quiet())
            {
                err["notified"] = true;
                AiflowJson.Write(Path.Combine(store.Runs, TickError), err);
                // the failure toast names the project always, even when the service runs one project
                Toasts.Add(ToastTexts.Items(cfg, [new JsonObject { ["kind"] = "error", ["text"] = text }], store.ProjectName(cfg),
                    ToastPanelOf(store)));
            }
        }
#pragma warning disable CA1031 // the note of a failure must not fail the loop
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private ToastPanel? ToastPanelOf(Store store) =>
        ToastTexts.PanelOf(store, ServiceState.PanelUrl(ServiceState.Info()), Seams.AppLinks());
}
