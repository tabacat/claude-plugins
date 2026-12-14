using System.Collections;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests.Compat;

/// <summary>
/// The .NET and Python engines on the same state files: the files are byte for byte the same, and each engine reads
/// what the other wrote. Python is <c>AIFLOW_PYTHON</c>, <c>python3</c>, <c>python</c> or <c>py -3</c>, version 3.10 or
/// newer. Without Python the tests are skipped; with <c>AIFLOW_REQUIRE_PYTHON=1</c> (CI) they fail instead.
/// </summary>
public sealed class EngineCompatTests : IDisposable
{
    private static readonly Lazy<string[]?> PythonCommand = new(FindPython);

    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "aiflow-compat-" + Guid.NewGuid().ToString("N"));

    public EngineCompatTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tmp, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [SkippableFact]
    public void DefaultConfigIsTheSame()
    {
        var python = Py("default-config");
        Assert.Equal(PyJson.Text(Settings.DefaultConfig()), PyJson.Text(python));
    }

    [SkippableFact]
    public void JsonFilesAreByteIdentical()
    {
        var data = PyJson.Parse("""
            {"s": "Привет \"q\" \\ \n\r\t\b\f \u0001 \u001f \u007f é 😀 <LS> <PS>", "n": [0, -5, 1.0, 1.5, 1e16, 1e15, 1e-5,
             0.0001, -0.0, 123456789012345678901234567890, 2.5e-7, 1.7976931348623157e308, 0.1, 1e22, 5e-324],
             "b": [true, false, null], "e": {}, "l": [], "nested": {"x": {"y": [[], {}, [1, {"z": "w"}]]}}}
            """.Replace("<LS>", "\\u" + "2028", StringComparison.Ordinal).Replace("<PS>", "\\u" + "2029", StringComparison.Ordinal));
        var dotnetFile = Path.Combine(_tmp, "dotnet", "data.json");
        var pythonFile = Path.Combine(_tmp, "python", "data.json");
        PyJson.Write(dotnetFile, data);
        Py("write-json", pythonFile, PyJson.Dumps(data));
        Assert.Equal(File.ReadAllBytes(pythonFile), File.ReadAllBytes(dotnetFile));
    }

    [SkippableFact]
    public void TasksAreWrittenAndReadByBoth()
    {
        var raw = new JsonObject
        {
            ["id"] = "fix-login",
            ["title"] = " Вход ",
            ["text"] = "почини вход 😀",
            ["kind"] = "task",
            ["complexity"] = "simple",
            ["depends_on"] = new JsonArray("a", "b"),
            ["worker_model"] = "sonnet",
            ["interactive"] = true,
            ["base_fix"] = true,
            ["items"] = 2,
        };
        var dotnetRoot = Project("dotnet");
        var pythonRoot = Project("python");

        var dotnetTask = TaskIntake.NormalizeTask(raw);
        new Store(dotnetRoot).SaveTask(dotnetTask);
        var pythonTask = Assert.IsType<JsonObject>(Py("task-new", pythonRoot, PyJson.Dumps(raw)));
        Assert.Equal(WithoutTimes(pythonTask), WithoutTimes(dotnetTask));

        // Python re-saves the .NET file and .NET the Python file: nothing changes
        var dotnetPath = new Store(dotnetRoot).TaskPath("fix-login");
        var before = File.ReadAllBytes(dotnetPath);
        Py("resave-task", dotnetRoot, "fix-login");
        Assert.Equal(before, File.ReadAllBytes(dotnetPath));

        var pythonStore = new Store(pythonRoot);
        var pythonPath = pythonStore.TaskPath("fix-login");
        before = File.ReadAllBytes(pythonPath);
        pythonStore.SaveTask(pythonStore.Task("fix-login")!);
        Assert.Equal(before, File.ReadAllBytes(pythonPath));

        Assert.Equal(PyJson.Text(dotnetTask), PyJson.Text(Py("task", dotnetRoot, "fix-login")));
    }

    [SkippableFact]
    public void QueueAndConfigAreSavedTheSame()
    {
        var oldQueue = new JsonObject
        {
            ["paused"] = new JsonObject { ["reason"] = "manual", ["at"] = "2026-12-13T10:00:00+00:00", ["note"] = "стоп" },
            ["review_lock"] = "a",
        };
        var config = new JsonObject
        {
            ["concurrency"] = 3,
            ["labels"] = new JsonObject { ["retry"] = "again" },
            ["notify"] = "important",
        };
        var roots = new[] { Project("dotnet"), Project("python") };
        foreach (var root in roots)
        {
            PyJson.Write(Path.Combine(root, ".aiflow", "queue.json"), oldQueue);
            PyJson.Write(Path.Combine(root, ".aiflow", "config.json"), config);
        }

        var dotnetStore = new Store(roots[0]);
        dotnetStore.SaveQueue(dotnetStore.Queue());
        Py("resave-queue", roots[1]);
        AssertSameFile(roots, ".aiflow", "queue.json");

        Assert.Equal(PyJson.Text(Py("config", roots[1])), PyJson.Text(dotnetStore.Config()));
        var added = dotnetStore.MigrateConfig();
        Assert.Equal(PyJson.Line(Py("config-migrate", roots[1])), PyJson.Line(new JsonArray([.. added.Select(a => (JsonNode)a)])));
        AssertSameFile(roots, ".aiflow", "config.json");
    }

    [SkippableFact]
    public void EventsAndCommandsAreSharedBetweenEngines()
    {
        var root = Project("shared");
        var store = new Store(root);
        store.Event("merged", "a", "смержено 😀");
        Py("event", root, PyJson.Dumps(new JsonObject { ["kind"] = "done", ["task"] = null, ["text"] = "готово" }));
        store.Event("paused", null, "пауза");
        var expected = "[\"смержено 😀\", \"готово\", \"пауза\"]";
        Assert.Equal(expected, PyJson.Line(new JsonArray([.. store.Events().Select(e => e!["text"]!.DeepClone())])));
        Assert.Equal(expected, PyJson.Line(new JsonArray([.. Py("events", root)!.AsArray().Select(e => e!["text"]!.DeepClone())])));

        var dotnetCid = store.Command(new JsonObject { ["cmd"] = "pause", ["note"] = "я" });
        var pythonCid = (string)Py("command", root, PyJson.Dumps(new JsonObject { ["cmd"] = "resume" }))!;
        Assert.Equal(2, Py("pending", root)!.AsArray().Count);
        Assert.Equal("pause", (string)Py("drop", root, dotnetCid)!["cmd"]!);
        var taken = store.TakeCommands();
        Assert.Equal(pythonCid, (string)Assert.Single(taken)!["cid"]!);
        Assert.Empty(Py("take", root)!.AsArray());

        store.Command(new JsonObject { ["cmd"] = "retry" });
        Assert.Equal("retry", (string)Assert.Single(Py("take", root)!.AsArray())!["cmd"]!);
        Assert.Empty(store.PendingCommands());
    }

    [SkippableFact]
    public void ReportsHaveTheSameShape()
    {
        var roots = new[] { Project("dotnet"), Project("python") };
        foreach (var root in roots)
        {
            new Store(root).SaveTask(TaskIntake.NormalizeTask(new JsonObject { ["id"] = "a", ["text"] = "x" }));
        }

        var dotnetReport = Reports.WriteReport(roots[0], "a", "worker", "ready_for_review", pr: 12, summary: " готово ",
            complexity: "simple", model: "opus", effort: "High");
        var pythonReport = Assert.IsType<JsonObject>(Py("report", roots[1], PyJson.Dumps(new JsonObject
        {
            ["tid"] = "a",
            ["role"] = "worker",
            ["status"] = "ready_for_review",
            ["pr"] = 12,
            ["summary"] = " готово ",
            ["complexity"] = "simple",
            ["model"] = "opus",
            ["effort"] = "High",
        })));
        Assert.Equal(WithoutKeys(pythonReport, "rid", "at"), WithoutKeys(dotnetReport, "rid", "at"));
        Assert.Equal(PyJson.Text(pythonReport), PyJson.Text(new Store(roots[1]).Report("a")));
    }

    [SkippableFact]
    public void ALockOfOneEngineHoldsTheOther()
    {
        var path = Path.Combine(_tmp, "locks", "tick.lock");

        // .NET holds: Python does not get it
        var dotnetLock = new FileLock(path);
        Assert.True(dotnetLock.Acquire());
        Assert.False(Py("lock-try", path)!.GetValue<bool>());
        Assert.Equal(Environment.ProcessId, Py("lock-owner", path)!.GetValue<int>());
        dotnetLock.Release();
        Assert.Equal(0, Py("lock-owner", path)!.GetValue<int>());
        Assert.True(Py("lock-try", path)!.GetValue<bool>());

        // Python holds: .NET does not get it until Python lets go
        using (var holder = StartPython("lock-hold", path))
        {
            try
            {
                Assert.Equal("\"held\"", holder.StandardOutput.ReadLine());
                Assert.False(new FileLock(path).Acquire());
                Assert.Equal(holder.Id, new FileLock(path).Owner());
                holder.StandardInput.Close();
                Assert.True(holder.WaitForExit(TimeSpan.FromSeconds(30)));
            }
            finally
            {
                ProcessRunner.KillTree(holder);
            }
        }

        var after = new FileLock(path);
        Assert.True(after.Acquire());
        after.Release();

        // Python died holding it: the dead owner's lock is taken over
        Py("lock-exit", path);
        Assert.True(File.Exists(path));
        var takeover = new FileLock(path);
        Assert.True(takeover.Acquire());
        takeover.Release();
    }

    [SkippableFact]
    public void AnEventOfOneEngineIsADuplicateForTheOther()
    {
        var root = Project("events");
        new Store(root).SaveTask(TaskIntake.NormalizeTask(new JsonObject { ["id"] = "a", ["text"] = "x" }));
        var home = Path.Combine(_tmp, "events-home");
        var roots = new JsonArray(root);
        JsonObject Ev(string source, string key) =>
            new() { ["text"] = "сделай кнопку синей", ["task"] = "a", ["source"] = source, ["key"] = key };

        // .NET delivers, Python sees a repeat
        var first = Events.Submit([root], Ev("ci", "run-1"), home);
        Assert.Equal("a", (string)first["task"]!);
        Assert.True(Py("events-submit", PyJson.Dumps(roots), PyJson.Dumps(Ev("ci", "run-1")), home)!["duplicate"]!.GetValue<bool>());

        // Python delivers, .NET sees a repeat
        var second = Assert.IsType<JsonObject>(Py("events-submit", PyJson.Dumps(roots), PyJson.Dumps(Ev("lint", "run-2")), home));
        Assert.True(second["ok"]!.GetValue<bool>());
        Assert.False(second.ContainsKey("duplicate"));
        Assert.True(Events.Submit([root], Ev("lint", "run-2"), home)["duplicate"]!.GetValue<bool>());

        // the seen file and the amend commands are read by both
        Assert.True(Events.WasSeen(home, "lint:run-2"));
        Assert.True(Py("events-seen", home, "ci:run-1")!.GetValue<bool>());
        Assert.False(Py("events-seen", home, "ci:run-2")!.GetValue<bool>());
        var expected = "[[\"amend\", \"a\", \"ci\", \"сделай кнопку синей\"], [\"amend\", \"a\", \"lint\", \"сделай кнопку синей\"]]";
        Assert.Equal(expected, PyJson.Line(new JsonArray([.. new Store(root).PendingCommands().Select(c => AmendShape((JsonObject)c!))])));
        Assert.Equal(expected, PyJson.Line(new JsonArray([.. Py("pending", root)!.AsArray().Select(c => AmendShape((JsonObject)c!))])));
    }

    [SkippableFact]
    public void AHeldSeenLockOfPythonMakesDotnetBusy()
    {
        var root = Project("events");
        new Store(root).SaveTask(TaskIntake.NormalizeTask(new JsonObject { ["id"] = "a", ["text"] = "x" }));
        var home = Path.Combine(_tmp, "events-home");
        using var holder = StartPython("events-lock-hold", home);
        try
        {
            Assert.Equal("\"held\"", holder.StandardOutput.ReadLine());
            var result = Events.Submit([root], new JsonObject { ["text"] = "x", ["task"] = "a", ["key"] = "k" }, home);
            Assert.Equal("events-seen.json is busy", (string)result["error"]!);
            holder.StandardInput.Close();
            Assert.True(holder.WaitForExit(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            ProcessRunner.KillTree(holder);
        }

        Assert.True(Events.Submit([root], new JsonObject { ["text"] = "x", ["task"] = "a", ["key"] = "k" }, home)["ok"]!
            .GetValue<bool>());
    }

    private static JsonArray AmendShape(JsonObject c) =>
        new(c["cmd"]!.DeepClone(), c["id"]!.DeepClone(), c["source"]!.DeepClone(), c["text"]!.DeepClone());

    private static void AssertSameFile(string[] roots, params string[] parts) =>
        Assert.Equal(File.ReadAllBytes(Path.Combine([roots[1], .. parts])), File.ReadAllBytes(Path.Combine([roots[0], .. parts])));

    private static string WithoutTimes(JsonObject t)
    {
        var copy = (JsonObject)t.DeepClone();
        copy["created_at"] = "*";
        copy["state_at"] = "*";
        foreach (var h in copy["history"]!.AsArray())
        {
            h!["at"] = "*";
        }

        return PyJson.Line(copy);
    }

    private static string WithoutKeys(JsonObject o, params string[] keys)
    {
        var copy = (JsonObject)o.DeepClone();
        foreach (var key in keys)
        {
            copy[key] = "*";
        }

        return PyJson.Line(copy);
    }

    private static string[]? FindPython()
    {
        var candidates = new List<string[]>();
        if (Environment.GetEnvironmentVariable("AIFLOW_PYTHON") is { Length: > 0 } own)
        {
            candidates.Add([own]);
        }

        candidates.AddRange([["python3"], ["python"], ["py", "-3"]]);
        foreach (var candidate in candidates)
        {
            try
            {
                var r = ProcessRunner.RunTree([.. candidate, "-c", "import sys; print(sys.version_info >= (3, 10))"],
                    timeoutSeconds: 30);
                if (r.ExitCode == 0 && r.Stdout.Trim() == "True")
                {
                    return candidate;
                }
            }
            catch (Exception e) when (e is FileNotFoundException or RunTimeoutException)
            {
                // the next candidate
            }
        }

        return null;
    }

    private static string[] RequirePython()
    {
        var python = PythonCommand.Value;
        if (python is null && Environment.GetEnvironmentVariable("AIFLOW_REQUIRE_PYTHON") == "1")
        {
            Assert.Fail("AIFLOW_REQUIRE_PYTHON=1, but no Python 3.10+ was found (AIFLOW_PYTHON, python3, python, py -3)");
        }

        Skip.If(python is null, "no Python 3.10+: the compatibility tests need the Python engine");
        return python!;
    }

    private static string Driver => Path.Combine(AppContext.BaseDirectory, "Compat", "engine_driver.py");

    private Dictionary<string, string> Env()
    {
        var env = new Dictionary<string, string>();
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            env[(string)e.Key] = (string?)e.Value ?? string.Empty;
        }

        env["AIFLOW_SCRIPTS"] = RepoPaths.Scripts;
        env["AIFLOW_HOME"] = Path.Combine(_tmp, "home");
        env["AIFLOW_LANG"] = "ru";
        env["PYTHONUTF8"] = "1";
        env["PYTHONIOENCODING"] = "utf-8";
        env["PYTHONDONTWRITEBYTECODE"] = "1";
        return env;
    }

    private JsonNode? Py(params string[] args)
    {
        var python = RequirePython();
        var r = ProcessRunner.RunTree([.. python, Driver, .. args], timeoutSeconds: 60, env: Env());
        Assert.True(r.ExitCode == 0, $"engine_driver.py {string.Join(' ', args)}: exit {r.ExitCode}\n{r.Stderr}");
        var line = r.Stdout.Trim();
        return line.Length == 0 ? null : PyJson.Parse(line);
    }

    private Process StartPython(params string[] args)
    {
        var python = RequirePython();
        var info = new ProcessStartInfo(python[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        foreach (var arg in python.Skip(1).Append(Driver).Concat(args))
        {
            info.ArgumentList.Add(arg);
        }

        info.Environment.Clear();
        foreach (var (key, value) in Env())
        {
            info.Environment[key] = value;
        }

        return Process.Start(info)!;
    }

    private string Project(string name)
    {
        var root = Path.Combine(_tmp, name);
        Directory.CreateDirectory(Path.Combine(root, ".aiflow"));
        PyJson.Write(Path.Combine(root, ".aiflow", "config.json"),
            new JsonObject { ["watch_integration"] = true, ["plan_check"] = "off", ["base_fix"] = "off" });
        return root;
    }
}
