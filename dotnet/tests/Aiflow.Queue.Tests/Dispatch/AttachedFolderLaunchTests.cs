using System.Text.Json.Nodes;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>The attached folders at a launch and a resume: the prompt block, --add-dir, the missing ones in the task log.</summary>
public sealed class AttachedFolderLaunchTests : ProjectCase
{
    private string ConfigureFolders(out string missing)
    {
        var present = Directory.CreateDirectory(Path.Combine(Project.Tmp, "design")).FullName;
        missing = Path.Combine(Project.Tmp, "gone");
        SetConfig(new JsonObject
        {
            ["folders"] = new JsonArray(
                new JsonObject
                {
                    ["path"] = present,
                    ["label"] = "UI",
                    ["description"] = "mockups",
                    ["roles"] = new JsonArray("planner", "worker"),
                },
                new JsonObject { ["path"] = missing, ["label"] = "Old", ["roles"] = new JsonArray("planner") }),
        });
        return present;
    }

    private List<JsonObject> LogLines(string tid) =>
        [.. File.ReadAllLines(Path.Combine(Store.Runs, tid, "log.jsonl"))
            .Where(line => line.Length > 0)
            .Select(line => (JsonObject)PyJson.Parse(line)!)];

    [Fact]
    public void PlannerGetsItsFoldersOnDiskAndTheMissingOneIsLogged()
    {
        var present = ConfigureFolders(out var missing);
        Add("a");
        Tick();

        var launch = LastLaunched;
        Assert.Equal("aiflow:planner", Py.Str(launch["agent"]));
        var prompt = Py.Str(launch["prompt"]);
        Assert.Contains("Folders attached to the project, outside the working copy", prompt, StringComparison.Ordinal);
        Assert.Contains($"- UI — {present} (read-only): mockups", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(missing, prompt, StringComparison.Ordinal);
        Assert.Equal([present], ((JsonArray)launch["dirs"]!).Select(d => Py.Str(d)));

        var logged = Assert.Single(LogLines("a"), l => Py.Str(l["kind"]) == "folder_missing");
        Assert.Equal(("Old", missing, "planner"), (Py.Str(logged["label"]), Py.Str(logged["path"]), Py.Str(logged["role"])));

        // the times of the plan: the reviewer later marks a folder that changed after them
        var times = Task("a")[TaskKeys.FolderTimes]!.AsObject();
        Assert.Equal([AttachedFolders.Norm(present)], times.Select(kv => kv.Key));
    }

    [Fact]
    public void ResumedSessionGetsItsFoldersAgain()
    {
        var present = ConfigureFolders(out _);
        Add("a");
        Tick();
        var sid = Sid("a", "planner");
        Claude.FinishTurn(sid, "stopped", minutesAgo: 10);
        Age("a", 10, "planner");
        Tick();

        var resumed = Assert.Single(Claude.Resumed);
        Assert.Equal([present], ((JsonArray)resumed["dirs"]!).Select(d => Py.Str(d)));
    }

    [Fact]
    public void LaunchWithoutFoldersHasNoBlockNoDirsAndNoTimes()
    {
        Add("a");
        Tick();

        Assert.DoesNotContain("Folders attached", Py.Str(LastLaunched["prompt"]), StringComparison.Ordinal);
        Assert.False(LastLaunched.ContainsKey("dirs"));
        Assert.False(Task("a").ContainsKey(TaskKeys.FolderTimes));
    }
}
