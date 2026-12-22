using System.Text.Json;
using Aiflow.Server.Options;
using Microsoft.Extensions.Options;

namespace Aiflow.Server.Nodes;

/// <summary><c>/node/v1</c>: challenge, enroll and token (anonymous) and the bearer-protected rest.</summary>
public static class NodeEndpoints
{
    public static RouteGroupBuilder MapNodeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(NodeProtocol.PathPrefix).RequireAuthorization(NodeBearerHandler.PolicyName);

        group.MapPost("/challenge", ChallengeAsync).AllowAnonymous().RequireRateLimiting(NodeRateLimits.ChallengePolicy);
        group.MapPost("/enroll", EnrollAsync).AllowAnonymous().RequireRateLimiting(NodeRateLimits.EnrollPolicy);
        group.MapPost("/token", TokenAsync).AllowAnonymous().RequireRateLimiting(NodeRateLimits.TokenPolicy);

        // Lets a node check its token: 204 with a valid one, 401 otherwise.
        group.MapGet("/ping", () => Results.NoContent());

        return group;
    }

    private static async Task<IResult> ChallengeAsync(
        HttpContext context, ChallengeStore challenges, NodeRateLimits limits, NodeRegistry registry,
        IOptions<AiflowOptions> options)
    {
        if (NotConfigured(options) is { } notConfigured)
        {
            return notConfigured;
        }

        var (request, error) = await ReadAsync<NodeDtos.ChallengeRequest>(context);
        if (request is null || request.Validate() is not null)
        {
            return BadRequest(error ?? request?.Validate());
        }

        var nodeId = request.NodeId!;
        if (!limits.TryAcquire(NodeRateLimits.ChallengePolicy, nodeId, NodeRateLimits.ClientIp(context), out var retryAfter))
        {
            return await RateLimitedAsync(context, limits, registry, NodeRateLimits.ChallengePolicy, nodeId, retryAfter);
        }

        if (challenges.Issue(nodeId) is not { } issued)
        {
            // The store is full: nodes retry later, like after any rate limit.
            return NodeRateLimits.Rejected(ChallengeStore.Lifetime, context);
        }

        return Results.Json(
            new NodeDtos.ChallengeResponse(issued.Challenge, NodeProtocol.FormatTime(issued.ExpiresAt)), NodeProtocol.Json);
    }

    private static async Task<IResult> EnrollAsync(
        HttpContext context, ChallengeStore challenges, NodeRateLimits limits, NodeRegistry registry,
        IOptions<AiflowOptions> options)
    {
        if (NotConfigured(options) is { } notConfigured)
        {
            return notConfigured;
        }

        var (request, error) = await ReadAsync<NodeDtos.EnrollRequest>(context);
        if (request is null || request.Validate() is not null)
        {
            return BadRequest(error ?? request?.Validate());
        }

        if (!NodeKey.TryParsePublicKey(request.PublicKey, out var key, out var nodeId))
        {
            return NodeProtocol.Error(
                StatusCodes.Status400BadRequest, "invalid_public_key", "public_key must be a P-256 SPKI PEM (PUBLIC KEY).");
        }

        using (key)
        {
            var ip = NodeRateLimits.ClientIp(context);
            if (!limits.TryAcquire(NodeRateLimits.EnrollPolicy, nodeId, ip, out var retryAfter))
            {
                return await RateLimitedAsync(context, limits, registry, NodeRateLimits.EnrollPolicy, nodeId, retryAfter);
            }

            if (!challenges.TryConsume(request.Challenge!, nodeId))
            {
                return await AuthFailedAsync(registry, nodeId, ip, "invalid_challenge", "The challenge is unknown, used, expired or issued for another node.");
            }

            if (!NodeKey.Verify(key, request.Signature!, NodeKey.PurposeEnroll, Origin(options), nodeId, request.Challenge!))
            {
                return await AuthFailedAsync(registry, nodeId, ip, "invalid_signature", "The signature does not verify.");
            }

            var outcome = await registry.EnrollAsync(
                nodeId, request.PublicKey!, NodeDtos.NormalizeName(request.Name)!, request.PluginVersion!, ip, context.RequestAborted);
            return outcome switch
            {
                EnrollOutcome.Created or EnrollOutcome.AlreadyPending => Results.Json(
                    new NodeDtos.EnrollResponse(nodeId, NodeRegistry.Pending), NodeProtocol.Json, statusCode: StatusCodes.Status202Accepted),
                EnrollOutcome.Approved => NodeProtocol.Status(StatusCodes.Status409Conflict, NodeRegistry.Approved),
                EnrollOutcome.Revoked => NodeProtocol.Status(StatusCodes.Status403Forbidden, NodeRegistry.Revoked),
                _ => NodeProtocol.Error(
                    StatusCodes.Status429TooManyRequests, "too_many_pending", "Too many enrollment requests wait for approval."),
            };
        }
    }

    private static async Task<IResult> TokenAsync(
        HttpContext context, ChallengeStore challenges, NodeRateLimits limits, NodeRegistry registry,
        IOptions<AiflowOptions> options)
    {
        if (NotConfigured(options) is { } notConfigured)
        {
            return notConfigured;
        }

        var (request, error) = await ReadAsync<NodeDtos.TokenRequest>(context);
        if (request is null || request.Validate() is not null)
        {
            return BadRequest(error ?? request?.Validate());
        }

        var nodeId = request.NodeId!;
        var ip = NodeRateLimits.ClientIp(context);
        if (!limits.TryAcquire(NodeRateLimits.TokenPolicy, nodeId, ip, out var retryAfter))
        {
            return await RateLimitedAsync(context, limits, registry, NodeRateLimits.TokenPolicy, nodeId, retryAfter);
        }

        // The challenge is burnt before anything else, so a failed attempt cannot reuse it.
        var challengeValid = challenges.TryConsume(request.Challenge!, nodeId);
        var node = await registry.FindLiveAsync(nodeId, context.RequestAborted);
        if (node is null)
        {
            return await AuthFailedAsync(
                registry, nodeId, ip, "unknown_node", "The node is not enrolled.", StatusCodes.Status401Unauthorized);
        }

        if (!challengeValid)
        {
            return await AuthFailedAsync(registry, nodeId, ip, "invalid_challenge", "The challenge is unknown, used, expired or issued for another node.");
        }

        if (!NodeKey.TryParsePublicKey(node.PublicKey, out var key, out _))
        {
            return await AuthFailedAsync(registry, nodeId, ip, "invalid_signature", "The stored key of the node is unusable.");
        }

        using (key)
        {
            if (!NodeKey.Verify(key, request.Signature!, NodeKey.PurposeToken, Origin(options), nodeId, request.Challenge!))
            {
                return await AuthFailedAsync(registry, nodeId, ip, "invalid_signature", "The signature does not verify.");
            }
        }

        if (node.Status != NodeRegistry.Approved)
        {
            return NodeProtocol.Status(StatusCodes.Status403Forbidden, node.Status);
        }

        var (token, expiresAt) = await registry.IssueTokenAsync(nodeId, context.RequestAborted);
        return Results.Json(new NodeDtos.TokenResponse(token, NodeProtocol.FormatTime(expiresAt)), NodeProtocol.Json);
    }

    private static string Origin(IOptions<AiflowOptions> options) => options.Value.PublicOrigin!;

    private static IResult? NotConfigured(IOptions<AiflowOptions> options) =>
        string.IsNullOrWhiteSpace(options.Value.PublicOrigin)
            ? NodeProtocol.Error(StatusCodes.Status503ServiceUnavailable, "not_configured", "Aiflow:PublicOrigin is not set on the server.")
            : null;

    private static IResult BadRequest(string? message) =>
        NodeProtocol.Error(StatusCodes.Status400BadRequest, "bad_request", message ?? "The request body is invalid.");

    private static async Task<IResult> AuthFailedAsync(
        NodeRegistry registry, string nodeId, string ip, string error, string message, int status = StatusCodes.Status400BadRequest)
    {
        await registry.AuditAsync("node.auth_failed", "node:" + nodeId, ip, new { error });
        return NodeProtocol.Error(status, error, message);
    }

    private static async Task<IResult> RateLimitedAsync(
        HttpContext context, NodeRateLimits limits, NodeRegistry registry, string policy, string nodeId, TimeSpan retryAfter)
    {
        var ip = NodeRateLimits.ClientIp(context);
        if (limits.ShouldAudit(NodeRateLimits.NodeKeyOf(policy, nodeId, ip)))
        {
            await registry.AuditAsync("node.rate_limited", "node:" + nodeId, ip, new { limit = policy, per = "node" });
        }

        return NodeRateLimits.Rejected(retryAfter, context);
    }

    /// <summary>Reads a JSON body of at most 16 KB; returns an error text instead of throwing.</summary>
    private static async Task<(T? Value, string? Error)> ReadAsync<T>(HttpContext context)
        where T : class
    {
        if (context.Request.ContentLength > NodeProtocol.MaxBodyBytes)
        {
            return (null, "The request body is larger than 16 KB.");
        }

        var buffer = new byte[NodeProtocol.MaxBodyBytes + 1];
        var length = 0;
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer.AsMemory(length), context.RequestAborted)) > 0)
        {
            length += read;
            if (length > NodeProtocol.MaxBodyBytes)
            {
                return (null, "The request body is larger than 16 KB.");
            }
        }

        try
        {
            var value = JsonSerializer.Deserialize<T>(buffer.AsSpan(0, length), NodeProtocol.Json);
            return value is null ? (null, "The request body must be a JSON object.") : (value, null);
        }
        catch (JsonException)
        {
            return (null, "The request body is not valid JSON for this request.");
        }
    }
}
