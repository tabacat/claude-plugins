using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.Service;

/// <summary>The start of the service, its loop and its end.</summary>
public sealed partial class ServiceHost
{
    /// <summary>
    /// The loop of the service. Takes the guard of the home (<see cref="ServiceInstance"/>; a running service of an
    /// older version gets <c>stop</c> and is replaced, the same or a newer one: "already running", 0), then
    /// <c>service.lock</c> (a service of 2.0.x has no guard: an older one is stopped by its pid without its children,
    /// the same or a newer one: 0), starts the panel and the pipe and passes the projects until
    /// <see cref="RequestStop"/> or <c>stop</c> of the pipe.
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
        // the file times of the sessions are of the system clock
        var search = new Search.SearchIndexer(() => Search.SearchStore.Open(home, LogLine), ServiceClient.RegisteredRoots, LogLine);
        search.Start();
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
            search.Dispose();
            SessionMeter.Defer(null);
            meterWarmer.Dispose();
            meterStore?.Dispose();
            var info = Path.Combine(home, "service.json");
            if ((JsonRead.Int((AiflowJson.Read(info) as JsonObject)?["pid"]) ?? 0) == Environment.ProcessId)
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

        Seams.Kill(JsonRead.Int(other["pid"]) ?? 0, false);
        if (ServiceInstance.Acquire(home, TimeSpan.FromSeconds(10)) is { } killed)
        {
            return killed;
        }

        LogLine($"служба aiflow {ServiceState.BuildOf(other)} (pid {PidOf(other)}) не остановилась: этот запуск завершён");
        return null;
    }

    /// <summary>Writes <c>service.json</c> with the pid, the version, the panel port and its error.</summary>
    public void WriteInfo()
    {
        AiflowJson.Write(Path.Combine(ServiceClient.Home(), "service.json"), new JsonObject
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
    /// The steps of <see cref="Serve"/> after <c>service.json</c> is written: on Windows the old Start menu shortcut
    /// goes and <c>aiflow://</c> is registered (the buttons of the notifications: an http address would open the
    /// browser, not the app) and a missing or stale AppUserModelId of the notifications is written again (in every
    /// build, dev too); everywhere the traces of the old delivery go (launchers, the old terminal command) and a
    /// removed or stale autostart comes back pointing at this executable. Each failure is one line of the log, and the
    /// service starts anyway.
    /// </summary>
    public void StartUpSteps()
    {
#pragma warning disable CA1031 // no start-up step may stop the service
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

    private static string PidOf(JsonObject data) => JsonRead.Truthy(data["pid"]) ? JsonRead.Str(data["pid"]) : "?";
}
