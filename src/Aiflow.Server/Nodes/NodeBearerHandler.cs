using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Aiflow.Server.Nodes;

/// <summary>
/// The <c>NodeBearer</c> scheme: <c>Authorization: Bearer &lt;token&gt;</c> of an approved node. It is never the
/// default scheme; only the <c>Node</c> policy uses it, so cookies on <c>/node/v1/*</c> are ignored.
/// </summary>
public sealed class NodeBearerHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    NodeRegistry registry)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "NodeBearer";

    public const string PolicyName = "Node";

    public const string NodeIdClaim = "node_id";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (string.IsNullOrEmpty(header) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var token = header["Bearer ".Length..].Trim();
        if (!NodeDtos.IsId43(token))
        {
            return AuthenticateResult.Fail("Malformed token.");
        }

        var nodeId = await registry.ValidateTokenAsync(token, Context.RequestAborted);
        if (nodeId is null)
        {
            return AuthenticateResult.Fail("Unknown, expired or revoked token.");
        }

        var identity = new ClaimsIdentity([new Claim(NodeIdClaim, nodeId)], SchemeName, NodeIdClaim, null);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers[HeaderNames.WWWAuthenticate] = "Bearer";
        await Response.WriteAsJsonAsync(
            new NodeProtocol.ErrorBody("invalid_token", "A valid node bearer token is required."),
            NodeProtocol.Json,
            Context.RequestAborted);
    }
}
