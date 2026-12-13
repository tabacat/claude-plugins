using System.Security.Claims;
using Aiflow.Server.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Aiflow.Server.Auth;

/// <summary>The user has at least one group from <see cref="OidcOptions.AllowedGroups"/>.</summary>
public sealed class AllowedGroupRequirement : IAuthorizationRequirement
{
    public static bool IsAllowed(ClaimsPrincipal user, OidcOptions options)
    {
        var allowed = options.ParseAllowedGroups();
        return user.FindAll(options.GroupsClaim).Any(c => allowed.Contains(c.Value));
    }
}

/// <summary>Reads the options on every request, so a change of <c>AllowedGroups</c> applies at once.</summary>
public sealed class AllowedGroupHandler(IOptionsMonitor<OidcOptions> options) : AuthorizationHandler<AllowedGroupRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AllowedGroupRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated == true
            && AllowedGroupRequirement.IsAllowed(context.User, options.CurrentValue))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
