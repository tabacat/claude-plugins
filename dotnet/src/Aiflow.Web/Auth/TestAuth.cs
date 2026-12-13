using System.Security.Claims;
using System.Text.Json;
using Aiflow.Server.Commands;
using Aiflow.Server.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Aiflow.Server.Auth;

/// <summary>
/// Test sign-in for the end-to-end test: <c>POST /e2e/login</c> signs a user into the normal cookie session
/// without OIDC. It exists only with <c>Aiflow:TestAuth=true</c> in the environment <see cref="EnvironmentName"/>;
/// the flag in any other environment stops the start.
/// </summary>
public static class TestAuth
{
    public const string EnvironmentName = "E2E";
    public const string LoginPath = "/e2e/login";

    private const int MaxBodyBytes = 4 * 1024;

    /// <summary>
    /// True when test sign-in is on. Throws <see cref="InvalidOperationException"/> when the flag is set
    /// outside the <see cref="EnvironmentName"/> environment, so that a production server never runs with it.
    /// </summary>
    public static bool IsEnabled(AiflowOptions options, IHostEnvironment environment)
    {
        if (!options.TestAuth)
        {
            return false;
        }

        if (!environment.IsEnvironment(EnvironmentName))
        {
            throw new InvalidOperationException(
                $"Aiflow:TestAuth is allowed only in the '{EnvironmentName}' environment, not in '{environment.EnvironmentName}'.");
        }

        return true;
    }

    /// <summary>
    /// <c>POST /e2e/login</c> <c>{"user": "&lt;name&gt;", "groups": ["aiflow"]}</c>: a cookie session with the claims
    /// <c>preferred_username</c>, <c>sub</c> and the groups claim; <c>204</c>. The rest is the real path:
    /// the user policy, antiforgery and the <c>login</c> audit entry.
    /// </summary>
    public static IEndpointRouteBuilder MapTestLogin(this IEndpointRouteBuilder app)
    {
        app.MapPost(LoginPath, LoginAsync).AllowAnonymous();
        return app;
    }

    private static async Task<IResult> LoginAsync(HttpContext context, IOptions<OidcOptions> oidc)
    {
        var (root, error) = await BodyReader.ReadObjectAsync(context, MaxBodyBytes);
        if (error is not null)
        {
            return ApiError.Result(error.Status, error.Code, error.Message);
        }

        var user = root.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString()!.Trim() : string.Empty;
        if (user.Length == 0)
        {
            return ApiError.Result(StatusCodes.Status400BadRequest, "bad_request", "user must be a non-empty string.");
        }

        var groupsClaim = string.IsNullOrWhiteSpace(oidc.Value.GroupsClaim) ? "groups" : oidc.Value.GroupsClaim;
        var claims = new List<Claim>
        {
            new(AuthSetup.SubjectClaim, "e2e-" + user),
            new(AuthSetup.UserNameClaim, user),
        };
        if (root.TryGetProperty("groups", out var groups))
        {
            if (groups.ValueKind != JsonValueKind.Array || groups.EnumerateArray().Any(g => g.ValueKind != JsonValueKind.String))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "bad_request", "groups must be an array of strings.");
            }

            claims.AddRange(groups.EnumerateArray().Select(g => new Claim(groupsClaim, g.GetString()!)));
        }

        var identity = new ClaimsIdentity(claims, "e2e", AuthSetup.UserNameClaim, groupsClaim);
        await context.SignInAsync(AuthSetup.CookieScheme, new ClaimsPrincipal(identity));
        return Results.NoContent();
    }
}
