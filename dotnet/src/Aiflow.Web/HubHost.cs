using Aiflow.Server.Api;
using Aiflow.Server.Audit;
using Aiflow.Server.Auth;
using Aiflow.Server.Commands;
using Aiflow.Server.Data;
using Aiflow.Server.Nodes;
using Aiflow.Server.Options;
using Aiflow.Server.Panel;
using Aiflow.Server.State;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aiflow.Server;

/// <summary>The hub: <c>aiflow up --foreground --hub</c> (and the Docker image) runs it.</summary>
public static class HubHost
{
    /// <summary>Builds and runs the hub until it stops. <paramref name="args"/> go to the ASP.NET Core host.</summary>
    public static void Run(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        var aiflow = builder.Configuration.GetSection(AiflowOptions.SectionName).Get<AiflowOptions>() ?? new AiflowOptions();
        AiflowOptions.ValidatePublicOrigin(aiflow.PublicOrigin);
        AiflowOptions.ValidateLang(aiflow.Lang);
        var proxies = ProxyList.Parse(aiflow.KnownProxies);

        var testAuth = TestAuth.IsEnabled(aiflow, builder.Environment);
        var oidc = builder.Configuration.GetSection(OidcOptions.SectionName).Get<OidcOptions>() ?? new OidcOptions();
        // Test sign-in replaces OIDC: its settings are neither required nor read.
        var oidcClientSecret = testAuth ? null : oidc.ValidateAndReadSecret();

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
        builder.Services.AddSingleton(PanelAssets.Load(AiflowOptions.EffectiveLang(aiflow.Lang)));
        builder.Services.AddScoped<AuditLog>();
        builder.Services.AddAiflowAuth(oidc, oidcClientSecret);
        builder.Services.AddNodeAuth();

        var app = builder.Build();

        if (testAuth)
        {
            app.Logger.LogWarning(
                "TEST SIGN-IN IS ON (Aiflow:TestAuth in the {Environment} environment): anyone can sign in at {Path} without OIDC. "
                + "Never use this outside the end-to-end test.",
                app.Environment.EnvironmentName,
                TestAuth.LoginPath);
        }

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

        // Security headers before everything else, so that errors, 426 and challenges carry them too.
        app.UseSecurityHeaders();
        // Forwarded headers: the Secure cookies and the audit IP rely on the scheme and address from nginx.
        app.UseForwardedHeaders();
        // /node/v1/* without a supported X-Aiflow-Protocol header: 426 before authentication.
        app.UseNodeProtocolVersion();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        app.MapHealthChecks("/healthz");
        app.MapNodeEndpoints().MapStateEndpoints().MapCommandEndpoints();

        // User API: cookie session of an allowed user; antiforgery on every state-changing request.
        var api = app.MapGroup("/api")
            .RequireAuthorization(AuthSetup.UserPolicy)
            .AddEndpointFilter<AntiforgeryFilter>();
        api.MapSessionEndpoints();
        api.MapAuditEndpoints();
        api.MapRemoteEndpoints();
        api.MapNodeAdminEndpoints();
        api.Map("/{**path}", () => ApiError.Result(StatusCodes.Status404NotFound, "not_found", "Unknown API path."));

        app.MapPanel();
        if (testAuth)
        {
            app.MapTestLogin();
        }

        app.Run();
    }
}
