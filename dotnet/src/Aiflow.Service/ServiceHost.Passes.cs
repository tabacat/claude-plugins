using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Sessions;

namespace Aiflow.Service;

/// <summary>The passes over the projects of the registry: the rounds, their locks and their failures.</summary>
public sealed partial class ServiceHost
{
    private readonly Dictionary<string, FileLock> _held = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _nextAt = new(StringComparer.Ordinal);
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private readonly HashSet<string> _migrated = new(StringComparer.Ordinal);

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
    /// settings (<see cref="GlobalSettings"/>) unless <paramref name="forced"/>. A failure is written to
    /// <c>tick_error.json</c> and notified from the second in a row. → true when the pass ran (also when it failed).
    /// </summary>
    public bool TickProject(string root, bool forced, bool many)
    {
        var k = PanelLinks.ProjectKey(root);
        var store = new Store(root, Seams.Clock);
        if (!store.Initialized)
        {
            return false;
        }

        if (!_held.ContainsKey(k))
        {
            var monitor = new FileLock(Path.Combine(store.Runs, "monitor.lock"), staleMinutes: 0, Seams.Clock);
            if (!monitor.Acquire())
            {
                var other = ServiceState.ForeignMonitor(store);
                if (other != 0 && _warned.Add(k))
                {
                    store.Event("error", null, Lang.L(
                        $"проект ведёт монитор сессии старой версии (pid {other}), служба его не трогает: aiflow stop в каталоге проекта или перезапустите ту сессию",
                        $"the project is run by a session monitor of an older version (pid {other}); the service leaves it alone: run aiflow stop in the project folder or restart that session"));
                }

                return false;
            }

            _held[k] = monitor;
            _warned.Remove(k);
        }

        if (!forced && Now < _nextAt.GetValueOrDefault(k, 0))
        {
            return false;
        }

        var cfg = Settings.DefaultConfig();
        var ran = true;
        var project = many ? CliName(root) : null;
        try
        {
            cfg = store.Config();
            var events = Seams.Tick(store);
            Errors.Remove(k);
            // always, not only when this service remembers the failure: after a restart the note would hang forever
            File.Delete(Path.Combine(store.Runs, TickError));
            if (events.Count > 0)
            {
                Feed.Changed(); // the panel updates at once, not at the end of the round
            }

            Toasts.Add(ToastTexts.Items(cfg, events, project, ToastPanelOf(store)));
        }
        catch (TickBusy)
        {
            ran = false; // a pass already runs (aiflow tick by hand): next time
        }
#pragma warning disable CA1031 // a failing project must not stop the service and the other projects
        catch (Exception e)
#pragma warning restore CA1031
        {
            Failed(store, k, cfg, e, project);
        }

        _nextAt[k] = Now + GlobalSettings.Read().TickSeconds;
        return ran;
    }

    /// <summary>
    /// Renames the state folder of an earlier version (<c>runs/</c>) to <c>.aiflow/</c> and adds the new settings keys
    /// to <c>.aiflow/config.json</c>, once per start of the service.
    /// </summary>
    public void MigrateConfig(string root)
    {
        var name = CliName(root);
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
            LogLine($"{name}: папка runs/ не переименована в .aiflow/: {e.Message}");
        }

        try
        {
            var st = new Store(root, Seams.Clock);
            var added = st.MigrateConfig();
            if (added.Count > 0)
            {
                st.Event("config", null, Lang.L($"aiflow {BuildInfo.Current}: в .aiflow/config.json добавлены настройки ",
                    $"aiflow {BuildInfo.Current}: new settings added to .aiflow/config.json: ") + string.Join(", ", added));
                LogLine($"{name}: в .aiflow/config.json добавлено {string.Join(", ", added)}");
            }

            foreach (var text in st.NewAdvice().Values)
            {
                st.Event("config", null, Lang.L("настройка из прежней версии — " + text + ". Поменять: .aiflow/config.json",
                    "a setting from an earlier version: " + text + ". To change it: .aiflow/config.json"));
            }
        }
        catch (Exception e)
        {
            LogLine($"{name}: не удалось обновить .aiflow/config.json: {e.Message}");
        }
#pragma warning restore CA1031
    }

    /// <summary>One round of the loop: the passes of every project of the registry, then the notifications.</summary>
    public void Round(string startedAt)
    {
        var forced = Wake.IsSet;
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
        foreach (var k in _held.Keys.Where(k => !keys.Contains(k)).ToList())
        {
            _held[k].Release();
            _held.Remove(k);
        }

        var many = roots.Count > 1;
        TickRound(roots, forced, (root, force) =>
        {
            if (_migrated.Add(PanelLinks.ProjectKey(root)))
            {
                MigrateConfig(root);
            }

            if (TickProject(root, force, many))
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
        });
        Toasts.Flush();
    }

    /// <summary>Releases the <c>monitor.lock</c> of every project this service holds.</summary>
    public void ReleaseProjects()
    {
        foreach (var held in _held.Values)
        {
            held.Release();
        }

        _held.Clear();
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

        var prev = Errors.GetValueOrDefault(k) ?? [];
        var err = Errors[k] = new JsonObject
        {
            ["text"] = text,
            ["count"] = (JsonRead.Int(prev["count"]) ?? 0) + 1,
            ["since"] = JsonRead.Truthy(prev["since"]) ? JsonRead.Str(prev["since"]) : Time.Iso(Seams.Clock),
            ["at"] = Time.Iso(Seams.Clock),
            ["notified"] = JsonRead.Truthy(prev["notified"]),
        };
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
                Toasts.Add(ToastTexts.Items(cfg, [new JsonObject { ["kind"] = "error", ["text"] = text }], CliName(store.Root),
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

    private static string CliName(string root) => Path.GetFileName(RealPath.Pure(root).TrimEnd('/', '\\'));
}
