using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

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
        PyJson.Write(Path.Combine(root, "runs", "config.json"),
            new JsonObject { ["protected_paths"] = new JsonArray(".github/**", "runs/**") });
        File.WriteAllText(Path.Combine(root, ".gitignore"), "bin/\nruns/\n");
        return root;
    }
}

/// <summary><c>OldSettings</c> of <c>test_dispatcher.py</c>, the first two tests: advice about defaults of earlier versions.</summary>
public sealed class OldSettingsTests : IDisposable
{
    private readonly TempProject _p = new();

    public void Dispose() => _p.Dispose();

    [Fact]
    public void OldDefaultsAreNamed()
    {
        Assert.Empty(Settings.StaleSettings(Settings.DefaultConfig()));
        var advice = Settings.StaleSettings(new JsonObject
        {
            ["notify"] = "important",
            ["worker_model"] = "sonnet",
            ["protected_paths"] = new JsonArray(".github/**", "**/auth/**"),
        });
        Assert.Equal(new[] { "auth_path", "notify", "worker_model" }, advice.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("0.2.47", advice["notify"], StringComparison.Ordinal);
        Assert.Contains("\"worker_model\": \"sonnet\"", advice["worker_model"], StringComparison.Ordinal);
    }

    [Fact]
    public void EachAdviceIsGivenOnceAndTheSettingsStay()
    {
        var config = Path.Combine(_p.Store.Runs, "config.json");
        PyJson.Write(config, new JsonObject { ["notify"] = "important" });
        Assert.Equal(new[] { "notify" }, _p.Store.NewAdvice().Keys);
        Assert.Empty(_p.Store.NewAdvice());

        PyJson.Write(config, new JsonObject { ["notify"] = "important", ["worker_model"] = "opus" });
        Assert.Equal(new[] { "worker_model" }, _p.Store.NewAdvice().Keys);
        Assert.Equal(new[] { "notify", "worker_model" }, _p.Store.Advice().Keys.Order(StringComparer.Ordinal));
        Assert.Equal("important", (string)_p.Store.Config()["notify"]!);
    }
}

/// <summary>
/// <c>TaskSchema</c> of <c>test_dispatcher.py</c>: a new task has only described keys, and <see cref="TaskKeys.All"/>
/// is the field list of <c>class Task</c> in <c>aiflow_task.py</c>. The two AST tests stay in Python.
/// </summary>
public sealed partial class TaskSchemaTests
{
    [Fact]
    public void ANewTaskHasOnlyDescribedKeys()
    {
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = "a", ["text"] = "x" });
        Assert.Empty(t.Select(p => p.Key).Except(TaskKeys.All));
    }

    [Fact]
    public void KeysAreThePythonTaskFields()
    {
        var fields = new List<string>();
        var inside = false;
        foreach (var line in File.ReadAllLines(Path.Combine(RepoPaths.Scripts, "aiflow_task.py")))
        {
            if (line.Length > 0 && !char.IsWhiteSpace(line[0]) && line[0] != '#')
            {
                // a line at the left margin ends the class block; only `class Task(` opens the one we read
                inside = line.StartsWith("class Task(", StringComparison.Ordinal);
                continue;
            }

            if (inside && Field().Match(line) is { Success: true } m)
            {
                fields.Add(m.Groups[1].Value);
            }
        }

        Assert.NotEmpty(fields);
        Assert.Equal(fields, TaskKeys.All);
    }

    [GeneratedRegex(@"^    (\w+):")]
    private static partial Regex Field();
}
