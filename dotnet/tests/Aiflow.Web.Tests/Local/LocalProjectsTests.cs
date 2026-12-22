using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Testing;
using Aiflow.View;

namespace Aiflow.Server.Tests.Local;

[Collection(LocalCollection.Name)]
public sealed class LocalProjectsTests() : LocalCase("en"), IDisposable
{
    private readonly TempProject _project = new();

    public new void Dispose()
    {
        _project.Dispose();
        base.Dispose();
    }

    /// <summary>The first 10 hex digits of SHA-1 over the full path; on Windows in lower case.</summary>
    private static string Key(string root)
    {
        var path = Path.GetFullPath(root);
        if (OperatingSystem.IsWindows())
        {
            path = path.ToLowerInvariant();
        }

        return Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(path)))[..10];
    }

    private static async Task<IReadOnlyList<JsonObject>> ProjectsAsync(IPanelLinks links, params string[] roots) =>
        await new LocalProjects(() => roots, TimeProvider.System, links).ProjectsAsync(CancellationToken.None);

    private sealed class BrokenLinks : IPanelLinks
    {
        public string PanelUrl() => throw new IOException("disk gone");

        public bool ProtocolRegistered() => false;
    }

    /// <summary>Fails the first <paramref name="failures"/> reads, then gives no panel.</summary>
    private sealed class FlakyLinks(int failures) : IPanelLinks
    {
        private int _left = failures;

        public string PanelUrl() => _left-- > 0 ? throw new IOException("disk gone") : string.Empty;

        public bool ProtocolRegistered() => false;
    }

    private void AddMerged(string id)
    {
        var task = new JsonObject
        {
            ["id"] = id,
            ["text"] = "do " + id,
            ["kind"] = "task",
            ["state"] = "merged",
            ["history"] = new JsonArray(),
            ["sessions"] = new JsonObject(),
            ["usage"] = new JsonObject(),
            ["created_at"] = "2026-12-14T09:00:00Z",
        };
        Directory.CreateDirectory(Path.GetDirectoryName(_project.Store.TaskPath(id))!);
        _project.Store.SaveTask(task);
    }

    [Fact]
    public async Task State_has_the_attached_folders_with_their_status_only_when_some_are_set()
    {
        var projects = new LocalProjects(() => [_project.Root], TimeProvider.System, NoPanel.Instance);
        Assert.False((await projects.ProjectsAsync(CancellationToken.None))[0].ContainsKey("folders"));

        var design = Path.Combine(_project.Tmp, "design-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(design);
        File.WriteAllText(Path.Combine(design, "a.md"), "a");
        var gone = Path.Combine(_project.Tmp, "gone");
        _project.Store.UpdateConfig(new Dictionary<string, JsonNode?>
        {
            ["folders"] = new JsonArray(
                new JsonObject { ["path"] = design, ["label"] = "UI", ["roles"] = new JsonArray("worker") },
                new JsonObject { ["path"] = gone, ["label"] = "Old", ["roles"] = new JsonArray("reviewer") }),
        }, []);

        var folders = (await projects.ProjectsAsync(CancellationToken.None))[0]["folders"]!.AsArray();
        Assert.Equal([("UI", "ok", 1L), ("Old", "missing", 0L)],
            folders.Select(f => (JsonRead.Str(f!["label"]), JsonRead.Str(f["status"]), (long)f["files"]!)));
        Assert.Equal("read", JsonRead.Str(folders[0]!["access"]));
    }

    [Fact]
    public async Task Store_and_cache_are_kept_between_calls()
    {
        AddMerged("a");
        var projects = new LocalProjects(() => [_project.Root], TimeProvider.System, NoPanel.Instance);
        Assert.True(projects.TryGetStore(Key(_project.Root), out var first));
        await projects.ProjectsAsync(CancellationToken.None);
        await projects.ProjectsAsync(CancellationToken.None);
        Assert.True(projects.TryGetStore(Key(_project.Root), out var second));
        Assert.Same(first, second);
        var info = projects.Cache.LastBuild(Key(_project.Root))!;
        Assert.Equal(0, info.TaskParses);
        Assert.Equal(1, info.RowsReused);
    }

    [Fact]
    public async Task Panel_and_node_share_one_cache()
    {
        AddMerged("a");
        var cache = new StateCache();
        await new LocalProjects(() => [_project.Root], TimeProvider.System, NoPanel.Instance, cache: cache).ProjectsAsync(CancellationToken.None);
        await new LocalProjects(() => [_project.Root], TimeProvider.System, NoPanel.Instance, cache: cache).ProjectsAsync(CancellationToken.None);
        Assert.Equal(1, cache.LastBuild(Key(_project.Root))!.RowsReused);
    }

    [Fact]
    public async Task Removed_project_leaves_the_cache()
    {
        var other = new TempProject();
        try
        {
            var roots = new List<string> { _project.Root, other.Root };
            var projects = new LocalProjects(() => roots, TimeProvider.System, NoPanel.Instance);
            await projects.ProjectsAsync(CancellationToken.None);
            roots.Remove(other.Root);
            await projects.ProjectsAsync(CancellationToken.None);
            Assert.Equal([Key(_project.Root)], projects.Cache.Keys());
        }
        finally
        {
            other.Dispose();
        }
    }

    [Fact]
    public async Task Failed_project_is_read_again_on_the_next_call()
    {
        var projects = new LocalProjects(() => [_project.Root], TimeProvider.System, new FlakyLinks(1));
        var failed = Assert.Single(await projects.ProjectsAsync(CancellationToken.None));
        Assert.Equal("could not read the state: disk gone", (string?)failed["error"]);
        var read = Assert.Single(await projects.ProjectsAsync(CancellationToken.None));
        Assert.False(read.ContainsKey("error"));
        Assert.Equal("repo", (string?)read["repo"]);
    }

    [Fact]
    public async Task Slow_build_writes_a_log_line()
    {
        AddMerged("a");
        var lines = new List<string>();
        var projects = new LocalProjects(() => [_project.Root], TimeProvider.System, NoPanel.Instance, log: lines.Add)
        {
            SlowBuild = TimeSpan.FromHours(1),
        };
        await projects.ProjectsAsync(CancellationToken.None);
        Assert.Empty(lines);
        projects.SlowBuild = TimeSpan.Zero;
        await projects.ProjectsAsync(CancellationToken.None);
        var line = Assert.Single(lines);
        Assert.Matches($"^state {Key(_project.Root)}: [0-9]+ ms, 0 rows rebuilt$", line);
    }

    [Fact]
    public async Task Project_has_its_key_name_root_and_queue_state()
    {
        var task = new JsonObject
        {
            ["id"] = "a",
            ["text"] = "do a",
            ["kind"] = "task",
            ["state"] = "in_progress",
            ["history"] = new JsonArray(),
            ["sessions"] = new JsonObject(),
            ["usage"] = new JsonObject(),
            ["created_at"] = "2026-12-14T09:00:00Z",
        };
        Directory.CreateDirectory(Path.GetDirectoryName(_project.Store.TaskPath("a"))!);
        _project.Store.SaveTask(task);

        var project = Assert.Single(await ProjectsAsync(NoPanel.Instance, _project.Root));

        Assert.Equal(Key(_project.Root), (string?)project["key"]);
        Assert.Equal("repo", (string?)project["name"]);
        Assert.Equal(_project.Root, (string?)project["root"]);
        Assert.Equal("repo", (string?)project["repo"]);
        Assert.True(project.ContainsKey("paused"));
        Assert.Null(project["paused"]);
        Assert.False((bool)project["sessions_loading"]!);
        Assert.Equal("a", (string?)Assert.Single(project["tasks"]!.AsArray())!["id"]);
        Assert.False(project.ContainsKey("error"));
    }

    [Fact]
    public async Task Uninitialized_folder_is_an_entry_with_its_error()
    {
        var folder = Path.Combine(_project.Tmp, "empty");
        Directory.CreateDirectory(folder);

        var project = Assert.Single(await ProjectsAsync(NoPanel.Instance, folder));

        Assert.Equal(
            $$"""{"key":"{{Key(folder)}}","name":"empty","root":{{JsonValue.Create(folder).ToJsonString()}},"error":"project is not initialized or was removed (no .aiflow/config.json)","tasks":[],"events":[]}""",
            project.ToJsonString());
    }

    [Fact]
    public async Task Project_that_cannot_be_read_is_an_entry_with_the_reason()
    {
        var project = Assert.Single(await ProjectsAsync(new BrokenLinks(), _project.Root));

        Assert.Equal(["key", "name", "root", "error", "tasks", "events"], project.Select(p => p.Key));
        Assert.Equal(Key(_project.Root), (string?)project["key"]);
        Assert.Equal("could not read the state: disk gone", (string?)project["error"]);
        Assert.Empty(project["tasks"]!.AsArray());
    }

    [Fact]
    public async Task Same_folder_twice_is_one_project()
    {
        var other = Path.Combine(_project.Tmp, "empty");
        Directory.CreateDirectory(other);

        var projects = await ProjectsAsync(
            NoPanel.Instance, _project.Root, other, _project.Root + Path.DirectorySeparatorChar, _project.Root);

        Assert.Equal([Key(_project.Root), Key(other)], projects.Select(p => (string?)p["key"]));
        Assert.True(new LocalProjects(() => [_project.Root], TimeProvider.System).TryGetStore(Key(_project.Root), out var store));
        Assert.Equal(_project.Root, store.Root);
    }
}
