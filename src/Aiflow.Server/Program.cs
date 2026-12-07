using Aiflow.Server.Data;
using Aiflow.Server.Options;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var aiflow = builder.Configuration.GetSection(AiflowOptions.SectionName).Get<AiflowOptions>() ?? new AiflowOptions();
AiflowOptions.ValidatePublicOrigin(aiflow.PublicOrigin);
var proxies = ProxyList.Parse(aiflow.KnownProxies);

var dataDir = Path.GetFullPath(
    string.IsNullOrWhiteSpace(aiflow.DataDir) ? Path.Combine(builder.Environment.ContentRootPath, "data") : aiflow.DataDir);
var connectionString = builder.Configuration.GetConnectionString("Aiflow")
    ?? $"Data Source={Path.Combine(dataDir, "aiflow.db")}";

builder.Services.Configure<AiflowOptions>(builder.Configuration.GetSection(AiflowOptions.SectionName));
builder.Services.Configure<OidcOptions>(builder.Configuration.GetSection(OidcOptions.SectionName));

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var address in proxies.Addresses)
    {
        o.KnownProxies.Add(address);
    }

    foreach (var network in proxies.Networks)
    {
        o.KnownIPNetworks.Add(network);
    }
});

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")))
    .SetApplicationName("aiflow-server");

builder.Services.AddDbContext<AiflowDbContext>(o => o.UseSqlite(connectionString));
builder.Services.AddHealthChecks().AddDbContextCheck<AiflowDbContext>();

var app = builder.Build();

// Create the database folder and apply migrations before the service starts; a failure stops the process.
var dbPath = new SqliteConnectionStringBuilder(connectionString).DataSource;
if (!string.IsNullOrEmpty(dbPath) && dbPath != ":memory:")
{
    var dbFolder = Path.GetDirectoryName(Path.GetFullPath(dbPath));
    if (!string.IsNullOrEmpty(dbFolder))
    {
        Directory.CreateDirectory(dbFolder);
    }
}

Directory.CreateDirectory(Path.Combine(dataDir, "keys"));

using (var scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<AiflowDbContext>().Database.Migrate();
}

app.UseForwardedHeaders();
app.MapHealthChecks("/healthz");

app.Run();

public partial class Program;
