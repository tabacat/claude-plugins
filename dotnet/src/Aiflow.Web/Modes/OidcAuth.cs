using System.Reflection;
using System.Text.Json;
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
using Microsoft.Extensions.Options;

namespace Aiflow.Server.Modes;

/// <summary>
/// The hub: OIDC sign-in into a cookie session with antiforgery, the node protocol, the database, the audit and the
/// health check. The projects come from <see cref="NodeProjects"/>, the actions go to <see cref="NodeCommands"/>.
/// </summary>
public sealed class OidcAuth : AuthMode
{
    /// <summary>A <c>POST /api/action</c> body is capped at 64 KB.</summary>
    public const int MaxActionBytes = 64 * 1024;

    private static readonly string Version =
        typeof(OidcAuth).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "0.0.0";

    private readonly AiflowOptions _aiflow;
    private readonly OidcOptions _oidc;
    private readonly string? _clientSecret;
    private readonly bool _testAuth;
    private readonly string _dataDir;
    private readonly string _connectionString;
    private readonly ProxyList _proxies;

    private OidcAuth(
        AiflowOptions aiflow, OidcOptions oidc, string? clientSecret, bool testAuth, string dataDir, string connectionString,
        ProxyList proxies)
    {
        _aiflow = aiflow;
        _oidc = oidc;
        _clientSecret = clientSecret;
        _testAuth = testAuth;
        _dataDir = dataDir;
        _connectionString = connectionString;
        _proxies = proxies;
    }

    public override string StateVersion => Version;

    /// <summary>Reads and checks the settings of the hub; a bad setting stops the start.</summary>
    public static OidcAuth FromConfiguration(WebApplicationBuilder builder)
    {
        var aiflow = builder.Configuration.GetSection(AiflowOptions.SectionName).Get<AiflowOptions>() ?? new AiflowOptions();
        AiflowOptions.ValidatePublicOrigin(aiflow.PublicOrigin);
        AiflowOptions.ValidateLang(aiflow.Lang);
        var proxies = ProxyList.Parse(aiflow.KnownProxies);

        var testAuth = TestAuth.IsEnabled(aiflow, builder.Environment);
        var oidc = builder.Configuration.GetSection(OidcOptions.SectionName).Get<OidcOptions>() ?? new OidcOptions();
        // Test sign-in replaces OIDC: its settings are neither required nor read.
        var clientSecret = testAuth ? null : oidc.ValidateAndReadSecret();

        var dataDir = Path.GetFullPath(
            string.IsNullOrWhiteSpace(aiflow.DataDir) ? Path.Combine(builder.Environment.ContentRootPath, "data") : aiflow.DataDir);
        var connectionString = builder.Configuration.GetConnectionString("Aiflow")
            ?? $"Data Source={Path.Combine(dataDir, "aiflow.db")}";
        return new OidcAuth(aiflow, oidc, clientSecret, testAuth, dataDir, connectionString, proxies);
    }

    public override string StateLang(IServiceProvider services) =>
        AiflowOptions.EffectiveLang(services.GetRequiredService<IOptions<AiflowOptions>>().Value.Lang);

    public override string StateNow(DateTimeOffset now) => NodeProtocol.FormatTime(now);

    public override void AddServices(WebApplicationBuilder builder)
    {
        builder.Services.Configure<AiflowOptions>(builder.Configuration.GetSection(AiflowOptions.SectionName));
        builder.Services.Configure<OidcOptions>(builder.Configuration.GetSection(OidcOptions.SectionName));

        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            foreach (var address in _proxies.Addresses)
            {
                o.KnownProxies.Add(address);
            }

            foreach (var network in _proxies.Networks)
            {
                o.KnownIPNetworks.Add(network);
            }
        });

        builder.Services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(_dataDir, "keys")))
            .SetApplicationName("aiflow-server");

        builder.Services.AddDbContext<AiflowDbContext>(o => o.UseSqlite(_connectionString));
        builder.Services.AddHealthChecks().AddDbContextCheck<AiflowDbContext>();
        builder.Services.AddSingleton(PanelAssets.Load(AiflowOptions.EffectiveLang(_aiflow.Lang)));
        builder.Services.AddScoped<AuditLog>();
        builder.Services.AddAiflowAuth(_oidc, _clientSecret);
        // The node protocol, and the hub's project source and action target (NodeProjects, NodeCommands).
        builder.Services.AddNodeAuth();
    }

    public override void UseMiddleware(WebApplication app)
    {
        if (_testAuth)
        {
            app.Logger.LogWarning(
                "TEST SIGN-IN IS ON (Aiflow:TestAuth in the {Environment} environment): anyone can sign in at {Path} without OIDC. "
                + "Never use this outside the end-to-end test.",
                app.Environment.EnvironmentName,
                TestAuth.LoginPath);
        }

        // Create the database folder and apply migrations before the service starts; a failure stops the process.
        var dbPath = new SqliteConnectionStringBuilder(_connectionString).DataSource;
        if (!string.IsNullOrEmpty(dbPath) && dbPath != ":memory:")
        {
            var dbFolder = Path.GetDirectoryName(Path.GetFullPath(dbPath));
            if (!string.IsNullOrEmpty(dbFolder))
            {
                Directory.CreateDirectory(dbFolder);
            }
        }

        Directory.CreateDirectory(Path.Combine(_dataDir, "keys"));

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<AiflowDbContext>().Database.Migrate();
        }

        // Forwarded headers: the Secure cookies and the audit IP rely on the scheme and address from nginx.
        app.UseForwardedHeaders();
        // /node/v1/* without a supported X-Aiflow-Protocol header: 426 before authentication.
        app.UseNodeProtocolVersion();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
    }

    /// <summary>User API: cookie session of an allowed user; antiforgery on every state-changing request.</summary>
    public override void ConfigureApi(RouteGroupBuilder api) =>
        api.RequireAuthorization(AuthSetup.UserPolicy).AddEndpointFilter<AntiforgeryFilter>();

    public override void MapRoutes(WebApplication app, RouteGroupBuilder api)
    {
        app.MapHealthChecks("/healthz");
        app.MapNodeEndpoints().MapStateEndpoints().MapCommandEndpoints();

        api.MapSessionEndpoints();
        api.MapAuditEndpoints();
        api.MapHubEndpoints();
        api.MapNodeAdminEndpoints();
        api.Map("/{**path}", () => ApiError.Result(StatusCodes.Status404NotFound, "not_found", "Unknown API path."));

        app.MapPanel();
        if (_testAuth)
        {
            app.MapTestLogin();
        }
    }

    /// <summary>A JSON object of at most <see cref="MaxActionBytes"/>; otherwise 413 <c>too_large</c> or 400.</summary>
    public override async Task<(JsonElement Body, IResult? Error)> ReadActionAsync(HttpContext context)
    {
        var (root, error) = await BodyReader.ReadObjectAsync(context, MaxActionBytes);
        return error is null ? (root, null) : (default, ApiError.Result(error.Status, error.Code, error.Message));
    }
}
