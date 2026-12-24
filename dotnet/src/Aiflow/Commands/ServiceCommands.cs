using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Aiflow.Args;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Server.Panel.Demo;
using Aiflow.Service;
using Aiflow.Service.Desktop;
using Aiflow.Service.Node;
using Aiflow.Tools.Sessions;
using Microsoft.AspNetCore.Builder;

namespace Aiflow.Commands;

/// <summary>
/// The service commands: <c>run</c>, <c>service</c>, <c>up</c>, <c>down</c>, <c>projects</c>,
/// <c>forget</c>, <c>ui</c>, <c>stop</c>. The rootless ones take a root that may be null (outside a repository).
/// </summary>
public static class ServiceCommands
{
    /// <summary>The seams of the service for one command: the queue pass of <see cref="TickCommand"/> and the CLI fakes.</summary>
    public static ServiceSeams SeamsOf(CliContext c)
    {
        if (c.Seams.ServiceSeams is { } make)
        {
            return make(c);
        }

        var seams = new ServiceSeams
        {
            Clock = c.Clock,
            Sleep = c.Seams.Sleep,
            Tick = store => TickCommand.RunTickNow(c, store, wait: 0),
            QueueOrApply = (store, cmd) => TickCommand.QueueOrApply(c, store, cmd),
            Sources = EventSources(),
        };
        var places = PlacesOf(c);
        Func<string?> installedApp = () => Tray.InstalledApp(ServiceClient.Home());
        var notifier = Notifier.Real();
        var executable = seams.Executable;
        var desktop = seams.DesktopShell;
        seams = seams with
        {
            ShowToasts = notifier.Show,
            ClearToasts = notifier.Clear,
            StartTray = Tray.Starter(seams.Executable),
            SpawnWmi = () => Autostart.SpawnWmi(places),
            RegisterProtocol = enable => AppProtocol.Register(places, enable),
            RegisterToastApp = () => ToastAppId.Register(places),
            CleanLegacy = () => LegacyCleanup.Run(places, rewriteEntries: !BuildInfo.IsDev),
            HealAutostart = () => Autostart.Heal(places),
            DropOldShortcut = () => Tray.DropOldShortcut(ServiceClient.Home()),
            InstalledApp = installedApp,
            AppLinks = () => AppProtocol.Registered(places),
            // the shell outside the tree of the service: aiflow down leaves the window open
            OpenWindow = url => ServiceState.OpenWindow(url, installedApp, Launcher.ShellOpen, desktop: desktop, aiflowExe: executable,
                startShell: command => OperatingSystem.IsWindows()
                    && Autostart.StartWmi(places, ServiceState.CommandLine(command), places.Home()),
                signIn: ServiceState.SignInLink),
            RecordPass = startedAt => NodeFiles.RecordPass(startedAt, c.Clock),
            StartNode = NodeClient.ForHost,
            NodeView = NodeCli.SettingsView,
        };
        seams = seams with { Sessions = c.Seams.ClisOf, Hosted = c.Seams.Hosted };
        return c.Seams.Gh is { } gh ? seams with { Gh = gh } : seams;
    }

    /// <summary>
    /// The event sources of the service: each adapter of <see cref="EventAdapters.All"/> runs on its own thread for the
    /// life of the service.
    /// </summary>
    public static IReadOnlyDictionary<string, EventSource> EventSources() =>
        EventAdapters.All.ToDictionary(
            kv => kv.Key,
            kv => (EventSource)((cfg, roots, submit, log) => kv.Value.Run(cfg, () => roots(), submit, log, CancellationToken.None)),
            StringComparer.Ordinal);

    /// <summary>
    /// The service of this process. It hears of the session processes that it starts: their output goes to the service
    /// log, and the queue of a project whose session died is passed at once.
    /// </summary>
    public static ServiceHost HostOf(CliContext c)
    {
        ServiceHost? host = null;
        var hosted = (c.Seams.Hosted ?? new HostedSeams()) with
        {
            Log = line => host?.LogLine(line),
            Crashed = root => host?.Hurry(root),
        };
        host = new ServiceHost(SeamsOf(new CliContext(c.Args, c.RepositoryRoot, c.Stdin, c.Stdout, c.Stderr, c.Seams with { Hosted = hosted })));
        return host;
    }

    /// <summary>The session monitor (<c>--events</c>); without it the service in the foreground.</summary>
    public static int Run(CliContext c)
    {
        var store = c.Store(c.Root);
        if (!store.Initialized)
        {
            c.Print("[aiflow] " + Lang.L("репозиторий не инициализирован: выполните aiflow init", "the repository is not set up: run aiflow init"));
            return 1;
        }

        var host = HostOf(c);
        if (c.Args.Flag("events"))
        {
            return host.RelayEvents(store, c.Stdout);
        }

        c.Seams.Service.Register(c.Root);
        return host.Serve();
    }

    /// <summary>The service in the foreground; <c>--spawn</c> starts it detached and returns.</summary>
    public static int Service(RootlessContext r)
    {
        var c = In(r);
        var host = HostOf(c);
        if (c.Args.Flag("spawn"))
        {
            host.State.Spawn(viaHelper: false);
            return 0;
        }

        return host.Serve();
    }

    /// <summary>
    /// Adds the project to the service and starts it; <c>--autostart</c>/<c>--no-autostart</c> turn the start at
    /// sign-in on or off.
    /// </summary>
    public static int Up(RootlessContext r)
    {
        var (c, root) = (In(r), r.Root);
        if (root is not null && c.Store(root).Initialized)
        {
            if (c.Seams.Service.Register(root))
            {
                c.Print(Lang.L($"Проект {CliContext.Name(root)} добавлен в службу.", $"The project {CliContext.Name(root)} is added to the service."));
            }
        }
        else if (root is not null)
        {
            c.Print(Lang.L($"{CliContext.Name(root)} не инициализирован (aiflow init) — в службу не добавлен.",
                $"{CliContext.Name(root)} is not set up (aiflow init): not added to the service."));
        }

        if (c.Args["autostart"] is not null)
        {
            var on = c.Args.Flag("autostart");
            var where = SetAutostart(c, on);
            c.Print((on ? Lang.L("Автозапуск при входе в систему включён: ", "Start at sign-in is on: ")
                : Lang.L("Автозапуск выключен: ", "Start at sign-in is off: ")) + where);
        }

        var host = HostOf(c);
        if (c.Args.Flag("foreground"))
        {
            return host.Serve();
        }

        var data = host.State.Ensure();
        var url = ServiceState.PanelUrl(data);
        var count = c.Seams.Service.Projects().Count;
        c.Print(Lang.L($"Служба aiflow {ServiceState.BuildOf(data)} работает (pid {JsonRead.Str(data["pid"])}); проектов: {count}",
            $"The aiflow service {ServiceState.BuildOf(data)} is running (pid {JsonRead.Str(data["pid"])}); projects: {count}")
            + (url.Length > 0 ? Lang.L($"; панель: {url}", $"; panel: {url}") : string.Empty));
        if (c.Args.Flag("open") && url.Length > 0)
        {
            host.State.Show(url);
        }

        return 0;
    }

    /// <summary>
    /// Makes aiflow an app: the start of the service at sign-in, <c>aiflow://</c> and the panel installed as an app
    /// (PWA); <c>--remove</c> takes back what aiflow wrote.
    /// </summary>
    public static int App(RootlessContext r)
    {
        var (c, root) = (In(r), r.Root);
        var places = PlacesOf(c);
        var seams = SeamsOf(c);
        if (c.Args.Flag("remove"))
        {
            c.Print(Lang.L("Автозапуск выключен: ", "Start at sign-in is off: ") + SetAutostart(c, false));
            if (places.Windows)
            {
                seams.DropOldShortcut();
                if (seams.RegisterProtocol(false))
                {
                    c.Print(Lang.L("Адреса aiflow://… больше не открываются службой.",
                        "aiflow://… addresses are no longer opened by the service."));
                }
            }

            c.Print(Lang.L("Само приложение удаляется в его окне: меню «…» → «Параметры приложения» → «Удалить», "
                + "либо в параметрах Windows, раздел «Приложения».",
                "To remove the app itself, use its window: menu \"…\" → \"App settings\" → \"Uninstall\", "
                + "or Windows Settings, section \"Apps\"."));
            c.Print(Lang.L("Служба продолжает работать до aiflow down. Значок рядом с часами: \"tray\": false в ",
                "The service keeps running until aiflow down. To hide the icon near the clock: \"tray\": false in ")
                + Path.Combine(places.Home(), "config.json") + ".");
            return 0;
        }

        if (root is not null && c.Store(root).Initialized && c.Seams.Service.Register(root))
        {
            c.Print(Lang.L($"Проект {CliContext.Name(root)} добавлен в службу.", $"The project {CliContext.Name(root)} is added to the service."));
        }

        c.Print(Lang.L("Автозапуск при входе в систему включён: ", "Start at sign-in is on: ") + SetAutostart(c, true));
        if (places.Windows)
        {
            seams.DropOldShortcut();
        }

        var state = new ServiceState(seams);
        var data = state.Ensure();
        var url = ServiceState.PanelUrl(data);
        c.Print(Lang.L($"Служба aiflow {ServiceState.BuildOf(data)} работает (pid {JsonRead.Str(data["pid"])})",
            $"The aiflow service {ServiceState.BuildOf(data)} is running (pid {JsonRead.Str(data["pid"])})")
            + (url.Length > 0 ? Lang.L($"; панель: {url}", $"; panel: {url}") : string.Empty));
        if (url.Length == 0)
        {
            return 0;
        }

        var noOpen = c.Args.Flag("no_open");
        if (seams.DesktopShell() is not null)
        {
            // the desktop shell is the app window: nothing to install in the browser
            c.Print(noOpen ? Lang.L("Окно aiflow установлено вместе с приложением.", "The aiflow window is installed with the app.")
                : Lang.L("Открываю окно aiflow.", "Opening the aiflow window."));
            if (!noOpen)
            {
                state.Show(url);
            }

            return 0;
        }

        if (seams.InstalledApp() is not null)
        {
            c.Print(Lang.L("Приложение aiflow уже установлено", "The aiflow app is already installed")
                + (noOpen ? "." : Lang.L(": открываю.", ": opening it.")));
            if (!noOpen)
            {
                state.Show(url);
            }

            return 0;
        }

        c.Print(Lang.L("Установите приложение: в открывшейся панели нажмите «Установить приложение» (Edge или Chrome). "
            + "Оно появится в меню «Пуск» со своим значком и окном.",
            "Install the app: in the panel that opens, press \"Install the app\" (Edge or Chrome). "
            + "It appears in the Start menu with its own icon and window."));
        // the tab signs its browser in: the app installed from it opens signed in too
        var link = new PanelSignIn(ServiceClient.PanelToken()).Link(url);
        if (noOpen)
        {
            PrintSignIn(c, link);
        }
        else
        {
            seams.ShellOpen(link); // a normal tab: a window without the address bar does not offer the install
        }

        return 0;
    }

    // the sign-in link for a browser that aiflow does not open itself
    private static void PrintSignIn(CliContext c, string link) =>
        c.Print(Lang.L("Вход в браузере (одноразовая ссылка, действует 5 минут): ", "Sign in to a browser (one-time link, works for 5 minutes): ") + link);

    /// <summary>
    /// Opens an <c>aiflow://…</c> address, the click or a button of a system notification (the system starts it, not a
    /// person). The exit code is the answer of <see cref="AppAddress.Open"/>.
    /// </summary>
    public static int Url(RootlessContext r)
    {
        var c = In(r);
        return AppAddress.Create(SeamsOf(c), c.Seams.Service).Open(c.Args.Str("url") ?? string.Empty);
    }

    /// <summary>
    /// Stops the service (its children too) and marks it stopped by the user; <c>--no-autostart</c> also turns the
    /// start at sign-in off.
    /// </summary>
    public static int Down(RootlessContext r)
    {
        var c = In(r);
        if (c.Args.Flag("no_autostart"))
        {
            c.Print(Lang.L("Автозапуск выключен: ", "Start at sign-in is off: ") + SetAutostart(c, false));
        }

        var stopped = new ServiceState(SeamsOf(c)).Stop();
        if (!stopped && ServiceState.Info() is { } alive)
        {
            throw NotStopped(alive);
        }

        c.Print(stopped
            ? Lang.L("Служба aiflow остановлена. Фоновые сессии Claude продолжают работать; продолжить очередь — aiflow up или /aiflow:resume.",
                "The aiflow service is stopped. Background Claude sessions keep working; to continue the queue: aiflow up or /aiflow:resume.")
            : Lang.L("Служба aiflow не запущена.", "The aiflow service is not running."));
        return 0;
    }

    private static AiflowError NotStopped(JsonObject service) =>
        new(Lang.L($"не удалось остановить службу aiflow (pid {JsonRead.Str(service["pid"])}): она продолжает работать",
            $"could not stop the aiflow service (pid {JsonRead.Str(service["pid"])}): it is still running"));

    /// <summary>The service state and its projects with the tasks in work.</summary>
    public static int Projects(RootlessContext r)
    {
        var c = In(r);
        var data = ServiceState.Info();
        var on = AutostartOf(c);
        var state = data is not null
            ? Lang.L($"работает, pid {JsonRead.Str(data["pid"])}, версия {ServiceState.BuildOf(data)}",
                $"running, pid {JsonRead.Str(data["pid"])}, version {ServiceState.BuildOf(data)}")
            : Lang.L("не запущена", "not running");
        var url = data is null ? string.Empty : ServiceState.PanelUrl(data);
        c.Print(Lang.L($"Служба: {state}; автозапуск: {(on ? "включён" : "выключен")}", $"Service: {state}; start at sign-in: {(on ? "on" : "off")}")
            + (url.Length > 0 ? Lang.L($"; панель: {url}", $"; panel: {url}") : string.Empty));
        var roots = c.Seams.Service.Projects();
        if (roots.Count == 0)
        {
            c.Print(Lang.L("Проектов нет: aiflow up в каталоге проекта.", "No projects: run aiflow up in a project folder."));
        }

        foreach (var project in roots)
        {
            var st = c.Store(project);
            string note;
            if (!st.Initialized)
            {
                note = Lang.L("нет .aiflow/config.json", "no .aiflow/config.json");
            }
            else
            {
                var live = st.Tasks().Count(t =>
                {
                    var s = t["state"] is null ? string.Empty : JsonRead.Str(t["state"]);
                    return !TaskStates.Terminal.Contains(s) && s != "answered";
                });
                note = Lang.L($"задач в работе: {live}", $"tasks in work: {live}")
                    + (JsonRead.Truthy(st.Queue()["paused"]) ? Lang.L(", пауза", ", paused") : string.Empty);
            }

            c.Print($"  {CliContext.Name(project),-24} {note,-28} {project}");
        }

        return 0;
    }

    /// <summary>Removes a project (the path or the current repository) from the service.</summary>
    public static int Forget(RootlessContext r)
    {
        var (c, root) = (In(r), r.Root);
        var path = c.Args.Str("path");
        var target = path is { Length: > 0 } ? Path.GetFullPath(c.FilePath(path)) : root;
        if (target is null)
        {
            throw new AiflowError(Lang.L("укажите путь проекта или запустите внутри него", "give the project path or run it inside the project"));
        }

        c.Print(c.Seams.Service.Forget(target)
            ? Lang.L($"{CliContext.Name(target)} убран из службы.", $"{CliContext.Name(target)} is removed from the service.")
            : Lang.L($"{target} не был в службе.", $"{target} was not in the service."));
        return 0;
    }

    /// <summary>
    /// The panel of the service (it is started when needed). With <c>--port</c>, or in a repository when no service
    /// runs and there is no <c>--detach</c>, a panel of this project only, in the foreground; <c>--stop</c> stops that
    /// one. Outside a repository only the panel of the service: there is no project for a panel of its own. Without
    /// <c>--open</c> it also prints the one-time sign-in link for a browser.
    /// </summary>
    public static int Ui(RootlessContext r)
    {
        var (c, root) = (In(r), r.Root);
        if (DemoScenario(c.Args) is { } scenario)
        {
            return Demo(c, scenario);
        }

        var store = root is null ? null : c.Store(root);
        var seams = SeamsOf(c);
        if (c.Args.Flag("stop"))
        {
            c.Print(store is not null && StopUi(store, seams)
                ? Lang.L("Панель остановлена.", "The panel is stopped.")
                : Lang.L("Отдельно запущенной панели нет. Общая панель останавливается вместе со службой: aiflow down.",
                    "No separately started panel. The shared panel stops with the service: aiflow down."));
            return 0;
        }

        var port = c.Args.Int("port");
        if (port is null or 0 && (store is null || c.Args.Flag("detach") || ServiceState.Info() is not null))
        {
            if (store is { Initialized: true })
            {
                c.Seams.Service.Register(root!);
            }

            var state = new ServiceState(seams);
            var data = state.Ensure();
            var url = ServiceState.PanelUrl(data);
            if (url.Length == 0)
            {
                throw new AiflowError(Lang.L("панель службы недоступна: ", "the service panel is not available: ")
                    + (JsonRead.Truthy(data["panel_error"]) ? JsonRead.Str(data["panel_error"])
                        : Lang.L("выключена (ui_port: 0 в ~/.aiflow/config.json)", "turned off (ui_port: 0 in ~/.aiflow/config.json)")));
            }

            var open = c.Args.Flag("open");
            var where = open ? state.Show(url) : string.Empty;
            c.Print(Lang.L("Панель aiflow: ", "aiflow panel: ") + url
                + (where.Length > 0 ? Lang.L($" (открыта: {where})", $" (opened: {where})") : string.Empty));
            if (!open)
            {
                PrintSignIn(c, new PanelSignIn(ServiceClient.PanelToken()).Link(url));
            }

            return 0;
        }

        // a panel of this project only, in the foreground (--port, or the service does not run)
        if (store is null)
        {
            throw new AiflowError(Lang.L("панель одного проекта (--port) запускается внутри его репозитория; панель службы — aiflow ui без --port",
                "the panel of one project (--port) runs inside its repository; for the service panel run aiflow ui without --port"));
        }

        // the port of the service settings; the service without a panel (0) still leaves this panel the usual port
        var own = (int)(port is > 0 ? port.Value
            : GlobalSettings.Read().UiPort is var p and not 0 ? p : GlobalSettings.DefaultUiPort);
        if (PortBusy(own))
        {
            throw new AiflowError(Lang.L($"порт {own} занят", $"port {own} is busy"));
        }

        using var stop = new ManualResetEventSlim(false);
        ServiceClient.RestrictTokens();
        var token = ServiceClient.PanelToken();
        var app = PanelHost.Build(token, own, service: false, () => [root!], c.Clock, host: null,
            sessions: new SessionCache(seams), seams: seams);
        StartPanel(app, own, seams, c);
        var pidFile = Path.Combine(store.Runs, "ui.pid");
        try
        {
            AiflowJson.Write(pidFile, new JsonObject { ["pid"] = Environment.ProcessId, ["port"] = own, ["at"] = Time.Iso(c.Clock) });
            var address = $"http://127.0.0.1:{own}/";
            c.Print(Lang.L($"Панель aiflow: {address}  (остановить: Ctrl+C или aiflow ui --stop)",
                $"aiflow panel: {address}  (to stop: Ctrl+C or aiflow ui --stop)"));
            var link = new PanelSignIn(token).Link(address);
            if (!c.Args.Flag("open"))
            {
                PrintSignIn(c, link);
            }

            c.Stdout.Flush();
            if (c.Args.Flag("open"))
            {
                seams.OpenWindow(link); // no service knows this panel: the link is ready
            }

            void OnCancel(object? sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                stop.Set();
            }

            Console.CancelKeyPress += OnCancel;
            try
            {
                stop.Wait();
            }
            finally
            {
                Console.CancelKeyPress -= OnCancel;
            }
        }
        finally
        {
            PanelHost.Stop(app, seams.StopPanel, line => c.Stderr.WriteLine(line));
            File.Delete(pidFile);
        }

        return 0;
    }

    // starts a panel of the foreground; a port that is busy or refused is an error of the command, not a crash
    private static void StartPanel(WebApplication app, int port, ServiceSeams seams, CliContext c)
    {
        try
        {
            seams.StartPanel(app);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            PanelHost.Stop(app, _ => { }, line => c.Stderr.WriteLine(line));
            throw new AiflowError(PanelHost.StartError(port, e));
        }
    }

    /// <summary>The port of <c>aiflow ui --demo</c> without <c>--port</c>: not 8765, the usual port of the service panel.</summary>
    public const int DemoPort = 8766;

    /// <summary>
    /// The scenario of <c>aiflow ui --demo [--scenario NAME]</c>: null without <c>--demo</c>, the default scenario with a
    /// bare <c>--demo</c>. <c>--scenario</c> without <c>--demo</c> and an unknown name are errors.
    /// </summary>
    public static string? DemoScenario(ParsedArgs args)
    {
        var name = args.Str("scenario");
        if (!args.Flag("demo"))
        {
            return name is null ? null
                : throw new AiflowError(Lang.L("--scenario работает только с --demo", "--scenario works only with --demo"));
        }

        if (name is null)
        {
            return DemoFixture.DefaultScenario;
        }

        return DemoFixture.Has(name) ? name
            : throw new AiflowError(Lang.L($"нет демо-сценария {name}; есть: ", $"no demo scenario {name}; there are: ")
                + string.Join(", ", DemoFixture.Names));
    }

    /// <summary>
    /// <c>aiflow ui --demo</c>: the panel page with fixture data on its own port, in the foreground until Ctrl+C. It starts
    /// and contacts no service, reads no project or queue and writes nothing: the panel token lives in memory, no
    /// <c>ui.pid</c>.
    /// </summary>
    private static int Demo(CliContext c, string scenario)
    {
        var port = c.Args.Int("port") is long p and > 0 ? (int)p : DemoPort;
        if (PortBusy(port))
        {
            throw new AiflowError(Lang.L($"порт {port} занят", $"port {port} is busy"));
        }

        using var stop = new ManualResetEventSlim(false);
        var app = DemoPanel.BuildHost(Convert.ToHexString(RandomNumberGenerator.GetBytes(24)), port, scenario);
        var seams = new ServiceSeams();
        StartPanel(app, port, seams, c);
        try
        {
            var address = $"http://127.0.0.1:{port}/";
            c.Print(Lang.L($"Демо-панель aiflow ({scenario}): {address}  (остановить: Ctrl+C)",
                $"aiflow demo panel ({scenario}): {address}  (to stop: Ctrl+C)"));
            c.Print(Lang.L("Сценарий для этого браузера: ", "Scenario for this browser: ")
                + string.Join("  ", DemoFixture.Names.Select(n => $"{address}?demo={n}")));
            c.Stdout.Flush();
            if (c.Args.Flag("open"))
            {
                Launcher.ShellOpen(address);
            }

            void OnCancel(object? sender, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                stop.Set();
            }

            Console.CancelKeyPress += OnCancel;
            try
            {
                stop.Wait();
            }
            finally
            {
                Console.CancelKeyPress -= OnCancel;
            }
        }
        finally
        {
            PanelHost.Stop(app, seams.StopPanel, line => c.Stderr.WriteLine(line));
        }

        return 0;
    }

    /// <summary>
    /// Stops the service, a session monitor of an older version and the panel of the project. Outside a repository only
    /// the service: the monitor and the panel belong to a project.
    /// </summary>
    public static int Stop(RootlessContext r)
    {
        var (c, root) = (In(r), r.Root);
        var store = root is null ? null : c.Store(root);
        var seams = SeamsOf(c);
        var stopped = new List<string>();
        if (new ServiceState(seams).Stop())
        {
            stopped.Add(Lang.L("служба (все проекты)", "service (all projects)"));
        }
        else if (ServiceState.Info() is { } alive)
        {
            throw NotStopped(alive);
        }

        if (store is not null)
        {
            var monitor = Path.Combine(store.Runs, "monitor.lock");
            var pid = new FileLock(monitor).Owner();
            if (pid != 0 && seams.Kill(pid, true))
            {
                File.Delete(monitor); // a session monitor of an older version
                stopped.Add(Lang.L("монитор", "monitor"));
            }

            if (StopUi(store, seams))
            {
                stopped.Add(Lang.L("панель", "panel"));
            }
        }

        if (stopped.Count > 0)
        {
            store?.Event("stopped", null, Lang.L("монитор остановлен командой aiflow stop", "the monitor is stopped by aiflow stop"));
            c.Print(Lang.L("Остановлено: ", "Stopped: ") + string.Join(", ", stopped)
                + Lang.L(". Фоновые сессии Claude продолжают работать; очередь продолжит aiflow up или /aiflow:resume.",
                    ". Background Claude sessions keep working; aiflow up or /aiflow:resume continues the queue."));
        }
        else
        {
            c.Print(Lang.L("Служба и панель не запущены.", "The service and the panel are not running."));
        }

        return 0;
    }

    /// <summary>Stops the panel of <c>aiflow ui</c> in the foreground of this project.</summary>
    public static bool StopUi(Store store, ServiceSeams seams)
    {
        var path = Path.Combine(store.Runs, "ui.pid");
        var pid = ProcessInfo.OwnerAlive(AiflowJson.Read(path));
        var ok = pid != 0 && seams.Kill(pid, true);
        File.Delete(path);
        return ok;
    }

    // the context of the shared helpers; outside a repository its Root is empty and the command uses the null root
    private static CliContext In(RootlessContext r) => r.In(r.Root ?? string.Empty);

    private static bool AutostartOf(CliContext c) => c.Seams.AutostartEnabled is { } f ? f() : Autostart.Enabled(PlacesOf(c));

    private static DesktopPlaces PlacesOf(CliContext c) => c.Seams.Desktop ?? new DesktopPlaces();

    private static string SetAutostart(CliContext c, bool enable) =>
        c.Seams.SetAutostart is { } f ? f(enable) : Autostart.Enable(PlacesOf(c), enable);

    private static bool PortBusy(int port)
    {
        using var client = new TcpClient();
        try
        {
            return client.ConnectAsync("127.0.0.1", port).Wait(TimeSpan.FromSeconds(1)) && client.Connected;
        }
        catch (AggregateException)
        {
            return false;
        }
    }
}
