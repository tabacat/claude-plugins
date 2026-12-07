using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Aiflow.Server.Tests;

/// <summary>Starts the app on a fresh temporary SQLite database, deleted on dispose.</summary>
public sealed class AiflowFactory : WebApplicationFactory<Program>
{
    public AiflowFactory()
    {
        DataDir = Path.Combine(Path.GetTempPath(), "aiflow-tests-" + Guid.NewGuid().ToString("N"));
    }

    public string DataDir { get; }

    public string DbPath => Path.Combine(DataDir, "aiflow.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Aiflow:DataDir", DataDir);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(DataDir))
        {
            Directory.Delete(DataDir, recursive: true);
        }
    }
}
