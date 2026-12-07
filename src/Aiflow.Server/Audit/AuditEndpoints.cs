using System.Globalization;
using System.Text.Json;
using Aiflow.Server.Auth;
using Aiflow.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Aiflow.Server.Audit;

public static class AuditEndpoints
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    /// <summary><c>GET /api/audit?before=&lt;id&gt;&amp;limit=&lt;n&gt;</c>: newest first, <c>before</c> is an exclusive id cursor.</summary>
    public static RouteGroupBuilder MapAuditEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/audit", GetAudit);
        return api;
    }

    private static async Task<IResult> GetAudit(string? before, string? limit, AiflowDbContext db, CancellationToken cancellationToken)
    {
        long? beforeId = null;
        if (before is not null)
        {
            if (!long.TryParse(before, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "bad_request", "before must be a positive entry id.");
            }

            beforeId = parsed;
        }

        var take = DefaultLimit;
        if (limit is not null)
        {
            if (!int.TryParse(limit, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "bad_request", "limit must be an integer.");
            }

            take = Math.Clamp(parsed, 1, MaxLimit);
        }

        var query = db.Audit.AsNoTracking();
        if (beforeId is { } id)
        {
            query = query.Where(e => e.Id < id);
        }

        var rows = await query.OrderByDescending(e => e.Id).Take(take + 1).ToListAsync(cancellationToken);
        var page = rows.Take(take).ToList();
        long? next = rows.Count > take ? page[^1].Id : null;

        var entries = page.Select(e => new AuditEntryDto(
            e.Id,
            DateTime.SpecifyKind(e.At, DateTimeKind.Utc),
            e.Actor,
            e.Ip,
            e.Action,
            ParseDetails(e.Details)));

        return Results.Json(new AuditPage(entries.ToList(), next));
    }

    private static JsonElement? ParseDetails(string? details)
    {
        if (string.IsNullOrEmpty(details))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(details);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Not JSON (should not happen: AuditLog serializes); return it as a string rather than fail the page.
            return JsonSerializer.SerializeToElement(details);
        }
    }

    public sealed record AuditEntryDto(long Id, DateTime At, string Actor, string? Ip, string Action, JsonElement? Details);

    /// <summary><c>Rows</c> is an alias of <c>Entries</c>: the vendored panel reads <c>rows</c>.</summary>
    public sealed record AuditPage(IReadOnlyList<AuditEntryDto> Entries, long? Next)
    {
        public IReadOnlyList<AuditEntryDto> Rows => Entries;
    }
}
