using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary><c>StateDir</c> of <c>test_dispatcher.py</c>: the old <c>runs/</c> folder works and moves to <c>.aiflow/</c>.</summary>
public sealed class StateDirTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "aiflow-statedir-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    [Fact]
    public void OldFolderWorksUntilTheProjectMoves()
    {
        var root = Legacy();
        Assert.Equal("runs", Path.GetFileName(new Store(root).Runs));
        var fresh = Path.Combine(_tmp, "new");
        Directory.CreateDirectory(fresh);
        Assert.Equal(".aiflow", Path.GetFileName(new Store(fresh).Runs));
    }

    [Fact]
    public void MoveWaitsForRunningTasks()
    {
        var root = Legacy();
        var store = new Store(root);
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = "a", ["text"] = "x" });
        store.SaveTask(t);
        Assert.Null(Store.MigrateStateDir(root));
        Assert.True(Directory.Exists(Path.Combine(root, "runs")));

        t["state"] = "merged";
        store.SaveTask(t);
        Assert.False(string.IsNullOrEmpty(Store.MigrateStateDir(root)));
        Assert.False(Directory.Exists(Path.Combine(root, "runs")));
        var moved = new Store(root);
        Assert.Equal(".aiflow", Path.GetFileName(moved.Runs));
        Assert.Equal("merged", (string)moved.Task("a")!["state"]!);
        Assert.Equal("bin/\n.aiflow/\n", File.ReadAllText(Path.Combine(root, ".gitignore")));
        var paths = moved.Config()["protected_paths"]!.AsArray().Select(p => (string)p!).ToList();
        Assert.Contains(".aiflow/**", paths);
        Assert.DoesNotContain("runs/**", paths);
        Assert.Null(Store.MigrateStateDir(root));
    }

    private string Legacy()
    {
        var root = Path.Combine(_tmp, "old");
        Directory.CreateDirectory(Path.Combine(root, "runs"));
        AiflowJson.Write(Path.Combine(root, "runs", "config.json"),
            new JsonObject { ["protected_paths"] = new JsonArray(".github/**", "runs/**") });
        File.WriteAllText(Path.Combine(root, ".gitignore"), "bin/\nruns/\n");
        return root;
    }
}
