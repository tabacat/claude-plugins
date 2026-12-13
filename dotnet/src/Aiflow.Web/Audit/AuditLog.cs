using System.Security.Claims;
using System.Text.Json;
using Aiflow.Server.Auth;
using Aiflow.Server.Data;

namespace Aiflow.Server.Audit;

/// <summary>Writes entries to the audit log (table <c>Audit</c>).</summary>
public sealed class AuditLog(AiflowDbContext db)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task WriteAsync(string actor, string action, object? details, string? ip, CancellationToken cancellationToken = default)
    {
        db.Audit.Add(new AuditEntry
        {
            At = DateTime.UtcNow,
            Actor = actor,
            Action = action,
            Details = details is null ? null : JsonSerializer.Serialize(details, Json),
            Ip = ip,
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Writes an entry for a user event: actor from <paramref name="user"/>, IP of the request.</summary>
    public Task WriteAsync(HttpContext context, ClaimsPrincipal user, string action, object? details) =>
        WriteAsync(ActorOf(user), action, details, IpOf(context), context.RequestAborted);

    /// <summary><c>preferred_username</c>, falling back to <c>sub</c>.</summary>
    public static string ActorOf(ClaimsPrincipal user) =>
        user.FindFirst(AuthSetup.UserNameClaim)?.Value
        ?? user.FindFirst(AuthSetup.SubjectClaim)?.Value
        ?? "unknown";

    /// <summary>Client address after the forwarded headers; IPv4-mapped IPv6 shown as IPv4.</summary>
    public static string? IpOf(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null)
        {
            return null;
        }

        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }
}
