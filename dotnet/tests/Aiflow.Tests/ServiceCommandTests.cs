using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service;

namespace Aiflow.Tests;

/// <summary><c>aiflow up</c>, <c>down</c>, <c>projects</c>, <c>forget</c>, <c>stop</c>, <c>run</c> with a recorded service.</summary>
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
            PluginRoot = null,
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
            OpenWindow = _ => "браузер",
        };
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
    public void Up_with_autostart_is_not_ported_yet()
    {
        var (code, _, err) = Run("up", "--autostart");

        Assert.Equal(1, code);
        Assert.Contains("ещё не перенесена в .NET", err, StringComparison.Ordinal);
        Assert.Empty(_started);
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
        Assert.Equal("Панель aiflow: http://127.0.0.1:8765/\n", output);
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
        // _start_sources: every adapter of aiflow_events is a source the service can start
        Assert.Equal(EventAdapters.All.Keys.Order(StringComparer.Ordinal), Commands.ServiceCommands.EventSources().Keys.Order(StringComparer.Ordinal));
        Assert.Contains("agentation", Commands.ServiceCommands.EventSources().Keys);
    }

    // a running service of this process (the lock time is real: older than the process it would be a stale pid)
    private void FakeRunning()
    {
        PyJson.Write(Path.Combine(Env.AiflowHome, "service.lock"),
            new JsonObject { ["pid"] = Environment.ProcessId, ["at"] = Time.Iso(), ["version"] = "1.0.0", ["build"] = "1.0.0" });
        PyJson.Write(Path.Combine(Env.AiflowHome, "service.json"),
            new JsonObject { ["pid"] = Environment.ProcessId, ["version"] = "1.0.0", ["build"] = "1.0.0", ["port"] = 8765 });
    }
}
