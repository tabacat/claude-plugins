using Aiflow.Server.Api;
using Aiflow.Server.Commands;
using Aiflow.Server.State;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Aiflow.Server.Nodes;

public static class NodeServices
{
    /// <summary>
    /// Registers node authentication: challenge store, registry, the <c>NodeBearer</c> scheme (not the default
    /// one) with the <c>Node</c> policy, rate limits, snapshots, commands and the cleanup service.
    /// </summary>
    public static IServiceCollection AddNodeAuth(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ChallengeStore>();
        services.AddSingleton<NodeRateLimits>();
        services.AddScoped<NodeRegistry>();
        services.TryAddSingleton(new CommandTimings());
        services.AddSingleton<CommandSignals>();
        services.AddScoped<CommandStore>();
        services.AddScoped<SnapshotStore>();
        services.AddScoped<RemoteEndpoints.Issuer>();
        services.AddSingleton<NodeCleanupService>();
        services.AddHostedService(sp => sp.GetRequiredService<NodeCleanupService>());

        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, NodeBearerHandler>(NodeBearerHandler.SchemeName, null);
        services.AddAuthorizationBuilder()
            .AddPolicy(NodeBearerHandler.PolicyName, policy => policy
                .AddAuthenticationSchemes(NodeBearerHandler.SchemeName)
                .RequireAuthenticatedUser()
                .RequireClaim(NodeBearerHandler.NodeIdClaim));

        services.AddRateLimiter(NodeRateLimits.Configure);
        return services;
    }
}
