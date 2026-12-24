using System.Text.Json.Nodes;
using Aiflow.Commands;
using Aiflow.Core;
using Aiflow.Service;
using Aiflow.Service.Tests;

namespace Aiflow.Tests;

/// <summary><c>aiflow up</c>, <c>down</c>, <c>projects</c>, <c>forget</c>, <c>stop</c>, <c>ui</c>, <c>run</c> with a recorded service.</summary>
public sealed class ServiceCommandTests : CliCase
{
    private readonly List<string> _started = [];
    private readonly List<(long Pid, bool Tree)> _killed = [];

    public ServiceCommandTests()
    {
        ServiceSeams = c => new ServiceSeams
        {
            Clock = c.Clock,
            Sleep = _ => { },
            Tick = _ => [],
            Executable = "aiflow.exe",
            Start = (command, _, _, _) =>
            {
                _started.Add(command);
                FakeRunning();
                return Environment.ProcessId;
            },
            Kill = (pid, tree) =>
            {
                _killed.Add((pid, tree));
                return true;
            },
            OpenWindow = url =>
            {
                _desktop.Add("window " + url);
                // the foreground panel of `ui --port` waits for Ctrl+C: the test ends it here
                return _windowEndsPanel ? throw new AiflowError("the test ends the panel") : "браузер";
            },
            ShellOpen = url =>
            {
                _desktop.Add("tab " + url);
                return true;
            },
            InstalledApp = () => _installedApp,
            DesktopShell = () => _desktopShell,
            DropOldShortcut = () =>
            {
                _desktop.Add("drop shortcut");
                return false;
            },
            RegisterProtocol = enable =>
            {
                _desktop.Add($"protocol {enable}");
                return true;
            },
        };
    }

    [Fact]
    public void The_service_logs_the_output_of_its_sessions_and_passes_the_queue_when_one_dies()
    {
        CliContext? context = null;
        var log = new StringWriter();
        var make = ServiceSeams!;
        ServiceSeams = c =>
        {
            context = c;
            return make(c) with { Log = log };
        };
        Run("up");
        var host = ServiceCommands.HostOf(context!);
        var hosted = context!.Seams.Hosted!;

        hosted.Log("claude-1a2b3c4d: the file is locked");
        hosted.Crashed!(Root);

        Assert.EndsWith(" claude-1a2b3c4d: the file is locked\n", log.ToString(), StringComparison.Ordinal);
        Assert.Equal([PanelLinks.ProjectKey(Root)], host.TakeUrgent());
    }

    private readonly List<string> _desktop = [];
    private bool _windowEndsPanel;
    private string? _installedApp;
    private string? _desktopShell;

    [Fact]
    public void Url_of_another_scheme_is_ignored_with_code_2()
    {
        var (code, _, _) = Run("url", "file:///c:/x");

        Assert.Equal(2, code);
    }

    [Fact]
    public void Url_panel_opens_the_window_of_the_running_service()
    {
        FakeRunning();

        var (code, _, _) = Run("url", "aiflow://panel");

        Assert.Equal(0, code);
        Assert.Equal(["show http://127.0.0.1:8765/"], _desktop); // the running service opens the window
    }

    [Fact]
    public void No_arguments_opens_the_panel_as_up_open()
    {
        var (code, output, _) = Run();

        Assert.Equal(0, code);
        Assert.Contains("Служба aiflow 1.0.0 работает", output, StringComparison.Ordinal);
        Assert.Single(_started);
        Assert.Equal(["show http://127.0.0.1:8765/"], _desktop);
    }

    [Fact]
    public void No_arguments_outside_a_repository_opens_the_panel()
    {
        RepoRoot = () => throw new AiflowError("not a repository");

        var (code, output, _) = Run();

        Assert.Equal(0, code);
        Assert.Contains("проектов: 0", output, StringComparison.Ordinal);
        Assert.Equal(["show http://127.0.0.1:8765/"], _desktop);
    }

    [Fact]
    public void Up_in_a_project_adds_it_and_starts_the_service()
    {
        var (code, output, _) = Run("up");

        Assert.Equal(0, code);
        Assert.Equal(
            $"Проект repo добавлен в службу.\nСлужба aiflow 1.0.0 работает (pid {Environment.ProcessId}); проектов: 1; панель: http://127.0.0.1:8765/\n",
            output);
        Assert.Single(_started);
    }

    [Fact]
    public void Up_outside_a_repository_only_starts_the_service()
    {
        RepoRoot = () => throw new AiflowError("not a repository");

        var (code, output, _) = Run("up");

        Assert.Equal(0, code);
        Assert.StartsWith("Служба aiflow 1.0.0 работает", output, StringComparison.Ordinal);
        Assert.Contains("проектов: 0", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Up_in_a_project_without_init_does_not_add_it()
    {
        File.Delete(Path.Combine(Root, ".aiflow", "config.json"));

        var (_, output, _) = Run("up");

        Assert.StartsWith("repo не инициализирован (aiflow init) — в службу не добавлен.\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Up_with_autostart_turns_it_on_before_the_service_starts()
    {
        var (code, output, _) = Run("up", "--autostart");

        Assert.Equal(0, code);
        Assert.StartsWith("Проект repo добавлен в службу.\nАвтозапуск при входе в систему включён: autostart-place\nСлужба aiflow",
            output, StringComparison.Ordinal);
        Assert.Equal([true], Autostarts);
        Assert.Single(_started);
    }

    [Fact]
    public void Up_with_no_autostart_turns_it_off()
    {
        var (_, output, _) = Run("up", "--no-autostart");

        Assert.Contains("\nАвтозапуск выключен: autostart-place\n", output, StringComparison.Ordinal);
        Assert.Equal([false], Autostarts);
    }

    [Fact]
    public void Up_without_the_option_leaves_the_autostart()
    {
        Run("up");

        Assert.Empty(Autostarts);
    }

    [Fact]
    public void Down_with_no_autostart_turns_it_off_first()
    {
        var (_, output, _) = Run("down", "--no-autostart");

        Assert.Equal("Автозапуск выключен: autostart-place\nСлужба aiflow не запущена.\n", output);
        Assert.Equal([false], Autostarts);
    }

    [Fact]
    public void App_sets_everything_up_and_asks_to_install_the_app()
    {
        var (code, output, _) = Run("app");

        Assert.Equal(0, code);
        Assert.Equal(
            "Проект repo добавлен в службу.\n"
            + "Автозапуск при входе в систему включён: autostart-place\n"
            + $"Служба aiflow 1.0.0 работает (pid {Environment.ProcessId}); панель: {Base}\n"
            + "Установите приложение: в открывшейся панели нажмите «Установить приложение» (Edge или Chrome). "
            + "Оно появится в меню «Пуск» со своим значком и окном.\n",
            output);
        Assert.Equal([true], Autostarts);
        // a normal tab: only there the browser offers the install; it signs the browser in for the installed app
        Assert.Matches("^tab " + SignInLink(8765) + "$", Assert.Single(_desktop));
    }

    [Fact]
    public void App_with_no_open_prints_the_sign_in_link_of_the_install_page()
    {
        var (_, output, _) = Run("app", "--no-open");

        Assert.Matches($"Вход в браузере \\(одноразовая ссылка, действует 5 минут\\): {SignInLink(8765)}\n$", output);
        Assert.Empty(_desktop);
    }

    private static string SignInLink(int port) => $@"http://127\.0\.0\.1:{port}/signin\?code=[A-Za-z0-9._-]+";

    // what aiflow ui prints for a browser that it does not open itself
    private static string UiOutput(int port) =>
        $"^Панель aiflow: http://127\\.0\\.0\\.1:{port}/\nВход в браузере \\(одноразовая ссылка, действует 5 минут\\): {SignInLink(port)}\n$";

    [Fact]
    public void App_with_the_app_installed_opens_it()
    {
        _installedApp = "aiflow.lnk";

        var (_, output, _) = Run("app");

        Assert.EndsWith($"; панель: {Base}\nПриложение aiflow уже установлено: открываю.\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Команда aiflow", output, StringComparison.Ordinal);
        Assert.Equal(["show " + Base], _desktop);
    }

    [Fact]
    public void App_with_no_open_opens_nothing()
    {
        _installedApp = "aiflow.lnk";

        var (_, output, _) = Run("app", "--no-open");

        Assert.EndsWith("Приложение aiflow уже установлено.\n", output, StringComparison.Ordinal);
        Assert.Empty(_desktop);
    }

    [Fact]
    public void App_with_the_desktop_shell_opens_its_window_and_asks_nothing()
    {
        _desktopShell = @"C:\app\current\desktop\aiflow-desktop.exe";
        _installedApp = "aiflow.lnk";

        var (_, output, _) = Run("app");

        Assert.EndsWith($"; панель: {Base}\nОткрываю окно aiflow.\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Установите приложение", output, StringComparison.Ordinal);
        Assert.Equal(["show " + Base], _desktop);
    }

    [Fact]
    public void App_with_the_desktop_shell_and_no_open_opens_nothing()
    {
        _desktopShell = @"C:\app\current\desktop\aiflow-desktop.exe";

        var (_, output, _) = Run("app", "--no-open");

        Assert.EndsWith("Окно aiflow установлено вместе с приложением.\n", output, StringComparison.Ordinal);
        Assert.Empty(_desktop);
    }

    [Fact]
    public void App_on_windows_drops_the_old_shortcut()
    {
        Desktop = Desktop with { Platform = "windows" };

        var (_, output, _) = Run("app", "--no-open");

        // the installer puts the command on PATH: the app writes no terminal command of its own
        Assert.DoesNotContain("Команда aiflow", output, StringComparison.Ordinal);
        Assert.Equal(["drop shortcut"], _desktop);
    }

    [Fact]
    public void App_remove_takes_back_what_it_wrote()
    {
        Desktop = Desktop with { Platform = "windows" };

        var (code, output, _) = Run("app", "--remove");

        Assert.Equal(0, code);
        Assert.Equal(
            "Автозапуск выключен: autostart-place\n"
            + "Адреса aiflow://… больше не открываются службой.\n"
            + "Само приложение удаляется в его окне: меню «…» → «Параметры приложения» → «Удалить», либо в параметрах Windows, раздел «Приложения».\n"
            + $"Служба продолжает работать до aiflow down. Значок рядом с часами: \"tray\": false в {Path.Combine(Env.AiflowHome, "config.json")}.\n",
            output);
        Assert.Equal([false], Autostarts);
        Assert.Equal(["drop shortcut", "protocol False"], _desktop);
        Assert.Empty(_started);
    }

    [Fact]
    public void App_remove_elsewhere_has_no_registry_step()
    {
        var (_, output, _) = Run("app", "--remove");

        Assert.DoesNotContain("aiflow://", output, StringComparison.Ordinal);
        Assert.DoesNotContain("убрана из терминала", output, StringComparison.Ordinal);
        Assert.Empty(_desktop);
    }

    [Fact]
    public void Down_stops_a_running_service_with_its_children()
    {
        FakeRunning();

        var (_, output, _) = Run("down");

        Assert.Equal("Служба aiflow остановлена. Фоновые сессии Claude продолжают работать; продолжить очередь — aiflow up или /aiflow:resume.\n", output);
        Assert.Equal([(Environment.ProcessId, true)], _killed);
    }

    [Fact]
    public void Down_without_a_service_says_so()
    {
        var (_, output, _) = Run("down");

        Assert.Equal("Служба aiflow не запущена.\n", output);
    }

    [Theory]
    [InlineData("down")]
    [InlineData("stop")]
    public void A_service_that_does_not_stop_is_an_error(string command)
    {
        FakeRunning();
        var make = ServiceSeams!;
        ServiceSeams = c => make(c) with { Kill = (_, _) => false };

        var (code, output, err) = Run(command);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.Equal($"aiflow: не удалось остановить службу aiflow (pid {Environment.ProcessId}): она продолжает работать\n", err);
    }

    [Fact]
    public void Projects_do_not_count_answered_tasks()
    {
        Add("a", new JsonObject { ["state"] = "queued" });
        Add("b", new JsonObject { ["state"] = "answered" });
        Add("c", new JsonObject { ["state"] = "merged" });
        Seams.Service.Register(Root);

        var (_, output, _) = Run("projects");

        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Служба: не запущена; автозапуск: выключен", lines[0]);
        Assert.Equal($"  {"repo",-24} {"задач в работе: 1",-28} {ServiceClient.Norm(Root)}", lines[1]);
    }

    [Fact]
    public void Projects_without_any_say_how_to_add_one()
    {
        var (_, output, _) = Run("projects");

        Assert.Equal("Служба: не запущена; автозапуск: выключен\nПроектов нет: aiflow up в каталоге проекта.\n", output);
    }

    [Fact]
    public void Forget_removes_the_current_project_once()
    {
        Seams.Service.Register(Root);

        Assert.Equal("repo убран из службы.\n", Run("forget").Out);
        Assert.Equal($"{Root} не был в службе.\n", Run("forget").Out);
    }

    [Fact]
    public void Forget_outside_a_project_needs_a_path()
    {
        RepoRoot = () => throw new AiflowError("not a repository");

        var (code, _, err) = Run("forget");

        Assert.Equal(1, code);
        Assert.Equal("aiflow: укажите путь проекта или запустите внутри него\n", err);
    }

    [Fact]
    public void Stop_without_anything_running_says_so()
    {
        var (_, output, _) = Run("stop");

        Assert.Equal("Служба и панель не запущены.\n", output);
    }

    [Fact]
    public void Stop_stops_the_service_and_logs_it()
    {
        FakeRunning();

        var (_, output, _) = Run("stop");

        Assert.Equal("Остановлено: служба (все проекты). Фоновые сессии Claude продолжают работать; очередь продолжит aiflow up или /aiflow:resume.\n", output);
        Assert.Contains("\"stopped\"", File.ReadAllText(Path.Combine(Store.Runs, "events.jsonl")), StringComparison.Ordinal);
    }

    [Fact]
    public void Stop_outside_a_repository_stops_the_service()
    {
        FakeRunning();
        RepoRoot = () => throw new AiflowError("not a repository");

        var (code, output, _) = Run("stop");

        Assert.Equal(0, code);
        Assert.Equal("Остановлено: служба (все проекты). Фоновые сессии Claude продолжают работать; очередь продолжит aiflow up или /aiflow:resume.\n", output);
        Assert.Equal([(Environment.ProcessId, true)], _killed);
    }

    [Fact]
    public void Stop_outside_a_repository_without_a_service_says_so()
    {
        RepoRoot = () => throw new AiflowError("not a repository");

        var (code, output, _) = Run("stop");

        Assert.Equal(0, code);
        Assert.Equal("Служба и панель не запущены.\n", output);
    }

    [Fact]
    public void Down_outside_a_repository_stops_the_service()
    {
        FakeRunning();
        RepoRoot = () => throw new AiflowError("not a repository");

        var (code, output, _) = Run("down");

        Assert.Equal(0, code);
        Assert.StartsWith("Служба aiflow остановлена.", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Ui_outside_a_repository_prints_the_service_panel()
    {
        FakeRunning();
        RepoRoot = () => throw new AiflowError("not a repository");

        var (code, output, _) = Run("ui");

        Assert.Equal(0, code);
        Assert.Matches(UiOutput(8765), output);
    }

    [Fact]
    public void Ui_outside_a_repository_starts_the_service()
    {
        RepoRoot = () => throw new AiflowError("not a repository");

        var (code, output, _) = Run("ui");

        Assert.Equal(0, code);
        Assert.Single(_started);
        Assert.Matches(UiOutput(8765), output);
    }

    [Fact]
    public void Ui_stop_outside_a_repository_points_to_down()
    {
        RepoRoot = () => throw new AiflowError("not a repository");

        var (code, output, _) = Run("ui", "--stop");

        Assert.Equal(0, code);
        Assert.Equal("Отдельно запущенной панели нет. Общая панель останавливается вместе со службой: aiflow down.\n", output);
    }

    [Fact]
    public void Ui_port_outside_a_repository_needs_one()
    {
        RepoRoot = () => throw new AiflowError("not a repository");

        var (code, _, err) = Run("ui", "--port", "9999");

        Assert.Equal(1, code);
        Assert.StartsWith("aiflow: панель одного проекта (--port) запускается внутри его репозитория", err, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_without_init_asks_for_it()
    {
        File.Delete(Path.Combine(Root, ".aiflow", "config.json"));

        var (code, output, _) = Run("run", "--events");

        Assert.Equal(1, code);
        Assert.Equal("[aiflow] репозиторий не инициализирован: выполните aiflow init\n", output);
    }

    [Fact]
    public void Ui_with_the_service_prints_its_panel()
    {
        FakeRunning();

        var (code, output, _) = Run("ui");

        Assert.Equal(0, code);
        Assert.Matches(UiOutput(8765), output);
    }

    [Fact]
    public void Ui_stop_without_a_separate_panel_points_to_down()
    {
        var (_, output, _) = Run("ui", "--stop");

        Assert.Equal("Отдельно запущенной панели нет. Общая панель останавливается вместе со службой: aiflow down.\n", output);
    }

    [Fact]
    public void The_service_of_up_follows_the_agentation_source()
    {
        // every event adapter is a source the service can start
        Assert.Equal(EventAdapters.All.Keys.Order(StringComparer.Ordinal), Commands.ServiceCommands.EventSources().Keys.Order(StringComparer.Ordinal));
        Assert.Contains("agentation", Commands.ServiceCommands.EventSources().Keys);
    }

    [Fact]
    public void Ui_open_with_the_service_asks_it_to_show_the_panel()
    {
        FakeRunning();

        var (code, output, _) = Run("ui", "--open");

        Assert.Equal(0, code);
        Assert.Equal("Панель aiflow: http://127.0.0.1:8765/ (открыта: окно aiflow)\n", output); // no link: the window is signed in
        Assert.Equal(["show http://127.0.0.1:8765/"], _desktop);
    }

    [Fact]
    public void Ui_port_open_opens_its_own_panel_without_the_service()
    {
        FakeRunning(); // a running service is not asked: the panel of this project is a window of this process
        _windowEndsPanel = true;
        int port;
        var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        free.Start();
        try
        {
            port = ((System.Net.IPEndPoint)free.LocalEndpoint).Port;
        }
        finally
        {
            free.Stop();
        }

        var (code, output, _) = Run("ui", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--open");

        Assert.Equal(1, code); // ended by the test through the window seam
        Assert.Contains($"http://127.0.0.1:{port}/", output, StringComparison.Ordinal);
        Assert.DoesNotContain("/signin", output, StringComparison.Ordinal);
        Assert.Matches($"^window {SignInLink(port)}$", Assert.Single(_desktop)); // a ready link: no service knows this panel
        Assert.DoesNotContain("show", _service!.Commands);
    }

    [Fact]
    public void Ui_port_that_the_system_refuses_is_an_error_of_the_command()
    {
        var make = ServiceSeams!;
        ServiceSeams = c => make(c) with
        {
            StartPanel = _ => throw new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.AccessDenied),
        };

        var (code, output, err) = Run("ui", "--port", "9999");

        Assert.Equal(1, code);
        Assert.StartsWith("aiflow: порт 9999 не разрешён системой", err, StringComparison.Ordinal);
        Assert.DoesNotContain("повтор", err, StringComparison.Ordinal); // the command does not try again
        Assert.Empty(output);
        Assert.False(File.Exists(Path.Combine(Root, ".aiflow", "ui.pid")));
    }

    [Fact]
    public void Ui_forgets_its_panel_also_when_the_panel_does_not_stop()
    {
        var make = ServiceSeams!;
        ServiceSeams = c => make(c) with { StartPanel = _ => { }, StopPanel = _ => throw new InvalidOperationException("stuck") };
        _windowEndsPanel = true;

        var (code, _, err) = Run("ui", "--port", "9999", "--open");

        Assert.Equal(1, code);
        Assert.Contains("the test ends the panel", err, StringComparison.Ordinal);
        Assert.Contains("stuck", err, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Root, ".aiflow", "ui.pid")));
    }

    [Fact]
    public void Up_open_of_a_service_of_2_0_opens_the_window_itself()
    {
        FakeRunning(piped: false);

        var (code, _, _) = Run("up", "--open");

        Assert.Equal(0, code);
        Assert.Equal(["window http://127.0.0.1:8765/"], _desktop);
        Assert.Empty(_started);
    }

    // a running service of this process (the lock time is real: older than the process it would be a stale pid) with
    // its guard and channel; without them a service of 2.0.x
    private void FakeRunning(bool piped = true)
    {
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "service.lock"),
            new JsonObject { ["pid"] = Environment.ProcessId, ["at"] = Time.Iso(), ["version"] = "1.0.0", ["build"] = "1.0.0" });
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "service.json"),
            new JsonObject { ["pid"] = Environment.ProcessId, ["version"] = "1.0.0", ["build"] = "1.0.0", ["port"] = 8765 });
        _service?.Dispose();
        _service = piped ? new FakeService(Env.AiflowHome, onShow: url => _desktop.Add("show " + url)) : null;
    }

    private FakeService? _service;

    public override void Dispose()
    {
        _service?.Dispose();
        base.Dispose();
    }
}
