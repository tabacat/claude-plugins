using System.Net;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue;
using Aiflow.Service;

namespace Aiflow.Tests;

/// <summary>What the queue-control commands share: the running service, the queue file, the commands and the journal.</summary>
public abstract class ControlCase(string lang = "ru") : CliCase(lang)
{
    /// <summary>The service runs the passes of the project: this process holds <c>monitor.lock</c>.</summary>
    protected FileLock Service()
    {
        var monitor = new FileLock(Path.Combine(Store.Runs, "monitor.lock"));
        Assert.True(monitor.Acquire());
        PanelUrl = Base;
        return monitor;
    }

    /// <summary>The commands waiting in <c>commands.jsonl</c>.</summary>
    protected List<JsonObject> Commands()
    {
        var path = Path.Combine(Store.Runs, "commands.jsonl");
        return File.Exists(path)
            ? [.. File.ReadAllLines(path).Where(l => l.Trim().Length > 0).Select(l => (JsonObject)AiflowJson.Parse(l)!)]
            : [];
    }

    /// <summary>Writes the pause reasons straight into <c>queue.json</c>, as the pass writes them.</summary>
    protected void SetPauses(params string[] reasons)
    {
        var pauses = new JsonObject();
        foreach (var r in reasons)
        {
            pauses[r] = new JsonObject { ["at"] = Ago(5) };
        }

        var q = Store.Queue();
        q["pauses"] = pauses;
        Store.SaveQueue(q);
    }

    protected List<string> PauseReasons() => [.. ((JsonObject)Store.Queue()["pauses"]!).Select(p => p.Key)];

    protected List<string> EventTexts(string kind) =>
        [.. Store.Events(500).OfType<JsonObject>().Where(e => JsonRead.Str(e["kind"]) == kind).Select(e => JsonRead.Str(e["text"]))];

    /// <summary>A file in the current folder of the runs.</summary>
    protected string WriteFile(string name, string text = "data")
    {
        File.WriteAllText(Path.Combine(Tmp, name), text);
        return name;
    }

    /// <summary>The registry of the service names this project: the event delivery looks for tasks there.</summary>
    protected void Register() =>
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "projects.json"), new JsonObject
        {
            ["projects"] = new JsonArray(new JsonObject { ["root"] = Root }),
        });

    protected List<string> Amendments(string tid) =>
        [.. (Task(tid)["amendments"] as JsonArray ?? []).Select(a => JsonRead.Str(a!["text"]))];
}

/// <summary><c>pause</c>, <c>resume</c>, <c>fix-base</c>, <c>hold</c>, <c>unhold</c> and <c>retry</c>.</summary>
public sealed class QueueControlCommandTests : ControlCase
{
    [Fact]
    public void PauseAndResumeGoThroughThePass()
    {
        var (code, stdout, _) = Run("pause", "ночь");
        Assert.Equal(0, code);
        Assert.EndsWith("Пауза поставлена (новые сессии не запускаются, работающие продолжают).\n", stdout);
        Assert.Equal(["manual"], PauseReasons());
        Assert.Empty(Commands()); // the pass took the command
        var resumed = Run("resume");
        Assert.Equal(0, resumed.Code);
        Assert.EndsWith("Очередь возобновлена.\n", resumed.Out);
        Assert.Empty(PauseReasons());
    }

    [Fact]
    public void WithTheServiceTheCommandWaitsForItsPass()
    {
        using var _ = new Releaser(Service());
        Assert.Equal(0, Run("pause").Code);
        var cmd = Assert.Single(Commands());
        Assert.Equal(("pause", ""), (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["reason"])));
        Assert.Equal([PanelLinks.ProjectKey(Root)], Pokes);
        Assert.Empty(PauseReasons());
    }

    [Fact]
    public void BusyPassLeavesTheCommandQueued()
    {
        Add("a", new JsonObject { ["state"] = "in_progress" });
        TickWait = 0.2;
        var pass = new FileLock(Path.Combine(Store.Runs, "tick.lock"), staleMinutes: 15);
        Assert.True(pass.Acquire());
        try
        {
            Assert.Equal((1, "", "aiflow: tick уже выполняется\n"), Run("hold", "a"));
        }
        finally
        {
            pass.Release();
        }

        var cmd = Assert.Single(Commands()); // the next pass takes it
        Assert.Equal(("hold", "a"), (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["id"])));
        Assert.False(Task("a").ContainsKey("hold"));
    }

    [Fact]
    public void CommandDoesNotClaimTheQueueResumed()
    {
        SetPauses("base_missing");
        var (code, stdout, _) = Run("resume");
        Assert.Equal(0, code);
        Assert.EndsWith("Очередь всё ещё на паузе, эта команда её не снимает: нет базовой ветки — пауза снимется сама, "
            + "когда базовая ветка появится на origin: создайте её или поправьте base_branch в .aiflow/config.json.\n", stdout);
        Assert.DoesNotContain("Очередь возобновлена", stdout);
        // the pass after the command runs the real check of the base branch: the test repository has it on origin, so
        // the pass lifts base_missing itself; the command's answer is what this test checks
    }

    [Fact]
    public void ResumeDoesNotGiveThePermissionAtALimitAndSaysWhereItIs()
    {
        AiflowJson.Write(LimitHolds.PathOf(), new JsonObject
        {
            ["holds"] = new JsonObject { ["claude"] = new JsonObject { ["windows"] = new JsonObject { ["week"] = new JsonObject() } } },
        });
        var (code, stdout, _) = Run("resume");
        Assert.Equal(0, code);
        Assert.Contains("ждут вашего разрешения по лимиту: Claude", stdout);
        Assert.Contains("«Разрешить работу»", stdout);
        Assert.Equal("claude", Assert.Single(LimitHolds.Read()).Key);
        Assert.Contains("ждёт разрешения по лимиту: Claude", Run("status").Out);
    }

    [Fact]
    public void ManualPauseOnTopOfARedBaseIsAPause()
    {
        SetPauses("integration_red", "manual");
        var (code, stdout, _) = Run("resume");
        Assert.Equal(0, code);
        Assert.EndsWith("Очередь возобновлена. Ревью и мерж ждут: базовая ветка красная — ревью и мерж продолжатся сами, "
            + "когда сборка базовой ветки позеленеет. Продолжить их при красной ветке: aiflow resume --red; "
            + "поставить задачу на починку: aiflow fix-base.\n", stdout);
        Assert.Equal(["integration_red"], PauseReasons());
    }

    [Fact]
    public void ResumeRedNeedsARedBase()
    {
        var (code, stdout, _) = Run("resume", "--red");
        Assert.Equal(0, code);
        Assert.Equal("Базовая ветка не держит ревью и мерж: продолжать нечего.\n", stdout);
        Assert.Empty(Commands());
        Assert.False(File.Exists(Path.Combine(Store.Runs, "tick.lock")) && Pokes.Count > 0);
        SetPauses("integration_red");
        using var _ = new Releaser(Service());
        var red = Run("resume", "--red");
        Assert.Equal(0, red.Code);
        Assert.Equal("Ревью и мерж продолжают, хотя базовая ветка красная. Покраснеет следующий коммит — пауза вернётся.\n", red.Out);
        Assert.Equal(["accept_red"], Commands().Select(c => JsonRead.Str(c["cmd"])));
        Assert.Single(Pokes);
    }

    [Fact]
    public void FixBaseNeedsARedBase()
    {
        var (code, stdout, _) = Run("fix-base");
        Assert.Equal(0, code);
        Assert.Equal("Базовая ветка не держит ревью и мерж: чинить нечего.\n", stdout);
        Assert.Empty(Commands());
        SetPauses("integration_red");
        using var _ = new Releaser(Service());
        var fix = Run("fix-base");
        Assert.Equal(0, fix.Code);
        Assert.Equal("Задача на починку базовой ветки будет поставлена на ближайшем проходе очереди.\n", fix.Out);
        Assert.Equal(["fix_base"], Commands().Select(c => JsonRead.Str(c["cmd"])));
    }

    [Fact]
    public void HoldAndUnholdOneTask()
    {
        Add("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 3 });
        Gh.AddPr(3, "a", draft: true);
        var (code, stdout, _) = Run("hold", "a", "--reason", "ждём дизайн");
        Assert.Equal(0, code);
        Assert.EndsWith("a: на паузе — очередь её не двигает, идущий ход сессии доработает. Снять: aiflow unhold a\n", stdout);
        Assert.Equal("ждём дизайн", JsonRead.Str(Task("a")["hold"]!["reason"]));
        var unheld = Run("unhold", "a");
        Assert.Equal(0, unheld.Code);
        Assert.EndsWith("a: продолжает работу\n", unheld.Out);
        Assert.False(Task("a").ContainsKey("hold"));
    }

    [Fact]
    public void HoldWritesTheReasonOnlyForHold()
    {
        Add("a", new JsonObject { ["state"] = "in_progress" });
        using var _ = new Releaser(Service());
        Run("hold", "a", "--reason", "x");
        Run("unhold", "a");
        Assert.Equal([("hold", "a", "x"), ("unhold", "a", "")],
            Commands().Select(c => (JsonRead.Str(c["cmd"]), JsonRead.Str(c["id"]), JsonRead.Str(c["reason"]))));
    }

    [Fact]
    public void HoldErrors()
    {
        Add("m", new JsonObject { ["state"] = "merged" });
        Assert.Equal((1, "", "aiflow: нет задачи zz\n"), Run("hold", "zz"));
        Assert.Equal((1, "", "aiflow: m уже завершена\n"), Run("unhold", "m"));
        Assert.Empty(Commands());
    }

    [Fact]
    public void RetryErrsOnlyOnAnUnknownTask()
    {
        Assert.Equal((1, "", "aiflow: нет задачи zz\n"), Run("retry", "zz"));
        Add("m", new JsonObject { ["state"] = "merged" });
        using var _ = new Releaser(Service());
        var (code, stdout, _) = Run("retry", "m");
        Assert.Equal(0, code);
        Assert.Equal("Повтор m поставлен.\n", stdout);
        var cmd = Assert.Single(Commands());
        Assert.Equal(("retry", "m"), (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["id"])));
    }
}

/// <summary><c>aiflow cancel</c>.</summary>
public sealed class CancelCommandTests : ControlCase
{
    [Fact]
    public void CancelStopsTheSessionsClosesThePrAndFreesTheReview()
    {
        Add("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["pr"] = 7,
            ["retry_requested"] = true,
            ["sessions"] = new JsonObject
            {
                ["planner"] = new JsonArray(new JsonObject { ["id"] = "s1" }),
                ["worker"] = new JsonArray(new JsonObject { ["id"] = "s2" }, new JsonObject { ["id"] = "s3" }),
            },
        });
        Claude.Sessions["s1"] = new JsonObject { ["state"] = "done" };
        Claude.Sessions["s2"] = new JsonObject { ["state"] = "blocked" };
        Claude.Sessions["s3"] = new JsonObject { ["state"] = "working" };
        Gh.AddPr(7, "a");
        var q = Store.Queue();
        q["review_locks"] = new JsonArray("a", "b");
        Store.SaveQueue(q);
        var (code, stdout, stderr) = Run("cancel", "a", "a");
        Assert.True(code == 0, stderr);
        Assert.Equal("Сняты: a\n", stdout);
        var t = Task("a");
        Assert.Equal("cancelled", JsonRead.Str(t["state"]));
        Assert.True(JsonRead.Truthy(t["cleaned"]));
        Assert.True(JsonRead.Truthy(t["state_at"]));
        Assert.False(t.ContainsKey("retry_requested"));
        var last = (JsonObject)((JsonArray)t["history"]!)[^1]!;
        Assert.Equal(("in_progress", "cancelled", "aiflow cancel"), (JsonRead.Str(last["from"]), JsonRead.Str(last["to"]), JsonRead.Str(last["note"])));
        Assert.Equal(["s2", "s3"], Claude.Stopped);
        Assert.Equal([["pr", "close", "7", "--comment", "The task is cancelled in aiflow. The branch is kept."]], Gh.Calls);
        Assert.Equal(["b"], ((JsonArray)Store.Queue()["review_locks"]!).Select(JsonRead.Str));
        Assert.Equal(["a: снята (была в стадии «реализация»)"], EventTexts("cancelled"));
    }

    [Fact]
    public void KeepPrLeavesThePrAlone()
    {
        Add("a", new JsonObject { ["state"] = "ready", ["pr"] = 7 });
        Gh.AddPr(7, "a");
        Assert.Equal(0, Run("cancel", "a", "--keep-pr").Code);
        Assert.Equal("cancelled", State("a"));
        Assert.Empty(Gh.Calls);
    }

    [Fact]
    public void PrThatIsNotOpenIsNotClosed()
    {
        Add("a", new JsonObject { ["state"] = "in_review", ["pr"] = 7 });
        Gh.AddPr(7, "a", state: "CLOSED");
        Assert.Equal((0, "Сняты: a\n", ""), Run("cancel", "a"));
        Assert.Empty(Gh.Calls);
        Assert.Empty(Claude.Stopped);
    }

    [Fact]
    public void WhatCouldNotBeDoneIsAWarning()
    {
        Add("a", new JsonObject { ["state"] = "in_review", ["pr"] = 7 });
        Add("b", new JsonObject { ["state"] = "in_review", ["pr"] = 8 });
        Gh.AddPr(8, "b");
        Gh.CallRc = 1; // the close of #8 fails; #7 cannot be read
        var (code, stdout, _) = Run("cancel", "a", "b");
        Assert.Equal(0, code);
        Assert.Equal("Внимание: a: не удалось прочитать PR #7: gh pr view 7: нет ответа\n"
            + "Внимание: b: PR #8 не закрыт: gh failed\n"
            + "Сняты: a, b\n", stdout);
        Assert.Equal(["cancelled", "cancelled"], new[] { State("a"), State("b") });
    }

    [Fact]
    public void WithDependentsCancelsTheTasksThatDependOnIt()
    {
        Add("a");
        Add("b", new JsonObject { ["depends_on"] = new JsonArray("a") });
        Add("c", new JsonObject { ["depends_on"] = new JsonArray("b") });
        Assert.NotEqual(0, Run("cancel", "a").Code); // without the flag a dependent refuses the cancel
        Assert.Equal("new", State("a"));

        Assert.Equal((0, "Сняты: a, b, c\n", ""), Run("cancel", "a", "--with-dependents"));
        Assert.Equal(["cancelled", "cancelled", "cancelled"], new[] { State("a"), State("b"), State("c") });
        Assert.Contains("b: снята вместе с a", EventTexts("cancelled"));
    }

    [Fact]
    public void WithDependentsATaskOfALaterProjectCancelledWithAnEarlierOneIsNotAnError()
    {
        var lib = Path.Combine(Tmp, "lib");
        AiflowJson.Write(Path.Combine(lib, ".aiflow", "config.json"), new JsonObject());
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "projects.json"), new JsonObject
        {
            ["projects"] = new JsonArray(new JsonObject { ["root"] = Root }, new JsonObject { ["root"] = lib }),
        });
        var other = new Store(lib);
        other.SaveTask(TaskIntake.NormalizeTask(new JsonObject
        {
            ["id"] = "x",
            ["text"] = "x",
            ["depends_on"] = new JsonArray($"{Path.GetFileName(Root)}/a"),
        }));
        Add("a");

        // lib/x goes with a as its dependent; the group of lib then has nothing left to cancel
        Assert.Equal((0, "Сняты: a, lib/x\n", ""), Run("cancel", "a", "lib/x", "--with-dependents"));
        Assert.Equal(("cancelled", "cancelled"), (State("a"), JsonRead.Str(other.Task("x")!["state"])));
    }

    [Fact]
    public void NewTaskHasNoStageInTheEvent()
    {
        Add("n");
        Assert.Equal(0, Run("cancel", "n").Code);
        Assert.Equal(["n: снята"], EventTexts("cancelled"));
        Assert.Empty(Claude.Stopped);
    }

    [Fact]
    public void EveryIdIsCheckedBeforeAnythingChanges()
    {
        Add("a", new JsonObject { ["state"] = "in_progress", ["pr"] = 7 });
        Gh.AddPr(7, "a");
        Add("b", new JsonObject { ["depends_on"] = new JsonArray("a") });
        Add("m", new JsonObject { ["state"] = "merged" });
        Add("c", new JsonObject { ["state"] = "cancelled" });
        Add("l", new JsonObject { ["state"] = "planning", ["launching"] = Ago(0) });
        Assert.Equal((1, "", "aiflow: нет задачи zz\n"), Run("cancel", "a", "zz"));
        Assert.Equal((1, "", "aiflow: m уже смержена\n"), Run("cancel", "a", "m"));
        Assert.Equal((1, "", "aiflow: c уже снята\n"), Run("cancel", "c"));
        Assert.Equal((1, "", "aiflow: l: сессия как раз запускается, повторите через минуту\n"), Run("cancel", "l"));
        Assert.Equal((1, "", "aiflow: от a зависит b: снимите её тоже или поставьте заново без зависимости\n"), Run("cancel", "a"));
        Assert.Equal("in_progress", State("a"));
        Assert.Empty(Gh.Calls);
        Assert.Empty(EventTexts("cancelled"));
        // with the task that waits for it, both go
        Assert.Equal((0, "Сняты: a, b\n", ""), Run("cancel", "a", "b"));
        Assert.Equal("cancelled", State("b"));
    }

    [Fact]
    public void CancelStopsTheServeProcessesOfTheTask()
    {
        // the entry of a process that is gone
        Add("a", new JsonObject { ["kind"] = "session", ["state"] = "in_progress" });
        var serve = ServeFile.ServePath(Store, "a");
        AiflowJson.Write(serve, new JsonObject
        {
            ["dev"] = new JsonObject { ["name"] = "dev", ["pid"] = 0, ["port"] = 0, ["at"] = Ago(1), ["status"] = "running" },
        });
        Assert.Equal(0, Run("cancel", "a").Code);
        Assert.False(File.Exists(serve));
    }
}

/// <summary><c>aiflow allow-path</c>.</summary>
public sealed class AllowPathCommandTests : ControlCase
{
    [Fact]
    public void TaskThatWaitsIsRetried()
    {
        Add("a", new JsonObject
        {
            ["state"] = "needs_human",
            ["path_request"] = new JsonArray("db/x.sql"),
            ["path_asked"] = true,
        });
        using var _ = new Releaser(Service());
        var (code, stdout, stderr) = Run("allow-path", "a", " `./db/**` ", "db\\seed.sql");
        Assert.True(code == 0, stderr);
        Assert.Equal("a: разрешены db/**, db/seed.sql\n", stdout); // the retry is queued, not applied yet
        var t = Task("a");
        Assert.Equal(["db/**", "db/seed.sql"], ((JsonArray)t["allowed_protected_paths"]!).Select(JsonRead.Str));
        Assert.False(t.ContainsKey("path_request"));
        Assert.False(t.ContainsKey("path_asked"));
        var cmd = Assert.Single(Commands());
        Assert.Equal(("retry", "a"), (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["id"])));
    }

    [Fact]
    public void RunningTaskIsToldOfThePaths()
    {
        Add("a", new JsonObject { ["state"] = "in_progress", ["allowed_protected_paths"] = new JsonArray("docs/**") });
        using var _ = new Releaser(Service());
        var (code, stdout, _) = Run("allow-path", "a", "db/**", "docs/**");
        Assert.Equal(0, code);
        Assert.Equal("a: разрешены docs/**, db/** — задача продолжит работу.\n", stdout);
        var cmd = Assert.Single(Commands());
        Assert.Equal("paths_allowed", JsonRead.Str(cmd["cmd"]));
        Assert.Equal(["db/**", "docs/**"], ((JsonArray)cmd["paths"]!).Select(JsonRead.Str));
    }

    [Fact]
    public void WithoutTheServiceThePassRunsAtOnce()
    {
        Add("a", new JsonObject { ["state"] = "needs_human", ["path_request"] = new JsonArray("db/x.sql") });
        var (code, stdout, _) = Run("allow-path", "a", "db/**");
        Assert.Equal(0, code);
        Assert.Contains("a: разрешены db/** — задача продолжит работу.\n", stdout);
        Assert.Empty(Commands());
    }

    [Theory]
    [InlineData("/etc/x")]
    [InlineData("C:/x")]
    [InlineData("../x")]
    [InlineData("src/../../x")]
    public void PathOutsideTheRepositoryIsRefused(string path)
    {
        Add("a", new JsonObject { ["state"] = "in_progress" });
        Assert.Equal((1, "", $"aiflow: некорректный путь: {path} (нужен glob относительно корня репозитория)\n"), Run("allow-path", "a", path));
        Assert.Empty(Task("a")["allowed_protected_paths"] as JsonArray ?? []);
    }

    [Fact]
    public void AllPathsAtOnceOrTooManyAreRefused()
    {
        Add("a", new JsonObject { ["state"] = "in_progress" });
        Add("m", new JsonObject { ["state"] = "merged" });
        foreach (var all in new[] { "**", "*", "**/*", "./**" })
        {
            Assert.Equal("aiflow: разрешать все пути разом нельзя — укажите конкретную папку или файлы\n", Run("allow-path", "a", all).Err);
        }

        Assert.Equal("aiflow: укажите от 1 до 20 путей\n", Run("allow-path", "a", "''", " ").Err);
        Assert.Equal("aiflow: укажите от 1 до 20 путей\n", Run(["allow-path", "a", .. Enumerable.Range(0, 21).Select(i => $"d{i}/**")]).Err);
        Assert.Equal("aiflow: нет задачи zz\n", Run("allow-path", "zz", "db/**").Err);
        Assert.Equal("aiflow: задача m уже завершена\n", Run("allow-path", "m", "db/**").Err);
        Assert.Empty(Commands());
    }

    [Fact]
    public void AllowPathsDoesNotWaitForARunningPass()
    {
        Add("a", new JsonObject { ["state"] = "needs_human", ["path_request"] = new JsonArray("db/x.sql") });
        using var service = new Releaser(Service());
        var pass = new FileLock(Path.Combine(Store.Runs, "tick.lock"), staleMinutes: 15);
        Assert.True(pass.Acquire());
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (code, stdout, _) = Run("allow-path", "a", "db/**");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), watch.Elapsed.ToString());
            Assert.Equal(0, code);
            Assert.StartsWith("a: разрешены", stdout);
        }
        finally
        {
            pass.Release();
        }

        var cmd = Assert.Single(Commands());
        Assert.Equal(("allow_paths", "a"), (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["id"])));
        Assert.Equal(["db/**"], ((JsonArray)cmd["paths"]!).Select(JsonRead.Str));
        Assert.Equal([PanelLinks.ProjectKey(Root)], Pokes);
        Assert.Empty(Task("a")["allowed_protected_paths"] as JsonArray ?? []); // the service applies it after its pass
    }
}

/// <summary><c>aiflow attach</c> and the task files.</summary>
public sealed class AttachCommandTests : ControlCase
{
    [Fact]
    public void FilesGoToTheTaskFolderAndTheirPathsToItsSession()
    {
        Add("a", new JsonObject { ["state"] = "in_progress" });
        SetConfig(new JsonObject { ["files_keep_days"] = 14 });
        var (code, stdout, stderr) = Run("attach", "a", WriteFile("shot.png"), WriteFile("log.txt"), "--note", "  падает на входе  ");
        Assert.True(code == 0, stderr);
        var folder = TaskControl.TaskFilesDir(Store, "a");
        var shot = Path.Combine(folder, "shot.png");
        var log = Path.Combine(folder, "log.txt");
        Assert.EndsWith($"a: приложено файлов — 2, их пути получит сессия задачи:\n  {shot}\n  {log}\n", stdout);
        Assert.Equal("data", File.ReadAllText(shot));
        Assert.Equal(
            "Пользователь приложил файлы к задаче. Они лежат вне рабочей копии: читай их по этим путям, в PR их не клади "
            + $"(нужен файл в репозитории — скопируй его туда сам).\n- {shot}\n- {log}\n"
            + "Файлы удалятся через 14 дн. после конца задачи.\n\nпадает на входе",
            Amendments("a")[^1]);
        // the same name again gets a number
        var again = Run("attach", "a", "shot.png");
        Assert.Contains($"  {Path.Combine(folder, "shot (2).png")}\n", again.Out);
    }

    [Fact]
    public void WithTheServiceTheAmendmentWaitsForItsPass()
    {
        Add("a", new JsonObject { ["state"] = "in_progress" });
        using var _ = new Releaser(Service());
        Assert.Equal(0, Run("attach", "a", WriteFile("x.txt")).Code);
        var cmd = Assert.Single(Commands());
        Assert.Equal(("amend", "a", "cli"), (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["id"]), JsonRead.Str(cmd["source"])));
        Assert.EndsWith("Файлы удалятся через 30 дн. после конца задачи.", JsonRead.Str(cmd["text"])); // the default files_keep_days
        Assert.Single(Pokes);
    }

    [Fact]
    public void AttachErrors()
    {
        Add("m", new JsonObject { ["state"] = "done" });
        Add("a", new JsonObject { ["state"] = "in_progress" });
        Assert.Equal((1, "", "aiflow: нет файла nope.txt\n"), Run("attach", "a", "nope.txt"));
        Assert.Equal((1, "", "aiflow: задача m уже завершена — поставьте новую\n"), Run("attach", "m", WriteFile("x.txt")));
        Assert.Equal((1, "", "aiflow: задача zz не найдена\n"), Run("attach", "zz", "x.txt"));
        Assert.False(Directory.Exists(TaskControl.TaskFilesDir(Store, "m")));
        Assert.Empty(Commands());
    }

    [Fact]
    public void SizeLimits()
    {
        Add("a", new JsonObject { ["state"] = "in_progress" });
        var big = new byte[TaskControl.FileMax + 1];
        var e = Assert.Throws<AiflowError>(() => TaskControl.SaveTaskFiles(Store, "a", [("small.txt", [1]), ("big.bin", big)]));
        Assert.Equal("файл больше 50 МБ: big.bin", e.Message);
        var part = new byte[TaskControl.FileMax - 1];
        var many = Enumerable.Range(0, 5).Select(i => ($"p{i}", part)).ToList();
        Assert.Equal("больше 200 МБ за раз", Assert.Throws<AiflowError>(() => TaskControl.SaveTaskFiles(Store, "a", many)).Message);
        Assert.Equal("нет файлов", Assert.Throws<AiflowError>(() => TaskControl.SaveTaskFiles(Store, "a", [])).Message);
        Assert.False(Directory.Exists(TaskControl.TaskFilesDir(Store, "a")));
    }

    [Theory]
    [InlineData("../dir/a:b?.txt", "a_b_.txt")]
    [InlineData("C:\\Users\\x\\report.pdf", "report.pdf")]
    [InlineData(" .hidden. ", "hidden")]
    [InlineData("...", "file")]
    [InlineData("", "file")]
    public void SafeFileNameKeepsOnlyTheName(string name, string expected) =>
        Assert.Equal(expected, TaskControl.SafeFileName(name));

    [Fact]
    public void LongNameKeepsItsExtension()
    {
        Assert.Equal(new string('a', 110) + ".png", TaskControl.SafeFileName(new string('a', 200) + ".png"));
        // an "extension" longer than 9 characters is a part of the name
        Assert.Equal(new string('a', 100) + "." + new string('b', 19), TaskControl.SafeFileName(new string('a', 100) + "." + new string('b', 30)));
    }

    [Fact]
    public void NameWithoutAnExtensionIsNumberedWhole()
    {
        Add("a", new JsonObject { ["state"] = "in_progress" });
        var saved = TaskControl.SaveTaskFiles(Store, "a", [(".env", [1]), (".env", [2]), ("notes", [3]), ("notes", [4]), ("a.b.txt", [5]), ("a.b.txt", [6])]);
        Assert.Equal(["env", "env (2)", "notes", "notes (2)", "a.b.txt", "a.b (2).txt"], saved.Select(Path.GetFileName));
    }

    [Fact]
    public void AFractionOfAKeepDayIsWrittenWithAPoint() =>
        Assert.EndsWith("Файлы удалятся через 0.5 дн. после конца задачи.", TaskControl.FilesAmendment(["x"], "", 0.5));
}

/// <summary><c>aiflow notify</c>, without the service and through it.</summary>
public sealed class NotifyCommandTests : ControlCase
{
    public NotifyCommandTests()
    {
        Add("x", new JsonObject { ["state"] = "in_progress", ["created_at"] = Ago(60) });
        Register();
    }

    [Fact]
    public void WithoutTheServiceTheEventIsDeliveredHere()
    {
        var (code, stdout, stderr) = Run("notify", "--task", "x", "--key", "build-1", "сборка", "упала");
        Assert.True(code == 0, stderr);
        Assert.Equal("repo/x: событие принято\n", stdout);
        Assert.Equal("сборка упала", Amendments("x")[^1]); // the pass ran: the monitor does not
        Assert.Equal((0, "это событие уже доставлено\n", ""), Run("notify", "--task", "x", "--key", "build-1", "сборка", "упала"));
        Assert.Single(Amendments("x"));
    }

    [Fact]
    public void TextFromAFileOrStdin()
    {
        WriteFile("ev.txt", "из файла\r\nвторая строка");
        Assert.Equal(0, Run("notify", "--task", "x", "--file", "ev.txt").Code);
        Assert.Equal("из файла\nвторая строка", Amendments("x")[^1]);
        Assert.Equal(0, RunWithInput("со stdin", "notify", "--task", "x", "--file", "-").Code);
        Assert.Equal("со stdin", Amendments("x")[^1]);
    }

    [Fact]
    public void EmptyOrUndeliveredEventIsAnError()
    {
        Assert.Equal((1, "", "aiflow: пустое событие: передайте текст аргументом или --file\n"), Run("notify", " "));
        Assert.Equal((1, "", "aiflow: событие не доставлено: no task matches the event\n"),
            Run("notify", "--task", "nope", "--no-fallback", "текст"));
    }

    [Fact]
    public void WorksOutsideARepository()
    {
        RepoRoot = () => throw new AiflowError("not a git repository");
        Assert.Equal((0, "repo/x: событие принято\n", ""), Run("notify", "--task", "x", "текст"));
        Assert.Equal("текст", Amendments("x")[^1]);
    }

    [Fact]
    public void TheServiceDeliversTheEvent()
    {
        PanelUrl = Base;
        Panel.NotifyAnswer = AiflowJson.Dumps(new JsonObject
        {
            ["ok"] = true,
            ["results"] = new JsonArray(new JsonObject { ["ok"] = true, ["project"] = Root, ["task"] = "x" }),
        });
        var (code, stdout, _) = Run("notify", "--branch", "ai/x", "--source", "ci", "--key", "k1", "--port", "5173", "красная сборка");
        Assert.Equal(0, code);
        Assert.Equal("repo/x: событие принято\n", stdout);
        var (path, token, type, body) = Assert.Single(Panel.Requests);
        Assert.Equal(("/api/notify", ServiceClient.NotifyToken(), "application/json"), (path, token, type));
        Assert.Equal(new JsonObject
        {
            ["text"] = "красная сборка",
            ["source"] = "ci",
            ["key"] = "k1",
            ["port"] = 5173,
            ["branch"] = "ai/x",
        }.ToJsonString(), body.ToJsonString());
        Assert.Empty(Commands()); // no delivery here
        Assert.Empty(Amendments("x"));
    }

    [Fact]
    public void WithoutHintsThePathIsTheCurrentFolder()
    {
        PanelUrl = Base;
        Panel.NotifyAnswer = """{"ok": true, "results": [{"ok": true, "duplicate": true}]}""";
        Assert.Equal((0, "это событие уже доставлено\n", ""), Run("notify", "--no-fallback", "текст"));
        var body = Panel.Requests.Single().Body;
        Assert.Equal(("notify", Tmp, false), (JsonRead.Str(body["source"]), JsonRead.Str(body["path"]), (bool)body["fallback"]!));
    }

    [Fact]
    public void ARefusalOfTheServiceIsAnErrorWithoutFallback()
    {
        PanelUrl = Base;
        Panel.NotifyAnswer = """{"ok": true, "results": [{"ok": false, "error": "no task matches the event"}]}""";
        Assert.Equal((1, "", "aiflow: событие не доставлено: no task matches the event\n"), Run("notify", "--task", "x", "текст"));
        Assert.Empty(Commands());
        Assert.Empty(Amendments("x"));
    }

    [Theory]
    [InlineData("down")]
    [InlineData("403")]
    [InlineData("no results")]
    [InlineData("empty results")]
    [InlineData("not json")]
    public void WithoutAnAnswerOfTheServiceTheEventIsDeliveredHere(string failure)
    {
        PanelUrl = Base;
        switch (failure)
        {
            case "down":
                Panel.Down = true;
                break;
            case "403":
                Panel.NotifyStatus = HttpStatusCode.Forbidden;
                Panel.NotifyAnswer = """{"ok": true, "results": [{"ok": false, "error": "forbidden"}]}""";
                break;
            case "no results":
                Panel.NotifyAnswer = """{"ok": true}""";
                break;
            case "empty results":
                Panel.NotifyAnswer = """{"ok": true, "results": []}""";
                break;
            default:
                Panel.NotifyAnswer = "<html>";
                break;
        }

        Assert.Equal((0, "repo/x: событие принято\n", ""), Run("notify", "--task", "x", "текст"));
        Assert.Equal("текст", Amendments("x")[^1]);
    }
}

/// <summary><c>aiflow statusline</c>.</summary>
public sealed class StatuslineCommandTests : ControlCase
{
    [Fact]
    public void OneLineOfCounts()
    {
        Add("p", new JsonObject { ["state"] = "planning" });
        Add("r", new JsonObject { ["state"] = "in_review" });
        Add("n", new JsonObject { ["state"] = "new" });
        Add("h", new JsonObject { ["state"] = "needs_human" });
        Add("w", new JsonObject { ["state"] = "plan_review" });
        Add("ok", new JsonObject { ["state"] = "plan_review", ["plan_approved"] = true });
        Add("m", new JsonObject { ["state"] = "merged" });
        Assert.Equal((0, "aiflow: 2 в работе, 1 в очереди, 2 ждут вас, монитор остановлен\n", ""), Run("statusline"));
        SetPauses("manual");
        using var _ = new Releaser(Service());
        Assert.Equal("aiflow: 2 в работе, 1 в очереди, 2 ждут вас, пауза\n", Run("statusline").Out);
    }

    [Fact]
    public void NothingToSayIsNoLine()
    {
        Add("m", new JsonObject { ["state"] = "merged" });
        Assert.Equal((0, "", ""), Run("statusline"));
    }

    [Fact]
    public void OutsideARepositoryOrBeforeInitItIsEmpty()
    {
        Add("n");
        RepoRoot = () => throw new AiflowError("not a git repository");
        Assert.Equal((0, "", ""), Run("statusline"));
        var bare = Path.Combine(Tmp, "bare");
        Directory.CreateDirectory(bare);
        RepoRoot = () => bare;
        Assert.Equal((0, "", ""), Run("statusline"));
    }
}

/// <summary>The English texts of the queue-control commands.</summary>
public sealed class EnglishControlCommandTests() : ControlCase("en")
{
    [Fact]
    public void RetryAndPause()
    {
        Assert.Equal((1, "", "aiflow: no task nope\n"), Run("retry", "nope"));
        Assert.EndsWith("The queue is paused (new sessions do not start, running ones continue).\n", Run("pause").Out);
        SetPauses("base_missing");
        Assert.EndsWith("The queue is still paused, this command does not lift it: no base branch — the pause lifts on its own "
            + "when the base branch appears on origin: create it or fix base_branch in .aiflow/config.json.\n", Run("resume").Out);
        SetPauses("integration_red");
        Assert.EndsWith("The queue continues. The review and the merge wait: base branch is red — review and merge resume on their "
            + "own when the base branch build turns green. To continue them with the red branch: aiflow resume --red; to add a task "
            + "that fixes it: aiflow fix-base.\n", Run("resume").Out);
        SetPauses();
        Assert.Equal("The base branch does not hold review and merge: nothing to fix.\n", Run("fix-base").Out);
        Assert.Equal("The base branch does not hold review and merge: nothing to continue.\n", Run("resume", "--red").Out);
    }

    [Fact]
    public void HoldAllowPathAndCancel()
    {
        Add("a", new JsonObject { ["state"] = "in_progress", ["pr"] = 7 });
        Gh.AddPr(7, "a");
        using (new Releaser(Service()))
        {
            Assert.Equal("a: paused — the queue does not move it, a running session turn finishes. Lift: aiflow unhold a\n", Run("hold", "a").Out);
            Assert.Equal("a: resumed\n", Run("unhold", "a").Out);
            Assert.Equal("Retry of a is queued.\n", Run("retry", "a").Out);
            Assert.Equal("a: allowed: db/**. The task continues.\n", Run("allow-path", "a", "db/**").Out);
        }

        Assert.Equal("aiflow: all paths at once cannot be allowed: give a folder or files\n", Run("allow-path", "a", "**").Err);
        Assert.Equal("aiflow: bad path: ../x (a glob relative to the repository root is needed)\n", Run("allow-path", "a", "../x").Err);
        Assert.Equal("aiflow: give 1 to 20 paths\n", Run("allow-path", "a", "").Err);
        Gh.CallRc = 1;
        Assert.Equal("Warning: a: PR #7 is not closed: gh failed\nCancelled: a\n", Run("cancel", "a").Out);
        Assert.Equal(["pr", "close", "7", "--comment", "The task is cancelled in aiflow. The branch is kept."], Gh.Calls[^1]);
        Assert.Equal(["a: cancelled (was in the stage \"in progress\")"], EventTexts("cancelled"));
        Assert.Equal("aiflow: a is already cancelled\n", Run("cancel", "a").Err);
        Assert.Equal("aiflow: a is already finished\n", Run("hold", "a").Err);
    }

    [Fact]
    public void AttachNotifyAndStatusline()
    {
        Add("a", new JsonObject { ["state"] = "in_progress", ["created_at"] = Ago(60) });
        Add("n");
        Register();
        using (new Releaser(Service()))
        {
            var attached = Run("attach", "a", WriteFile("x.txt"), "--note", "see");
            Assert.StartsWith("a: 1 files attached; the task session gets their paths:\n  ", attached.Out);
            Assert.StartsWith("The user attached files to the task. They are outside the working copy", JsonRead.Str(Commands()[^1]["text"]));
            Assert.EndsWith("\n\nsee", JsonRead.Str(Commands()[^1]["text"]));
            Assert.Equal("aiflow: 1 in work, 1 queued\n", Run("statusline").Out);
        }

        Assert.Equal("a file is larger than 50 MB: b", Assert.Throws<AiflowError>(() =>
            TaskControl.SaveTaskFiles(Store, "a", [("b", new byte[TaskControl.FileMax + 1])])).Message);
        Assert.EndsWith("The files are deleted 14 days after the task ends.", TaskControl.FilesAmendment(["x"], " ", 14));
        Assert.Equal("aiflow: no file y.txt\n", Run("attach", "a", "y.txt").Err);
        Assert.Equal("aiflow: empty event: give the text as an argument or with --file\n", Run("notify").Err);
        Assert.Equal("repo/a: the event is accepted\n", Run("notify", "--task", "a", "text").Out);
        // the pass of notify started the new task
        Assert.Equal("aiflow: 2 in work, monitor stopped\n", Run("statusline").Out);
    }
}

/// <summary>Releases a lock at the end of a <c>using</c>.</summary>
public sealed class Releaser(FileLock held) : IDisposable
{
    public void Dispose() => held.Release();
}
