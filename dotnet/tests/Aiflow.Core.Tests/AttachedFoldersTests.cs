using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>The attached folders of a project: what a role gets, the status from disk, the times of the plan.</summary>
public sealed class AttachedFoldersTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("aiflow-folders-").FullName;

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    private string Dir(string name)
    {
        var path = Path.Combine(_tmp, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static JsonObject Folder(string path, string label, string access, params string[] roles) => new()
    {
        ["path"] = path,
        ["label"] = label,
        ["access"] = access,
        ["roles"] = new JsonArray([.. roles.Select(r => (JsonNode?)r)]),
    };

    [Fact]
    public void A_role_gets_its_folders_on_disk_and_the_missing_ones_apart()
    {
        var design = Dir("design");
        var gone = Path.Combine(_tmp, "gone");
        var cfg = new JsonObject
        {
            ["folders"] = new JsonArray(
                Folder(design, "UI", "write", "worker"),
                Folder(gone, "Old", "read", "worker", "planner"),
                Folder(Dir("specs"), "Specs", "read", "planner")),
        };
        cfg["folders"]![0]!["description"] = "the mockups";

        var worker = AttachedFolders.ForRole(cfg, "worker");
        Assert.Equal([design], worker.Dirs);
        Assert.Equal(["Old"], worker.Missing.Select(f => f.Label));
        Assert.Equal(
            $"\n\nFolders attached to the project, outside the working copy — read them when relevant:\n- UI — {design} (read and write): the mockups",
            worker.Block);
        Assert.Equal([design], AttachedFolders.WriteRoots(cfg, "worker"));
        Assert.Empty(AttachedFolders.WriteRoots(cfg, "planner"));

        var none = AttachedFolders.ForRole(cfg, "reviewer");
        Assert.Equal((string.Empty, 0, 0), (none.Block, none.Dirs.Count, none.Missing.Count));
        Assert.Equal(string.Empty, AttachedFolders.ForRole([], "worker").Block);
    }

    [Fact]
    public void A_folder_is_found_by_its_path_only()
    {
        var design = Dir("design");
        var cfg = new JsonObject { ["folders"] = new JsonArray(Folder(design, "UI", "read", "worker")) };

        Assert.Equal("UI", AttachedFolders.Find(cfg, design + Path.DirectorySeparatorChar)?.Label);
        Assert.Null(AttachedFolders.Find(cfg, "design"));
        Assert.Null(AttachedFolders.Find(cfg, string.Empty));
        Assert.Null(AttachedFolders.Find(cfg, Path.Combine(design, "sub")));
    }

    [Fact]
    public void State_counts_the_files_without_git_and_tells_a_missing_folder()
    {
        var design = Dir("design");
        File.WriteAllText(Path.Combine(design, "a.md"), "a");
        Directory.CreateDirectory(Path.Combine(design, "sub"));
        File.WriteAllText(Path.Combine(design, "sub", "b.md"), "b");
        Directory.CreateDirectory(Path.Combine(design, ".git"));
        File.WriteAllText(Path.Combine(design, ".git", "HEAD"), "x");
        var gone = Path.Combine(_tmp, "gone");
        var cfg = new JsonObject
        {
            ["folders"] = new JsonArray(Folder(design, "UI", "read", "worker"), Folder(gone, "Old", "read", "worker")),
        };

        var entries = AttachedFolders.StateEntries(cfg)!;
        var ok = entries[0]!.AsObject();
        Assert.Equal(("ok", 2L, false), (JsonRead.Str(ok["status"]), (long)ok["files"]!, (bool)ok["files_capped"]!));
        Assert.True(DateTimeOffset.TryParse(JsonRead.Str(ok["modified"]), out _));
        Assert.Equal(design, JsonRead.Str(ok["path"]));
        var missing = entries[1]!.AsObject();
        Assert.Equal(("missing", 0L), (JsonRead.Str(missing["status"]), (long)missing["files"]!));
        Assert.Null(missing["modified"]);

        Assert.Null(AttachedFolders.StateEntries([]));
    }

    [Fact]
    public void The_count_stops_at_the_cap()
    {
        var big = Dir("big");
        for (var i = 0; i <= AttachedFolders.FileCap; i++)
        {
            File.Create(Path.Combine(big, $"{i}.txt")).Dispose();
        }

        var status = AttachedFolders.Scan(big);
        Assert.Equal((AttachedFolders.FileCap, true), (status.Files, status.Capped));
    }

    [Fact]
    public void A_folder_changed_after_the_plan_is_marked()
    {
        var design = Dir("design");
        var cfg = new JsonObject { ["folders"] = new JsonArray(Folder(design, "UI", "read", "reviewer")) };
        var times = AttachedFolders.Times(cfg);
        Assert.Equal([AttachedFolders.Norm(design)], times.Select(kv => kv.Key));

        var task = new JsonObject { [TaskKeys.FolderTimes] = times };
        Assert.DoesNotContain("changed after the plan", AttachedFolders.ForRole(cfg, "reviewer", AttachedFolders.TimesOf(task)).Block,
            StringComparison.Ordinal);

        task[TaskKeys.FolderTimes] = new JsonObject { [AttachedFolders.Norm(design)] = "2000-01-01T00:00:00+00:00" };
        Assert.EndsWith("(read-only) — changed after the plan", AttachedFolders.ForRole(cfg, "reviewer", AttachedFolders.TimesOf(task)).Block,
            StringComparison.Ordinal);

        // no recorded time: not marked
        Assert.DoesNotContain("changed", AttachedFolders.ForRole(cfg, "reviewer", AttachedFolders.TimesOf([])).Block, StringComparison.Ordinal);
    }
}
