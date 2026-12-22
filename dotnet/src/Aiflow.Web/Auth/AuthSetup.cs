using Aiflow.Server.Audit;
using Aiflow.Server.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Aiflow.Server.Auth;

/// <summary>
/// User sign-in: OIDC (code + PKCE) into a cookie session, policy <see cref="UserPolicy"/> and antiforgery.
/// There is no default authenticate scheme: only endpoints with the user policy read the cookie,
/// so <c>/node/v1/*</c> never sees a user.
/// </summary>
public static class AuthSetup
{
    public const string CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    public const string OidcScheme = "oidc";
    public const string UserPolicy = "user";
    public const string SessionCookie = "__Host-aiflow";
    public const string AntiforgeryCookie = "__Host-aiflow-af";
    public const string AntiforgeryHeader = "X-Aiflow-Token";
    public const string UserNameClaim = "preferred_username";
    public const string SubjectClaim = "sub";

    /// <summary>How long a session lasts from the sign-in.</summary>
    public static readonly TimeSpan SessionTime = TimeSpan.FromDays(30);

    /// <summary>
    /// Registers the cookie session, the policy and antiforgery. <paramref name="clientSecret"/> <c>null</c> means
    /// test sign-in (<see cref="TestAuth"/>): no OIDC scheme, and a page without a session answers <c>401</c>.
    /// </summary>
    public static IServiceCollection AddAiflowAuth(this IServiceCollection services, OidcOptions oidc, string? clientSecret)
    {
        var testAuth = clientSecret is null;
        var authentication = services.AddAuthentication()
            .AddCookie(CookieScheme, o =>
            {
                o.Cookie.Name = SessionCookie;
                o.Cookie.HttpOnly = true;
                o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.Path = "/";
                // a fixed end, not moved by activity: the groups are read again at the next sign-in
                o.ExpireTimeSpan = SessionTime;
                o.SlidingExpiration = false;
                o.Events.OnSigningIn = context =>
                {
                    context.Properties.IsPersistent = true;
                    return Task.CompletedTask;
                };
                o.Events.OnRedirectToLogin = context => OnChallenge(context, testAuth);
                o.Events.OnRedirectToAccessDenied = OnForbidden;
                o.Events.OnSignedIn = OnSignedIn;
            });

        if (!testAuth)
        {
            authentication.AddOpenIdConnect(OidcScheme, o =>
            {
                o.Authority = oidc.Authority;
                o.ClientId = oidc.ClientId;
                o.ClientSecret = clientSecret;
                o.ResponseType = OpenIdConnectResponseType.Code;
                o.UsePkce = true;
                o.SaveTokens = false;
                o.GetClaimsFromUserInfoEndpoint = true;
                o.MapInboundClaims = false;
                o.CallbackPath = "/signin-oidc";
                o.SignInScheme = CookieScheme;
                o.Scope.Clear();
                o.Scope.Add("openid");
                o.Scope.Add("profile");
                o.Scope.Add("email");
                o.Scope.Add("groups");
                o.TokenValidationParameters.NameClaimType = UserNameClaim;
                o.TokenValidationParameters.RoleClaimType = oidc.GroupsClaim;
                o.ClaimActions.MapUniqueJsonKey(UserNameClaim, UserNameClaim);
                // A JSON array becomes one claim per group.
                o.ClaimActions.MapJsonKey(oidc.GroupsClaim, oidc.GroupsClaim);
            });
        }

        services.AddSingleton<IAuthorizationHandler, AllowedGroupHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(UserPolicy, p => p
                .AddAuthenticationSchemes(CookieScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new AllowedGroupRequirement()));

        services.AddAntiforgery(o =>
        {
            o.HeaderName = AntiforgeryHeader;
            o.Cookie.Name = AntiforgeryCookie;
            o.Cookie.HttpOnly = true;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.Path = "/";
        });

        return services;
    }

    private static bool IsApi(HttpContext context) => context.Request.Path.StartsWithSegments("/api");

    /// <summary>No session: the API answers 401, a page goes to the identity provider (with test sign-in: 401 too).</summary>
    private static Task OnChallenge(RedirectContext<CookieAuthenticationOptions> context, bool testAuth)
    {
        if (testAuth || IsApi(context.HttpContext))
        {
            return ApiError.WriteAsync(context.HttpContext, StatusCodes.Status401Unauthorized, "unauthorized", "Sign-in required.");
        }

        return context.HttpContext.ChallengeAsync(OidcScheme, context.Properties);
    }

    /// <summary>Signed in, but not in an allowed group: 403 without a redirect.</summary>
    private static Task OnForbidden(RedirectContext<CookieAuthenticationOptions> context)
    {
        if (IsApi(context.HttpContext))
        {
            return ApiError.WriteAsync(context.HttpContext, StatusCodes.Status403Forbidden, "forbidden", "The user is not in an allowed group.");
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync("403 Forbidden: the user is not in an allowed group.");
    }

    /// <summary>Runs on each sign-in: audit <c>login</c>, also for users without a group.</summary>
    private static Task OnSignedIn(CookieSignedInContext context)
    {
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptionsMonitor<OidcOptions>>().CurrentValue;
        var audit = context.HttpContext.RequestServices.GetRequiredService<AuditLog>();
        var allowed = AllowedGroupRequirement.IsAllowed(context.Principal!, options);
        return audit.WriteAsync(context.HttpContext, context.Principal!, "login", new { allowed });
    }
}
