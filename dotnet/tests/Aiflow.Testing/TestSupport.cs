using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Testing;

/// <summary>A temporary project as <c>ProjectCase</c> of the Python tests: <c>repo/.aiflow/config.json</c>.</summary>
public sealed class TempProject : IDisposable
{
    public TempProject()
    {
        Tmp = Path.Combine(Path.GetTempPath(), "aiflow-core-" + Guid.NewGuid().ToString("N"));
        Root = Path.Combine(Tmp, "repo");
        Directory.CreateDirectory(Path.Combine(Root, ".aiflow"));
        AiflowJson.Write(Path.Combine(Root, ".aiflow", "config.json"),
            new JsonObject { ["watch_integration"] = true, ["plan_check"] = "off", ["base_fix"] = "off" });
        Home = Path.Combine(Tmp, "home");
        Store = new Store(Root, home: Home);
    }

    public string Tmp { get; }

    /// <summary>The aiflow home of the store: its <c>config.json</c> is the service file of the defaults, empty by default.</summary>
    public string Home { get; }

    public string Root { get; }

    public Store Store { get; }

    public void Dispose() => TempDirs.Delete(Tmp);
}

/// <summary>Removal of a temporary folder that tests filled with git objects (read-only) and junctions.</summary>
public static class TempDirs
{
    /// <summary>
    /// Removes <paramref name="path"/>: a read-only file loses the attribute first, a link or junction goes as itself
    /// without what it points to. What cannot be removed stays: a temporary folder is not worth a failed test.
    /// </summary>
    public static void Delete(string path)
    {
        try
        {
            Remove(new DirectoryInfo(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Remove(DirectoryInfo dir)
    {
        if (!dir.Exists)
        {
            return;
        }

        if (dir.LinkTarget is null && !dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (var entry in dir.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo sub)
                {
                    Remove(sub);
                }
                else
                {
                    entry.Attributes = FileAttributes.Normal;
                    entry.Delete();
                }
            }
        }

        dir.Attributes = FileAttributes.Directory;
        dir.Delete();
    }
}

/// <summary>A clock that stands still at the given time; <paramref name="zone"/> is its local zone (default: the machine's).</summary>
public sealed class FixedClock(DateTimeOffset now, TimeZoneInfo? zone = null) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override TimeZoneInfo LocalTimeZone => zone ?? base.LocalTimeZone;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Where the repository is, found from the test output folder.</summary>
public static class RepoPaths
{
    private static readonly Lazy<string> RootValue = new(() =>
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "dotnet", "Aiflow.slnx"))
                && Directory.Exists(Path.Combine(dir.FullName, "plugins", "aiflow")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("the repository with dotnet/Aiflow.slnx is not above " + AppContext.BaseDirectory);
    });

    public static string Root => RootValue.Value;

    public static string Plugin => Path.Combine(Root, "plugins", "aiflow");
}
