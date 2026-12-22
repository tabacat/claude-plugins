using System.Net.Sockets;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server;
using Aiflow.Server.Modes;
using Aiflow.Service.Actions;
using Aiflow.Service.Terminal;
using Aiflow.Tools;
using Aiflow.View;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aiflow.Service;

/// <summary>
/// The loop of the aiflow service (<c>serve</c> of <c>aiflow_service.py</c>): passes over every project of the registry
/// and the shared panel. One instance holds what Python keeps in module globals: the change feed, the projects to pass
/// at once, the notifications and the tasks taken up in the panel.
/// </summary>
public sealed class ServiceHost : IEventSink
{
    /// <summary><c>TICK_ERROR</c>: the failure of the last pass of a project; the panel shows it.</summary>
    public const string TickError = "tick_error.json";

    /// <summary><c>TICK_ERROR_NOTIFY_AFTER</c>: notify from the second failure in a row.</summary>
    public const int TickErrorNotifyAfter = 2;

    /// <summary>Seconds between the checks for a newer app release (6 h). The update itself is never silent.</summary>
    public const double UpdateCheck = 6 * 3600;

    /// <summary><c>PANEL_RETRY_SECONDS</c>: a busy port is tried again after so long.</summary>
    public const double PanelRetrySeconds = 30;

    private readonly object _urgentGate = new();
    private readonly SortedSet<string> _urgent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FileLock> _held = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _nextAt = new(StringComparer.Ordinal);
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private readonly HashSet<string> _migrated = new(StringComparer.Ordinal);
    private volatile bool _stopping;
    private readonly Lazy<Limits.LimitsMonitor> _limits;
    private Node.INodeClient? _node;

    public ServiceHost(ServiceSeams? seams = null)
    {
        Seams = seams ?? new ServiceSeams();
        State = new ServiceState(Seams);
        Toasts = new ToastQueue(Seams, Feed);
        Sessions = new SessionCache(Seams);
        _limits = new Lazy<Limits.LimitsMonitor>(() => new Limits.LimitsMonitor(Seams, AiflowPaths.Home(), () => Client.Projects(),
            Hurry, () => ToastTexts.Link(new ToastPanel(ServiceState.PanelUrl(ServiceState.Info()), AppLinks: Seams.AppLinks())),
            log: LogLine));
    }

    /// <summary>The usage limits of the subscriptions: <c>limits</c> of <c>/api/state</c>, notifications, the pause.</summary>
    public Limits.LimitsMonitor Limits => _limits.Value;

    public ServiceSeams Seams { get; }

    public ServiceState State { get; }

    /// <summary><c>changed</c> / <c>wait_changed</c>.</summary>
    public ChangeFeed Feed { get; } = new();

    /// <summary>The wake of the loop: a pass now (set by the panel and by events).</summary>
    public ManualResetEventSlim Wake { get; } = new(false);

    public ToastQueue Toasts { get; }

    public SessionCache Sessions { get; }

    /// <summary>The panel state cache, one for the panel and the hub node of this service.</summary>
    public Aiflow.View.StateCache StateCache { get; } = new();

    /// <summary>The failures of the last passes by project key (<c>errors</c> of <c>serve</c>).</summary>
    public Dictionary<string, JsonObject> Errors { get; } = new(StringComparer.Ordinal);

    /// <summary>The panel in this process, or null before <see cref="Serve"/>.</summary>
    public PanelHost? Panel { get; private set; }

    private ServiceClient Client => State.Client;

    private double Now => ToastQueue.Seconds(Seams.Clock);

    /// <summary>Ends <see cref="Serve"/> at the end of the current round.</summary>
    public void RequestStop()
    {
        _stopping = true;
        Wake.Set();
    }

    /// <summary><c>hurry</c>: pass this project at once, between the projects of the current round.</summary>
    public void Hurry(string root)
    {
        lock (_urgentGate)
        {
            _urgent.Add(PanelLinks.ProjectKey(root));
        }

        Wake.Set();
    }

    /// <summary><c>take_urgent</c>: the keys of the hurried projects, sorted; the set is emptied.</summary>
    public List<string> TakeUrgent()
    {
        lock (_urgentGate)
        {
            var keys = _urgent.ToList();
            _urgent.Clear();
            return keys;
        }
    }

    /// <summary>
    /// <c>tick_round</c>: one round over the projects, <paramref name="tick"/>(root, forced). A hurried project is passed
    /// at once, between the projects; its usual turn in the same round does not come again. → the keys in pass order.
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
    /// <c>_tick_project</c>: a pass of one project under its <c>monitor.lock</c>, at most once per <c>tick_seconds</c> of
    /// the service settings (<see cref="GlobalSettings"/>) unless <paramref name="forced"/>. A failure is written to <c>tick_error.json</c> and notified from the second in
    /// a row. → true when the pass ran (also when it failed).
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

    /// <summary><c>_migrate_config</c>: the new settings keys into <c>.aiflow/config.json</c>, once per start of the service.</summary>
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

    /// <summary><c>_migrate_seen</c>: the delivered annotations of <c>agentation.json</c> move into <c>events-seen.json</c>.</summary>
    public static void MigrateSeen()
    {
        var home = ServiceClient.Home();
        var old = Path.Combine(home, "agentation.json");
        if ((PyJson.Read(old) as JsonObject)?["seen"] is not JsonObject keys || keys.Count == 0)
        {
            return;
        }

        var file = Path.Combine(home, "events-seen.json");
        var data = PyJson.Read(file) as JsonObject ?? [];
        var seen = new JsonObject();
        foreach (var (key, value) in keys)
        {
            seen[$"agentation:{key}"] = value?.DeepClone();
        }

        foreach (var (key, value) in data["seen"] as JsonObject ?? [])
        {
            seen[key] = value?.DeepClone();
        }

        data["seen"] = seen;
        PyJson.Write(file, data);
        File.Delete(old);
    }

    /// <summary>
    /// <c>sources_config</c>: the external event sources (<c>sources</c> of <c>config.json</c> of the home), by default
    /// agentation; <c>agentation_url</c> is the setting of an earlier version (empty: off).
    /// </summary>
    public static List<JsonObject> SourcesConfig()
    {
        var cfg = ServiceClient.GlobalConfig();
        if (cfg["sources"] is JsonArray list)
        {
            return [.. list.OfType<JsonObject>().Where(x => Py.Truthy(x["type"]))];
        }

        if (cfg.ContainsKey("agentation_url"))
        {
            return Py.Truthy(cfg["agentation_url"])
                ? [new JsonObject { ["type"] = "agentation", ["url"] = cfg["agentation_url"]!.DeepClone() }]
                : [];
        }

        return [new JsonObject { ["type"] = "agentation" }];
    }

    /// <summary>The newer app version that the last update check found; null: none or not checked.</summary>
    public string? NewerRelease { get; private set; }

    /// <summary>
    /// Checks the app releases (<see cref="ServiceSeams.CheckUpdate"/>) and writes one log line for a version not seen
    /// before. Applies nothing: the user updates from the panel or with <c>aiflow update</c>.
    /// </summary>
    public void CheckRelease()
    {
#pragma warning disable CA1031 // a failed check (no network, not installed) must not stop the service
        try
        {
            var r = Seams.CheckUpdate();
            var latest = Py.Truthy(r["update"]) ? Py.Str(r["latest"]) : null;
            if (latest is not null && latest != NewerRelease)
            {
                LogLine($"доступна версия aiflow {latest} (сейчас {BuildInfo.Current}): обновить — в панели или aiflow update");
            }

            NewerRelease = latest;
        }
        catch (Exception e)
        {
            LogLine($"проверка обновления не удалась: {e.Message}");
        }
#pragma warning restore CA1031
    }

    /// <summary><c>notify_token</c>.</summary>
    public string NotifyToken() => ServiceClient.NotifyToken();

    /// <summary><c>submit_event</c>: an external event becomes an amendment of a task; the loop wakes.</summary>
    public JsonObject Submit(JsonObject ev) =>
        Events.Submit(Client.Projects(), ev, ServiceClient.Home(), Wake.Set, Seams.Clock);

    /// <summary><c>?source=</c> of <c>/api/notify</c>: the webhook of the adapter, null when the source has none.</summary>
    public List<JsonObject>? Webhook(string source, JsonObject body, IReadOnlyDictionary<string, string> query) =>
        EventAdapters.Of(source)?.Webhook(body, query, () => Client.Projects());

    /// <summary><c>_warm_daily</c>: reads the session logs of the charts while nobody waits for them.</summary>
    public void WarmDaily(int days = 90)
    {
        foreach (var root in Client.Projects())
        {
            try
            {
                var st = new Store(root, Seams.Clock);
                if (st.Initialized)
                {
                    Daily.Build(st, days, clock: Seams.Clock);
                }
            }
#pragma warning disable CA1031 // the warm-up is not work: an error in it must break nothing
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }

    /// <summary>
    /// <c>serve</c>: the loop of the service. Takes the guard of the home (<see cref="ServiceInstance"/>; a running
    /// service of an older version gets <c>stop</c> and is replaced, the same or a newer one: "already running", 0),
    /// then <c>service.lock</c> (a service of 2.0.x has no guard: an older one is stopped by its pid without its children,
    /// the same or a newer one: 0), starts the panel and the pipe and passes the projects until <see cref="RequestStop"/>
    /// or <c>stop</c> of the pipe.
    /// </summary>
    public int Serve()
    {
        var home = ServiceClient.Home();
        Directory.CreateDirectory(home);
        State.SettleLang();
        if (TakeGuard(home) is not { } guard)
        {
            return 0;
        }

        var serviceLock = State.Lock();
        var extra = new JsonObject { ["version"] = BuildInfo.Version, ["build"] = BuildInfo.Current };
        if (!serviceLock.Acquire(extra: extra))
        {
            var other = serviceLock.Data() ?? [];
            var older = ServiceState.OlderService(other, Seams.OwnVersion);
            if (older)
            {
                // a service of an older version without the guard runs (2.0.x): replace it
                LogLine($"служба aiflow {ServiceState.BuildOf(other)} (pid {PidOf(other)}) старше {BuildInfo.Current}: останавливаю её и запускаюсь");
                State.Stop(markDown: false);
            }

            if (!older || !serviceLock.Acquire(waitSeconds: 10, extra: (JsonObject)extra.DeepClone()))
            {
                other = serviceLock.Data() ?? other;
                LogLine($"служба aiflow уже работает (pid {PidOf(other)}, версия {ServiceState.BuildOf(other)})");
                guard.ReleaseMutex();
                guard.Dispose();
                return 0;
            }
        }

        void OnCancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            RequestStop();
        }

        void OnExit(object? sender, EventArgs e) => RequestStop();
        Console.CancelKeyPress += OnCancel;
        AppDomain.CurrentDomain.ProcessExit += OnExit;
        var (meterStore, meterWarmer) = StartMeter(home);
        ServiceClient.RestrictTokens();
        Panel = new PanelHost(this);
        ServiceChannel? channel = null;
        try
        {
            Panel.Ensure();
            WriteInfo();
            // after service.json: a client that has the answer of ping finds the port in it
            channel = new ServiceChannel(ServiceInstance.PipeName(home), Answer);
            channel.Start();
            StartUpSteps();
            var tray = Seams.StartTray(Panel.Running ? Panel.Port : 0);
            StartSources();
            // the client of the server has its own threads: queue passes never wait for the network; without
            // node.json it only waits for a join
            _node = Seams.StartNode(this);
            LogLine($"служба aiflow {BuildInfo.Current} запущена, панель: "
                + (ServiceState.PanelUrl(ServiceState.Info()) is { Length: > 0 } url ? url
                    : Panel.Error.Length > 0 ? "не запущена" : "выключена")); // the reason is logged by the panel
            var startedAt = Time.Iso(Seams.Clock);
            double? checkedAt = null;
            while (!_stopping)
            {
                if (!BuildInfo.IsDev && (checkedAt is null || Now - checkedAt >= UpdateCheck))
                {
                    // the network must not hold the passes: the check runs beside the loop
                    checkedAt = Now;
                    ThreadPool.QueueUserWorkItem(_ => CheckRelease());
                }

                var hadPanel = Panel.Running;
                var hadPort = Panel.Port;
                var hadError = Panel.Error;
                Panel.Ensure();
                if (Panel.Running != hadPanel || Panel.Port != hadPort)
                {
                    // service.json carries the new address: the clients read it, and a running tray takes the port
                    // from it on each poll (Sync-Url in the tray script); a tray that is not running yet starts here
                    WriteInfo();
                    tray = tray || Seams.StartTray(Panel.Port);
                }
                else if (Panel.Error != hadError)
                {
                    WriteInfo();
                }

                Round(startedAt);
                Wake.Wait(TimeSpan.FromSeconds(5));
            }

            return 0;
        }
        finally
        {
            channel?.Dispose();
            Console.CancelKeyPress -= OnCancel;
            AppDomain.CurrentDomain.ProcessExit -= OnExit;
            _node?.Close(TimeSpan.Zero);
            _node = null;
            foreach (var held in _held.Values)
            {
                held.Release();
            }

            _held.Clear();
            Panel.Dispose();
            SessionMeter.Defer(null);
            meterWarmer.Dispose();
            meterStore?.Dispose();
            var info = Path.Combine(home, "service.json");
            if ((Py.Int((PyJson.Read(info) as JsonObject)?["pid"]) ?? 0) == Environment.ProcessId)
            {
                File.Delete(info);
            }

            serviceLock.Release();
            guard.ReleaseMutex();
            guard.Dispose();
        }
    }

    /// <summary>
    /// The session meter of the service: the numbers stored in <c>aiflow.db</c> go into its cache, and the panel state
    /// reads only the cache; stale sessions are computed by the background warmer, which stores them and wakes
    /// <c>/api/wait</c>. Without the store the warmer still computes, only nothing survives a restart.
    /// </summary>
    private (SessionStore? Store, MeterWarmer Warmer) StartMeter(string home)
    {
        var store = SessionStore.Open(home, LogLine);
        if (store is not null)
        {
            try
            {
                store.SeedMeter();
            }
            catch (Microsoft.Data.Sqlite.SqliteException e)
            {
                LogLine($"{SessionStore.FileName}: {e.Message}");
            }
        }

        var warmer = new MeterWarmer(store is null ? null : (sid, row) => store.Save(sid, row, Seams.Clock), Feed.Changed, Seams.Clock);
        SessionMeter.Defer(warmer);
        warmer.Start();
        return (store, warmer);
    }

    /// <summary>
    /// The guard of the home for this service, or null when another service keeps it. A held guard: <c>ping</c> (up to
    /// 20 s: the other one may still be starting); an older service gets <c>stop</c>, then up to 10 s for the guard,
    /// then its pid is killed (without its children) and the guard waited for again.
    /// </summary>
    private Mutex? TakeGuard(string home)
    {
        if (ServiceInstance.Acquire(home, TimeSpan.Zero) is { } free)
        {
            return free;
        }

        var deadline = Seams.Clock.GetUtcNow().AddSeconds(20);
        JsonObject? other;
        while ((other = ServiceInstance.Ping(home, TimeSpan.FromSeconds(1))) is null)
        {
            if (ServiceInstance.Acquire(home, TimeSpan.Zero) is { } gone)
            {
                return gone; // it ended meanwhile
            }

            if (Seams.Clock.GetUtcNow() >= deadline)
            {
                LogLine("служба aiflow уже работает, но не отвечает: этот запуск завершён");
                return null;
            }

            Seams.Sleep(TimeSpan.FromSeconds(1));
        }

        if (!ServiceState.OlderService(other, Seams.OwnVersion))
        {
            LogLine($"служба aiflow уже работает (pid {PidOf(other)}, версия {ServiceState.BuildOf(other)})");
            return null;
        }

        LogLine($"служба aiflow {ServiceState.BuildOf(other)} (pid {PidOf(other)}) старше {BuildInfo.Current}: останавливаю её и запускаюсь");
        ServiceInstance.Send(home, new JsonObject { ["cmd"] = "stop" });
        if (ServiceInstance.Acquire(home, TimeSpan.FromSeconds(10)) is { } stopped)
        {
            return stopped;
        }

        Seams.Kill(Py.Int(other["pid"]) ?? 0, false);
        if (ServiceInstance.Acquire(home, TimeSpan.FromSeconds(10)) is { } killed)
        {
            return killed;
        }

        LogLine($"служба aiflow {ServiceState.BuildOf(other)} (pid {PidOf(other)}) не остановилась: этот запуск завершён");
        return null;
    }

    /// <summary>
    /// The answer of the pipe (<see cref="ServiceChannel"/>): <c>ping</c> → this service; <c>show</c> → the window of the
    /// address (the panel without one) through <see cref="ServiceSeams.OpenWindow"/>; <c>panel_link</c> → the one-time
    /// sign-in link of the panel address (<see cref="ServiceState.SignInLink"/>), for the desktop shell; <c>stop</c> → the
    /// normal end.
    /// </summary>
    public JsonObject Answer(JsonObject request)
    {
        var cmd = Py.AsString(request["cmd"]);
        switch (cmd)
        {
            case "ping":
                return new JsonObject
                {
                    ["ok"] = true,
                    ["pid"] = Environment.ProcessId,
                    // version: numeric (the protocol and old clients parse it); build: the full version to compare
                    ["version"] = BuildInfo.Numeric(Seams.OwnVersion),
                    ["build"] = Seams.OwnVersion,
                    ["session"] = ServiceInstance.Session(),
                    ["url"] = ServiceState.PanelUrl(ServiceState.Info()),
                };
            case "show":
                var url = Py.AsString(request["url"]) is { Length: > 0 } given ? given : ServiceState.PanelUrl(ServiceState.Info());
                if (url.Length == 0)
                {
                    return ServiceChannel.Error("the panel is turned off");
                }

                if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
                {
                    return ServiceChannel.Error("not an http address: " + url);
                }

                return Show(url);
            case "panel_link":
                var page = Py.AsString(request["url"]) is { Length: > 0 } asked ? asked : ServiceState.PanelUrl(ServiceState.Info());
                return page.Length == 0
                    ? ServiceChannel.Error("the panel is turned off")
                    : new JsonObject { ["ok"] = true, ["url"] = ServiceState.SignInLink(page) };
            case "hurry":
                // a local event (a session turn, a review, a queue command): pass that project at once. An unknown
                // root is not hurried; the reply says so.
                var hurryRoot = Py.AsString(request["root"]) ?? string.Empty;
                if (hurryRoot.Length == 0)
                {
                    return ServiceChannel.Error("hurry needs a root");
                }

                var hurryKey = PanelLinks.ProjectKey(hurryRoot);
                var known = Client.Projects().Any(r => PanelLinks.ProjectKey(r) == hurryKey);
                if (known)
                {
                    Hurry(hurryRoot);
                }

                return new JsonObject { ["ok"] = true, ["hurried"] = known };
            case "stop":
                LogLine("служба aiflow: команда stop");
                RequestStop();
                return new JsonObject { ["ok"] = true };
            default:
                return ServiceChannel.Error($"unknown command: {cmd ?? "(none)"}");
        }
    }

    /// <summary>How long the reply to <c>show</c> waits for the window: its start through WMI may take seconds, and the client exits at once.</summary>
    public static readonly TimeSpan ShowWait = TimeSpan.FromSeconds(1.5);

    // show: the window opens beside the channel; the reply says how when it opened in time, else that it is opening
    private JsonObject Show(string url)
    {
        var open = Task.Run(() => Seams.OpenWindow(url));
        try
        {
            if (open.Wait(ShowWait))
            {
                return new JsonObject { ["ok"] = true, ["how"] = open.Result };
            }
        }
        catch (AggregateException e)
        {
            return ServiceChannel.Error((e.InnerException ?? e).Message);
        }

        _ = open.ContinueWith(
            t => LogLine($"окно панели не открылось: {(t.Exception?.InnerException ?? t.Exception)?.Message}"),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return new JsonObject { ["ok"] = true, ["how"] = Lang.L("окно открывается", "the window is opening") };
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
                    // `except OSError: pass`: the pass count of the node never stops the service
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

    /// <summary><c>_write_info</c>: <c>service.json</c> with the pid, the version, the panel port and its error.</summary>
    public void WriteInfo()
    {
        PyJson.Write(Path.Combine(ServiceClient.Home(), "service.json"), new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["version"] = BuildInfo.Version,
            ["build"] = BuildInfo.Current,
            ["script"] = Seams.Executable ?? string.Empty,
            ["port"] = Panel is { Running: true } ? Panel.Port : 0,
            ["panel_error"] = Panel?.Error ?? string.Empty,
            ["started_at"] = Time.Iso(Seams.Clock),
        });
    }

    /// <summary>
    /// <c>relay_events</c>: the session monitor. Starts the service and retells the events of its project to
    /// <paramref name="stdout"/>; decides nothing. A fallen service is started again; one stopped by the user
    /// (<c>aiflow down</c>) is reported and the monitor ends.
    /// </summary>
    public int RelayEvents(Store store, TextWriter stdout)
    {
        var events = Path.Combine(store.Runs, "events.jsonl");
        long pos = File.Exists(events) ? new FileInfo(events).Length : 0;
        long.TryParse(Environment.GetEnvironmentVariable("CLAUDE_PID"), out var owner);
        if (Environment.GetEnvironmentVariable("CLAUDE_CODE_SESSION_ID") is { Length: > 0 } session)
        {
            // this session is the coordinator of the project: "Give a task" in the panel opens it
            try
            {
                PyJson.Write(Path.Combine(store.Runs, "orchestrator.json"),
                    new JsonObject { ["session_id"] = session, ["pid"] = owner, ["at"] = Time.Iso(Seams.Clock) });
            }
            catch (IOException)
            {
            }
        }

        Client.Register(store.Root);
        if (ServiceState.ForeignMonitor(store) is var other and not 0)
        {
            Seams.Kill(other, true); // a monitor of an older session holds the project: the service needs it no more
        }

        void Say(string line)
        {
            stdout.Write(line + "\n");
            stdout.Flush();
        }

        JsonObject data;
        try
        {
            data = State.Ensure();
        }
        catch (AiflowError e)
        {
            Say($"[aiflow] {e.Message}");
            return 1;
        }

        if (Settings.NotifyStatus(store.Config()))
        {
            var url = ServiceState.PanelUrl(data);
            var note = url.Length > 0 ? Lang.L($"; панель: {url}", $"; panel: {url}")
                : Py.Truthy(data["panel_error"]) ? Lang.L($"; панель недоступна: {Py.Str(data["panel_error"])}", $"; panel unavailable: {Py.Str(data["panel_error"])}")
                : string.Empty;
            Say(Lang.L($"[aiflow] монитор запущен{note}", $"[aiflow] monitor started{note}"));
        }

        var checkedAt = Now;
        while (true)
        {
            Seams.Sleep(TimeSpan.FromSeconds(2));
            if (owner != 0 && !ProcessInfo.PidAlive(owner))
            {
                return 0;
            }

            if (Now - checkedAt > 60)
            {
                // the service runs but is older than this app (updated while this session ran): replace it
                checkedAt = Now;
                if (State.Outdated(ServiceState.Info()) && !ServiceState.StoppedByUser())
                {
                    try
                    {
                        State.Ensure();
                    }
                    catch (AiflowError)
                    {
                    }
                }
            }

            if (ServiceState.Info() is null)
            {
                if (ServiceState.StoppedByUser())
                {
                    if (Settings.NotifyStatus(store.Config()))
                    {
                        Say(Lang.L("[aiflow] служба остановлена командой aiflow down; продолжить — aiflow up или /aiflow:resume",
                            "[aiflow] the service was stopped with aiflow down; to go on: aiflow up or /aiflow:resume"));
                    }

                    return 0;
                }

                Seams.Sleep(TimeSpan.FromSeconds(3)); // the service may be restarting with a new version
                if (ServiceState.Info() is null)
                {
                    try
                    {
                        State.Ensure();
                    }
                    catch (AiflowError e)
                    {
                        if (Settings.NotifyStatus(store.Config()))
                        {
                            Say(Lang.L($"[aiflow] монитор остановился: {e.Message}", $"[aiflow] monitor stopped: {e.Message}"));
                        }

                        return 1;
                    }
                }
            }

            if (!File.Exists(events))
            {
                continue;
            }

            var size = new FileInfo(events).Length;
            if (size < pos)
            {
                pos = 0; // the events file was made anew
            }

            if (size <= pos)
            {
                continue;
            }

            byte[] chunk;
            using (var f = new FileStream(events, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                f.Seek(pos, SeekOrigin.Begin);
                using var buffer = new MemoryStream();
                f.CopyTo(buffer);
                chunk = buffer.ToArray();
            }

            var end = Array.LastIndexOf(chunk, (byte)'\n') + 1;
            pos += end;
            var cfg = store.Config();
            foreach (var line in System.Text.Encoding.UTF8.GetString(chunk, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                JsonObject? ev;
                try
                {
                    ev = JsonNode.Parse(line) as JsonObject;
                }
                catch (System.Text.Json.JsonException)
                {
                    continue;
                }

                if (ev is not null && Settings.ShouldNotify(cfg, ev["kind"] is null ? string.Empty : Py.Str(ev["kind"])))
                {
                    Say($"[aiflow] {(ev["text"] is null ? string.Empty : Py.Str(ev["text"]))}");
                }
            }
        }
    }

    // _start_sources: each known source on its own thread
    private void StartSources()
    {
        MigrateSeen();
        foreach (var cfg in SourcesConfig())
        {
            var type = Py.Str(cfg["type"]);
            if (!Seams.Sources.TryGetValue(type, out var source))
            {
                LogLine($"источник событий '{type}' неизвестен");
                continue;
            }

            new Thread(() => source(cfg, Client.Projects, Submit, LogLine)) { IsBackground = true, Name = $"source-{type}" }.Start();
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

        var prev = Errors.GetValueOrDefault(k) ?? [];
        var err = Errors[k] = new JsonObject
        {
            ["text"] = text,
            ["count"] = (Py.Int(prev["count"]) ?? 0) + 1,
            ["since"] = Py.Truthy(prev["since"]) ? Py.Str(prev["since"]) : Time.Iso(Seams.Clock),
            ["at"] = Time.Iso(Seams.Clock),
            ["notified"] = Py.Truthy(prev["notified"]),
        };
        try
        {
            // the panel shows the failure on the project card until a pass goes through
            PyJson.Write(Path.Combine(store.Runs, TickError), err);
            if (!Py.Truthy(prev["text"]) || Py.Str(prev["text"]) != text)
            {
                store.Event("error", null, text); // into the log once, until the error changes
            }

            Feed.Changed();
            // a notification only when the failure repeats, and not in the quiet time after a sleep
            if ((Py.Int(err["count"]) ?? 0) >= TickErrorNotifyAfter && !Py.Truthy(err["notified"]) && !Toasts.Quiet())
            {
                err["notified"] = true;
                PyJson.Write(Path.Combine(store.Runs, TickError), err);
                // the failure toast names the project always, even when the service runs one project
                Toasts.Add(ToastTexts.Items(cfg, [new JsonObject { ["kind"] = "error", ["text"] = text }], CliName(store.Root),
                    ToastPanelOf(store)));
            }
        }
#pragma warning disable CA1031 // as in Python: the note of a failure must not fail the loop
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>
    /// The steps of <c>serve</c> after <c>service.json</c> is written: on Windows the old Start menu shortcut goes and
    /// <c>aiflow://</c> is registered (the buttons of the notifications: an http address would open the browser, not the
    /// app) and a missing or stale AppUserModelId of the notifications is written again (in every build, dev too);
    /// everywhere the traces of the old delivery go (launchers, the old terminal command) and a removed or stale
    /// autostart comes back pointing at this executable. Each failure is one line of the log, and the service starts
    /// anyway.
    /// </summary>
    public void StartUpSteps()
    {
#pragma warning disable CA1031 // as in Python: no start-up step may stop the service
        if (Seams.Platform == "windows")
        {
            try
            {
                Seams.DropOldShortcut();
            }
            catch (Exception e)
            {
                LogLine($"старый ярлык aiflow не удалён: {e.Message}");
            }

            try
            {
                if (Seams.RegisterProtocol(true))
                {
                    LogLine($@"адреса aiflow://… открывает эта служба (HKCU\{PanelLinks.ProtocolKey})");
                }
            }
            catch (Exception e)
            {
                LogLine($"адреса aiflow://… не зарегистрированы: {e.Message}");
            }

            try
            {
                if (Seams.RegisterToastApp())
                {
                    LogLine($@"уведомления показываются от имени aiflow (HKCU\{Desktop.ToastAppId.Key})");
                }
            }
            catch (Exception e)
            {
                LogLine($"отправитель уведомлений aiflow не зарегистрирован: {e.Message}");
            }
        }

        try
        {
            if (Seams.CleanLegacy() is { Count: > 0 } gone)
            {
                LogLine("убраны следы старой поставки: " + string.Join(", ", gone));
            }
        }
        catch (Exception e)
        {
            LogLine($"следы старой поставки не убраны: {e.Message}");
        }

        try
        {
            if (Seams.HealAutostart() is { Length: > 0 } healed)
            {
                LogLine(healed);
            }
        }
        catch (Exception e)
        {
            LogLine($"автозапуск не восстановлен: {e.Message}");
        }
#pragma warning restore CA1031
    }

    private ToastPanel? ToastPanelOf(Store store) =>
        ToastTexts.PanelOf(store, ServiceState.PanelUrl(ServiceState.Info()), Seams.AppLinks());

    private static string CliName(string root) => Path.GetFileName(PyPath.Pure(root).TrimEnd('/', '\\'));

    private static string PidOf(JsonObject data) => Py.Truthy(data["pid"]) ? Py.Str(data["pid"]) : "?";

    /// <summary>One line of the service log, after the time stamp.</summary>
    public void LogLine(string line)
    {
        Seams.WriteLog(line);
    }
}

/// <summary>
/// <c>_Panel</c>: the web server of the service in local mode on <c>127.0.0.1:&lt;ui_port&gt;</c> (<c>0</c>: off). A start
/// that fails (a busy or refused port, any other error) leaves the service without the panel, <see cref="Error"/> says
/// why, and it is tried again after 30 s. A changed
/// <c>ui_port</c> of the service settings moves the panel to the new port without a restart of the service.
/// </summary>
public sealed class PanelHost(ServiceHost host) : IDisposable
{
    private WebApplication? _app;
    private double _tried = double.NegativeInfinity;

    /// <summary>The port of the service settings (<c>ui_port</c> of <see cref="GlobalSettings"/>) the panel runs or will run on.</summary>
    public int Port { get; private set; } = GlobalSettings.Read().UiPort;

    /// <summary>Why the panel does not run, or empty.</summary>
    public string Error { get; private set; } = string.Empty;

    public bool Running => _app is not null;

    /// <summary>
    /// The web app of a panel: the projects of <paramref name="roots"/>, the actions (<see cref="PanelActions"/>), the
    /// session cache and the event sink of <paramref name="host"/> (null: the one-project panel of <c>aiflow ui</c>).
    /// <paramref name="sessions"/>: the session cache of a panel without the service (the service panel uses the cache of
    /// its host). <paramref name="seams"/>: the programs and the desktop of the actions (null: those of the host, else the
    /// real ones). One terminal host (<see cref="TerminalHost"/>) serves both the terminal routes and the actions that
    /// open sessions in the panel; the end of the app kills its programs. No request is logged: the address of a
    /// terminal WebSocket holds the panel token.
    /// </summary>
    public static WebApplication Build(string token, int port, bool service, Func<IEnumerable<string>> roots, TimeProvider clock,
        ServiceHost? host, Action? wake = null, ISessionCache? sessions = null, ServiceSeams? seams = null)
    {
        var builder = WebHost.CreateBuilder([]);
        builder.Logging.ClearProviders();
        var projects = new LocalProjects(roots, clock, sessions: sessions ?? host?.Sessions, cache: host?.StateCache,
            log: host is null ? null : host.LogLine);
        // the service writes the registry of its attach consoles: the queue tells by it a session watched in the panel
        var terminals = new TerminalHost(clock, log: host is null ? null : host.LogLine,
            registry: host is null ? null : PanelAttaches.DefaultPath());
        builder.Services.AddSingleton(clock);
        builder.Services.AddSingleton<IProjectSource>(projects);
        builder.Services.AddSingleton<IActionTarget>(ActionsOf(projects, host, wake, seams ?? host?.Seams ?? new ServiceSeams { Clock = clock }, terminals));
        builder.Services.AddSingleton<IPanelTools>(new PanelTools(clock));
        builder.Services.AddSingleton<IPanelNode>(new Node.PanelNode());
        builder.Services.AddSingleton<ITerminalHost>(terminals);
        builder.Services.AddSingleton<ISessionFeed>(new Sessions.SessionFeed());
        if (host is not null)
        {
            builder.Services.AddSingleton(host.Feed);
            builder.Services.AddSingleton<IEventSink>(host);
            builder.Services.AddSingleton<Server.Panel.IPanelLimits>(host.Limits);
        }

        var app = WebHost.Build(builder, AuthMode.Local(token, port, service));
        // an instance given to the container is not disposed by it
        app.Lifetime.ApplicationStopping.Register(terminals.Dispose);
        return app;
    }

    /// <summary>
    /// The actions of a panel: the handlers of <see cref="PanelActions"/> over <paramref name="projects"/>; the service
    /// panel hurries its projects, forgets them in its registry and is told which tasks the user took up.
    /// <paramref name="terminals"/>: the terminals of the panel (<c>target: "panel"</c>); null: sessions open only in an
    /// external terminal.
    /// </summary>
    public static LocalActions ActionsOf(LocalProjects projects, ServiceHost? host, Action? wake, ServiceSeams seams,
        ITerminalHost? terminals = null)
    {
        var context = host is null
            ? new PanelContext(seams, projects, wake: wake, terminals: terminals)
            : new PanelContext(seams, projects, host, terminals: terminals)
            {
                Forget = root => host.State.Client.Forget(root),
                Register = root => host.State.Client.Register(root),
            };
        return new LocalActions(PanelActions.Handlers(context), projects, host is null ? null : host.Toasts.Handled);
    }

    /// <summary>
    /// <c>ensure</c>: a changed port of the service settings stops the panel on the old one and binds the new one at once
    /// (0: stays off); then starts the panel when it is off, the port is set and the last try was 30 s ago.
    /// </summary>
    public void Ensure()
    {
        var want = GlobalSettings.Read().UiPort;
        if (want != Port)
        {
            Dispose();
            Port = want;
            Error = string.Empty;
            _tried = double.NegativeInfinity;
        }

        var now = ToastQueue.Seconds(host.Seams.Clock);
        if (_app is not null || Port == 0 || now - _tried < ServiceHost.PanelRetrySeconds)
        {
            return;
        }

        _tried = now;
        WebApplication? app = null;
        try
        {
            app = Build(ServiceClient.PanelToken(), Port, service: true, () => host.State.Client.Projects(), host.Seams.Clock, host);
            host.Seams.StartPanel(app);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // whatever it is, the queue passes go on without the panel
            DisposeApp(app, host.LogLine);
            var error = StartError(Port, e)
                + Lang.L($"; повтор через {ServiceHost.PanelRetrySeconds} с", $"; retry in {ServiceHost.PanelRetrySeconds} s");
            if (error != Error)
            {
                host.LogLine($"панель не запущена: {error}"); // once for each reason, not at each retry
            }

            Error = error;
            return;
        }

        _app = app;
        Error = string.Empty;
        new Thread(() => host.WarmDaily()) { IsBackground = true, Name = "aiflow-warm-daily" }.Start();
    }

    /// <summary>Stops the panel. A stop that fails is logged and the panel is forgotten: it never throws.</summary>
    public void Dispose()
    {
        if (_app is { } app)
        {
            _app = null;
            Stop(app, host.Seams.StopPanel, host.LogLine);
        }
    }

    /// <summary>
    /// Why the web server did not start on <paramref name="port"/>: the port is busy, the system does not allow it (a
    /// reserved range of Windows), or another failure with its own text.
    /// </summary>
    public static string StartError(int port, Exception e)
    {
        for (var cause = e; cause is not null; cause = cause.InnerException)
        {
            switch (cause)
            {
                case AddressInUseException or SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }:
                    return Lang.L($"порт {port} занят ({e.Message})", $"port {port} is busy ({e.Message})");
                case SocketException { SocketErrorCode: SocketError.AccessDenied }:
                    return Lang.L($"порт {port} не разрешён системой ({e.Message})",
                        $"port {port} is not allowed by the system ({e.Message})");
            }
        }

        return Lang.L($"панель на порту {port} не запустилась ({e.GetType().Name}: {e.Message})",
            $"the panel did not start on port {port} ({e.GetType().Name}: {e.Message})");
    }

    /// <summary>Stops and disposes the web server of a panel; a failure goes to <paramref name="log"/> and stops nothing.</summary>
    public static void Stop(WebApplication app, Action<WebApplication> stop, Action<string> log)
    {
        try
        {
            stop(app);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log(Lang.L($"панель остановлена с ошибкой: {e.Message}", $"the panel stopped with an error: {e.Message}"));
        }

        DisposeApp(app, log);
    }

    private static void DisposeApp(WebApplication? app, Action<string> log)
    {
        try
        {
            (app as IDisposable)?.Dispose();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log(Lang.L($"панель остановлена с ошибкой: {e.Message}", $"the panel stopped with an error: {e.Message}"));
        }
    }
}
