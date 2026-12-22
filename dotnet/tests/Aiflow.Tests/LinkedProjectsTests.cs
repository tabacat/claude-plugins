using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;

namespace Aiflow.Tests;

/// <summary>
/// The commands with a task of a neighbour project of the service (<c>LinkedProjects</c> of <c>test_dispatcher.py</c>,
/// the command half): <c>after</c>, <c>amend</c>, <c>status --project</c> and <c>enqueue --project</c>.
/// </summary>
public sealed class LinkedProjectsTests : CliCase
{
    private readonly string _lib;
    private readonly Store _other;

    public LinkedProjectsTests()
    {
        _lib = Path.Combine(Tmp, "lib");
        Directory.CreateDirectory(Path.Combine(_lib, ".aiflow"));
        AiflowJson.Write(Path.Combine(_lib, ".aiflow", "config.json"), new JsonObject { ["description"] = "shared packages" });
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "projects.json"), new JsonObject
        {
            ["projects"] = new JsonArray(new JsonObject { ["root"] = Root }, new JsonObject { ["root"] = _lib }),
        });
        _other = new Store(_lib);
        Dispatcher.SeeBase(_other.Root, "master", true, DateTimeOffset.UtcNow);
    }

    [Fact]
    public void AfterCommandTakesATaskOfANeighbour()
    {
        LibTask("x", "new");
        Add("a");
        var (code, stdout, _) = Run("after", "lib/x", "a");
        Assert.Equal(0, code);
        Assert.Equal("lib/x начнётся после a (планирование — когда она пойдёт на ревью, работа — после её мержа)\n", stdout);
        Assert.Equal(["repo/a"], Deps("x", _other));
        Assert.Equal(0, Run("after", "lib/x", "a", "--remove").Code);
        Assert.Empty(Deps("x", _other));
        Assert.Contains("нет проекта", Run("after", "zzz/x", "a").Err);
    }

    [Fact]
    public void AfterCommandErrors()
    {
        LibTask("x", "new");
        Add("a", new JsonObject { ["depends_on"] = new JsonArray("lib/x") });
        Assert.Contains("круг", Run("after", "lib/x", "a").Err);
        Assert.Contains("нет проекта", Run("after", "a", "zzz/x").Err);
        Assert.Contains("нет задачи", Run("after", "a", "lib/nope").Err);
        Assert.Equal(0, Run("after", "a", "lib/x", "--remove").Code);
        Assert.Empty(Deps("a"));
        Assert.Equal(0, Run("after", "a", "lib/x").Code);
        Assert.Equal(["lib/x"], Deps("a"));
    }

    [Fact]
    public void AmendReachesATaskOfANeighbour()
    {
        LibTask("x", "planning");
        Assert.Equal(0, Run("amend", "lib/x", "serve the fonts folder").Code);
        Assert.Equal("serve the fonts folder", JsonRead.Str(((JsonArray)Task("x", _other)["amendments"]!)[^1]!["text"]));
        Assert.Contains("не найдена", Run("amend", "lib/nope", "x").Err);
    }

    [Fact]
    public void CancelTakesATaskOfANeighbour()
    {
        // the cancel part of test_after_and_cancel_take_a_task_of_the_other_project
        LibTask("x", "in_progress", pr: 5);
        Gh.AddPr(5, "x");
        Add("a");
        var (code, stdout, _) = Run("cancel", "lib/x", "a");
        Assert.Equal(0, code);
        Assert.Equal("Сняты: lib/x, a\n", stdout);
        Assert.Equal("cancelled", State("x", _other));
        Assert.Equal("cancelled", State("a"));
        Assert.Equal("5", Gh.Calls.Single()[2]);
        Assert.Contains("нет проекта", Run("cancel", "zzz/x").Err);
    }

    [Fact]
    public void StatusOfANeighbour()
    {
        LibTask("x", "new");
        Add("a");
        var state = (JsonObject)AiflowJson.Parse(Run("status", "--json", "--project", "lib").Out)!;
        Assert.Equal(["x"], ((JsonArray)state["tasks"]!).Select(t => JsonRead.Str(t!["id"])));
        Assert.Contains("нет проекта", Run("status", "--project", "nope").Err);
    }

    [Fact]
    public void EnqueueIntoANeighbourWithThen()
    {
        Add("a");
        var (code, _, stderr) = Run("enqueue", "--project", "lib", "--then", "a", WriteTasks(new JsonObject { ["id"] = "y", ["text"] = "y" }));
        Assert.True(code == 0, stderr);
        Assert.Equal("new", State("y", _other));
        Assert.Equal(["lib/y"], Deps("a"));
        Assert.Contains("no project", Run("enqueue", "--project", "zzz", WriteTasks(new JsonObject { ["id"] = "z", ["text"] = "z" })).Err);
    }

    [Fact]
    public void DependencyOnATaskOfThisProjectIsWrittenWithItsProject()
    {
        Add("a");
        var (code, stdout, _) = Run("enqueue", "--project", "lib",
            WriteTasks(new JsonObject { ["id"] = "y", ["text"] = "y", ["depends_on"] = new JsonArray("a") }));
        Assert.Equal(0, code);
        Assert.Equal(["repo/a"], Deps("y", _other));
        Assert.Contains("Зависимость a — задача проекта repo: записана как repo/a", stdout);
        new Dispatcher(_other, Claude.With(_other.Root), Gh, Spawners).Tick();
        Assert.Equal("new", State("y", _other));
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void DependencyWithAProjectIsKeptAsWritten()
    {
        Add("a");
        Run("enqueue", "--project", "lib", WriteTasks(new JsonObject { ["id"] = "y", ["text"] = "y", ["depends_on"] = new JsonArray("repo/a") }));
        Assert.Equal(["repo/a"], Deps("y", _other));
    }

    [Fact]
    public void BareDependencyOfANeighbourIsFound()
    {
        LibTask("x", "new");
        var (code, stdout, _) = Run("enqueue", WriteTasks(new JsonObject { ["id"] = "n", ["text"] = "n", ["depends_on"] = new JsonArray("x") }));
        Assert.Equal(0, code);
        Assert.Equal(["lib/x"], Deps("n"));
        Assert.Contains("записана как lib/x", stdout);
    }

    [Fact]
    public void UnknownDependencyIsRefused()
    {
        var (code, _, stderr) = Run("enqueue", "--project", "lib",
            WriteTasks(new JsonObject { ["id"] = "y", ["text"] = "y", ["depends_on"] = new JsonArray("unknown") }));
        Assert.Equal(1, code);
        Assert.Matches("нет ни в проекте lib, ни в соседних.*<проект>/<id>", stderr);
        Assert.Null(_other.Task("y"));
        // a cancelled task of a neighbour is not looked up from this project
        LibTask("gone", "cancelled");
        var gone = Run("enqueue", WriteTasks(new JsonObject { ["id"] = "b", ["text"] = "b", ["depends_on"] = new JsonArray("gone") }));
        Assert.Contains("неизвестная зависимость gone", gone.Err);
        Assert.Null(Store.Task("b"));
    }

    [Fact]
    public void ThenThatMakesACycleIsRefused()
    {
        LibTask("x", "new");
        Add("a", new JsonObject { ["depends_on"] = new JsonArray("lib/x") });
        var (code, _, stderr) = Run("enqueue", "--project", "lib", "--then", "a",
            WriteTasks(new JsonObject { ["id"] = "y", ["text"] = "y", ["depends_on"] = new JsonArray("repo/a") }));
        Assert.Equal(1, code);
        Assert.Contains("получится круг", stderr);
    }

    private void LibTask(string tid, string state, int? pr = null)
    {
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = tid, ["text"] = "x", ["title"] = "Static covers" });
        t["state"] = state;
        if (pr is not null)
        {
            t["pr"] = pr;
        }

        _other.SaveTask(t);
    }

    private List<string> Deps(string tid, Store? store = null) => [.. ((JsonArray)Task(tid, store)["depends_on"]!).Select(JsonRead.Str)];
}
