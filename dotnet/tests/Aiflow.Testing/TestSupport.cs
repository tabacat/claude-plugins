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
        PyJson.Write(Path.Combine(Root, ".aiflow", "config.json"),
            new JsonObject { ["watch_integration"] = true, ["plan_check"] = "off", ["base_fix"] = "off" });
        Store = new Store(Root);
    }

    public string Tmp { get; }

    public string Root { get; }

    public Store Store { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Tmp, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>A clock that stands still at the given time; <paramref name="zone"/> is its local zone (default: the machine's).</summary>
public sealed class FixedClock(DateTimeOffset now, TimeZoneInfo? zone = null) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override TimeZoneInfo LocalTimeZone => zone ?? base.LocalTimeZone;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Where the repository and its Python scripts are, found from the test output folder.</summary>
public static class RepoPaths
{
    private static readonly Lazy<string> RootValue = new(() =>
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "plugins", "aiflow", "scripts", "aiflow_store.py")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("the repository with plugins/aiflow/scripts is not above " + AppContext.BaseDirectory);
    });

    public static string Root => RootValue.Value;

    public static string Scripts => Path.Combine(Root, "plugins", "aiflow", "scripts");

    /// <summary>The shared test fixtures (<c>dotnet/tests/fixtures</c>), used by the .NET tests and the Python generators.</summary>
    public static string Fixtures => Path.Combine(Root, "dotnet", "tests", "fixtures");
}
