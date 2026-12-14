using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Testing;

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
