using System.Security.Claims;
using Aiflow.Server.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Aiflow.Server.Tests;

/// <summary>
/// Starts the app on a fresh temporary SQLite database, deleted on dispose.
/// OIDC uses a static configuration of a fake provider (no network). Test-only endpoints:
/// <c>/test/signin?user=&amp;groups=a,b</c> signs in through the real cookie scheme;
/// <c>/node/v1/test-probe</c> tells whether the request has an authenticated user.
/// </summary>
public sealed class AiflowFactory : WebApplicationFactory<HubEntry>
{
    public const string Authority = "https://auth.test";
    public const string AuthorizationEndpoint = Authority + "/api/oidc/authorization";

    private readonly IReadOnlyDictionary<string, string> _overrides;

    public AiflowFactory(IReadOnlyDictionary<string, string>? overrides = null)
    {
        _overrides = overrides ?? new Dictionary<string, string>();
        DataDir = Path.Combine(Path.GetTempPath(), "aiflow-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(SecretPath, "test-secret\n");
    }

    public string DataDir { get; }

    public string DbPath => Path.Combine(DataDir, "aiflow.db");

    public string SecretPath => Path.Combine(DataDir, "oidc-secret");

    /// <summary>A client on <c>https://localhost</c> (the cookies are Secure) that does not follow redirects.</summary>
    public HttpClient CreateHttpsClient() =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
        });

    /// <summary>A signed-in client; <paramref name="groups"/> empty means no groups claim.</summary>
    public async Task<HttpClient> SignInAsync(string user, params string[] groups)
    {
        var client = CreateHttpsClient();
        var query = $"/test/signin?user={Uri.EscapeDataString(user)}&groups={Uri.EscapeDataString(string.Join(',', groups))}";
        var response = await client.GetAsync(query);
        response.EnsureSuccessStatusCode();
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // The entry point is in the test assembly (HubEntry): without this the factory guesses a folder next to the
        // solution that does not exist.
        builder.UseContentRoot(AppContext.BaseDirectory);
        builder.UseSetting("Aiflow:DataDir", DataDir);
        builder.UseSetting("Oidc:Authority", Authority);
        builder.UseSetting("Oidc:ClientId", "aiflow");
        builder.UseSetting("Oidc:ClientSecretFile", SecretPath);
        foreach (var (key, value) in _overrides)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<OpenIdConnectOptions>(AuthSetup.OidcScheme, o =>
            {
                var configuration = new OpenIdConnectConfiguration
                {
                    Issuer = Authority,
                    AuthorizationEndpoint = AuthorizationEndpoint,
                    TokenEndpoint = Authority + "/api/oidc/token",
                    UserInfoEndpoint = Authority + "/api/oidc/userinfo",
                };
                o.Configuration = configuration;
                o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            });
            services.AddTransient<IStartupFilter, TestEndpoints>();
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        // Only the pool of this factory's database: ClearAllPools would also reclaim the connections of the
        // factories of tests that run in parallel and fail them with "SQLite Error 5 ... active statements".
        var connectionString = _overrides.TryGetValue("ConnectionStrings:Aiflow", out var configured)
            ? configured
            : $"Data Source={Path.Combine(Path.GetFullPath(DataDir), "aiflow.db")}";
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString))
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        }

        if (Directory.Exists(DataDir))
        {
            Directory.Delete(DataDir, recursive: true);
        }
    }

    private sealed class TestEndpoints : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Map("/test/signin", b => b.Run(async context =>
            {
                var user = context.Request.Query["user"].ToString();
                var claims = new List<Claim>
                {
                    new(AuthSetup.SubjectClaim, "sub-" + user),
                    new(AuthSetup.UserNameClaim, user),
                    new("name", user.ToUpperInvariant()),
                };
                foreach (var group in context.Request.Query["groups"].ToString()
                    .Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    claims.Add(new Claim("groups", group));
                }

                var identity = new ClaimsIdentity(claims, "test", AuthSetup.UserNameClaim, "groups");
                await context.SignInAsync(AuthSetup.CookieScheme, new ClaimsPrincipal(identity));
            }));

            next(app);

            // After the app pipeline (authentication, authorization, endpoints): sees what the app would set.
            app.Map("/node/v1/test-probe", b => b.Run(context =>
                context.Response.WriteAsync(context.User.Identity?.IsAuthenticated == true ? "authenticated" : "anonymous")));
        };
    }
}
