using System.Text.Json.Nodes;
using static Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Tests.Prompts;

/// <summary>
/// Dependencies of tasks: how another project writes one, the task it names, how one is added and removed. Its split
/// into project and task is tested in <c>Aiflow.Core.Tests</c>.
/// </summary>
public sealed class DepsTests : PromptTests
{
    [Fact]
    public void DepFromWritesTheDependencyAsTheOtherProjectDoes()
    {
        var here = Store;
        var there = new Store(Path.Combine(Project.Tmp, "lib"));
        Assert.Equal("x", DepFrom(here, here, "x"));
        Assert.Equal("repo/x", DepFrom(here, there, "x"));
        Assert.Equal("y", DepFrom(here, there, "lib/y"));
        Assert.Equal("web/z", DepFrom(here, there, "web/z"));
        Assert.Equal("x", DepFrom(there, here, "repo/x"));
        Assert.Equal("lib/x", DepFrom(there, here, "x"));
    }

    [Fact]
    public void TaskRefOfThisProjectByIdOrByName()
    {
        Assert.Equal((Store, "a"), TaskRef(Store, "a"));
        Assert.Equal((Store, "a"), TaskRef(Store, "repo/a"));
    }

    [Fact]
    public void TaskRefOfAProjectThatIsNotInTheServiceNamesTheOthers()
    {
        var e = Assert.Throws<AiflowError>(() => TaskRef(Store, "lib/a"));
        Assert.Equal("нет проекта lib в службе aiflow. Есть: других проектов нет", e.Message);
        var lib = Neighbour("lib");
        var other = TaskRef(Store, "lib/a");
        Assert.Equal(lib, other.Store.Root);
        Assert.Equal("a", other.Id);
        e = Assert.Throws<AiflowError>(() => TaskRef(Store, "web/a"));
        Assert.Equal("нет проекта web в службе aiflow. Есть: lib", e.Message);
    }

    [Fact]
    public void SetAfterAddsTheDependencyAndForgetsTheOldChecks()
    {
        var a = Add("a", new JsonObject { ["depends_on"] = new JsonArray("lib/x") });
        a["deps_published"] = new JsonArray("lib/x", "lib/gone");
        a["deps_checked"] = new JsonObject { ["lib/x"] = new JsonObject { ["note"] = "ждёт" } };
        Store.SaveTask(a);
        Add("b");
        var t = SetAfter(Store, "a", "b");
        Assert.Equal("[\"lib/x\", \"b\"]", AiflowJson.Line(t["depends_on"]));
        Assert.Equal("[\"lib/x\"]", AiflowJson.Line(t["deps_published"]));
        Assert.False(t.ContainsKey("deps_checked"));
        var saved = Store.Task("a")!;
        Assert.Equal(AiflowJson.Line(t), AiflowJson.Line(saved));
        var ev = Store.Events().Last()!;
        Assert.Equal("deps", JsonRead.Str(ev["kind"]));
        Assert.Equal("a: поставлена после b", JsonRead.Str(ev["text"]));
        Assert.False(File.Exists(Path.Combine(Store.Runs, "tick.lock")));
    }

    [Fact]
    public void SetAfterRemovesTheDependency()
    {
        Add("b");
        var a = Add("a", new JsonObject { ["depends_on"] = new JsonArray("b", "c") });
        a["deps_published"] = new JsonArray("b");
        Store.SaveTask(a);
        var t = SetAfter(Store, "a", "b", remove: true);
        Assert.Equal("[\"c\"]", AiflowJson.Line(t["depends_on"]));
        Assert.Equal("[]", AiflowJson.Line(t["deps_published"]));
        Assert.Equal("a: больше не ждёт b", JsonRead.Str(Store.Events().Last()!["text"]));
        var e = Assert.Throws<AiflowError>(() => SetAfter(Store, "a", "b", remove: true));
        Assert.Equal("a не зависит от b", e.Message);
    }

    [Fact]
    public void SetAfterATaskOfANeighbour()
    {
        var lib = Neighbour("lib");
        var other = new Store(lib);
        other.SaveTask(new JsonObject { ["id"] = "x", ["state"] = "planning", ["depends_on"] = new JsonArray() });
        Add("a");
        Assert.Equal("[\"lib/x\"]", AiflowJson.Line(SetAfter(Store, "a", "lib/x")["depends_on"]));
        other.SaveTask(new JsonObject { ["id"] = "y", ["state"] = "planning", ["depends_on"] = new JsonArray("repo/b") });
        Add("b");
        var e = Assert.Throws<AiflowError>(() => SetAfter(Store, "b", "lib/y"));
        Assert.Equal("lib/y сама ждёт b: получится круг", e.Message);
    }

    [Fact]
    public async Task SetAfterWaitsForTheQueueLock()
    {
        Add("a");
        Add("b");
        var held = new FileLock(Path.Combine(Store.Runs, "tick.lock"));
        Assert.True(held.Acquire());
        try
        {
            var clock = new FixedClock(DateTimeOffset.UtcNow);
            var released = Task.Run(async () =>
            {
                await Task.Delay(300);
                held.Release();
            });
            var t = SetAfter(Store, "a", "b", clock: clock);
            Assert.Equal("[\"b\"]", AiflowJson.Line(t["depends_on"]));
            await released;
        }
        finally
        {
            held.Release();
        }
    }

    /// <summary>A second project registered in the service of the temporary aiflow home.</summary>
    private string Neighbour(string name)
    {
        var root = Path.Combine(Project.Tmp, name);
        AiflowJson.Write(Path.Combine(root, ".aiflow", "config.json"), new JsonObject());
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "projects.json"), new JsonObject
        {
            ["projects"] = new JsonArray(new JsonObject { ["root"] = Project.Root }, new JsonObject { ["root"] = root }),
        });
        return root;
    }
}
