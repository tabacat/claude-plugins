using System.Text.Json;
using Aiflow.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Aiflow.Server.Nodes;

public enum EnrollOutcome
{
    Created,
    AlreadyPending,
    Approved,
    Revoked,
    TooManyPending,
}

/// <summary>Nodes, enrollment requests and tokens in the database; also writes the node audit entries.</summary>
public sealed class NodeRegistry(AiflowDbContext db, TimeProvider time)
{
    public const string Pending = "pending";

    public const string Approved = "approved";

    public const string Revoked = "revoked";

    public const int MaxPending = 20;

    public static readonly TimeSpan PendingLifetime = TimeSpan.FromHours(24);

    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);

    public static readonly TimeSpan LastSeenInterval = TimeSpan.FromSeconds(10);

    // Enrollment is serialized in the process so that the pending cap and the duplicate check hold.
    private static readonly SemaphoreSlim EnrollGate = new(1, 1);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public Task<Node?> FindAsync(string nodeId, CancellationToken ct = default) =>
        db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == nodeId, ct);

    /// <summary>A node that exists for the protocol: an expired pending request counts as unknown.</summary>
    public async Task<Node?> FindLiveAsync(string nodeId, CancellationToken ct = default)
    {
        var node = await FindAsync(nodeId, ct);
        return node is { Status: Pending } && node.CreatedAt <= Now - PendingLifetime ? null : node;
    }

    public async Task<EnrollOutcome> EnrollAsync(
        string nodeId, string publicKeyPem, string name, string pluginVersion, string ip, CancellationToken ct = default)
    {
        await EnrollGate.WaitAsync(ct);
        try
        {
            var now = Now;
            var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId, ct);
            if (node is { Status: Pending } && node.CreatedAt <= now - PendingLifetime)
            {
                db.Nodes.Remove(node);
                AddAudit("node.enroll_expired", "node:" + nodeId, ip, null);
                await db.SaveChangesAsync(ct);
                node = null;
            }

            switch (node?.Status)
            {
                case Approved:
                    return EnrollOutcome.Approved;
                case Revoked:
                    return EnrollOutcome.Revoked;
                case Pending:
                    node!.Name = name;
                    node.PluginVersion = pluginVersion;
                    await db.SaveChangesAsync(ct);
                    return EnrollOutcome.AlreadyPending;
            }

            var cutoff = now - PendingLifetime;
            if (await db.Nodes.CountAsync(n => n.Status == Pending && n.CreatedAt > cutoff, ct) >= MaxPending)
            {
                return EnrollOutcome.TooManyPending;
            }

            db.Nodes.Add(new Node
            {
                Id = nodeId,
                Name = name,
                PublicKey = publicKeyPem,
                Status = Pending,
                CreatedAt = now,
                PluginVersion = pluginVersion,
            });
            AddAudit("node.enroll", "node:" + nodeId, ip, new { name, plugin_version = pluginVersion });
            await db.SaveChangesAsync(ct);
            return EnrollOutcome.Created;
        }
        finally
        {
            EnrollGate.Release();
        }
    }

    /// <summary>Issues a one-hour token to an approved node. The caller has verified the signature.</summary>
    public async Task<(string Token, DateTimeOffset ExpiresAt)> IssueTokenAsync(string nodeId, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var token = NodeKey.NewSecret();
        var expiresAt = now + TokenLifetime;
        db.Tokens.Add(new Token { Hash = NodeKey.HashToken(token), NodeId = nodeId, ExpiresAt = expiresAt.UtcDateTime });
        await db.Nodes.Where(n => n.Id == nodeId)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.LastSeenAt, now.UtcDateTime), ct);
        await db.SaveChangesAsync(ct);
        return (token, expiresAt);
    }

    /// <summary>
    /// The node id of a live token of an approved node, or <c>null</c>. Records the node's <c>LastSeenAt</c>,
    /// at most once per <see cref="LastSeenInterval"/>, so a poll does not write on every request.
    /// </summary>
    public async Task<string?> ValidateTokenAsync(string token, CancellationToken ct = default)
    {
        var hash = NodeKey.HashToken(token);
        var now = Now;
        var match = await db.Tokens.AsNoTracking()
            .Where(t => t.Hash == hash && t.ExpiresAt > now && t.Node!.Status == Approved)
            .Select(t => new { t.NodeId, t.Node!.LastSeenAt })
            .FirstOrDefaultAsync(ct);
        if (match is null)
        {
            return null;
        }

        var stale = now - LastSeenInterval;
        if (match.LastSeenAt is not { } seen || seen <= stale)
        {
            await db.Nodes.Where(n => n.Id == match.NodeId && (n.LastSeenAt == null || n.LastSeenAt <= stale))
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.LastSeenAt, now), ct);
        }

        return match.NodeId;
    }

    /// <summary>Pending, approved and revoked nodes for the panel; expired pending requests are left out.</summary>
    public async Task<List<Node>> ListAsync(CancellationToken ct = default)
    {
        var cutoff = Now - PendingLifetime;
        var nodes = await db.Nodes.AsNoTracking()
            .Where(n => n.Status != Pending || n.CreatedAt > cutoff)
            .ToListAsync(ct);
        return nodes
            .OrderBy(n => n.Status switch { Pending => 0, Approved => 1, _ => 2 })
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .ThenBy(n => n.Id, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<bool> ApproveAsync(string nodeId, string actor, string? ip = null, CancellationToken ct = default)
    {
        var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId, ct);
        if (node is not { Status: Pending })
        {
            return false;
        }

        node.Status = Approved;
        node.ApprovedBy = actor;
        node.ApprovedAt = Now;
        AddAudit("node.approve", actor, ip, new { node_id = nodeId, name = node.Name });
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Changes the name of the node; false when there is no such node.</summary>
    public async Task<bool> RenameAsync(string nodeId, string name, string actor, string? ip = null, CancellationToken ct = default)
    {
        var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId, ct);
        if (node is null)
        {
            return false;
        }

        var from = node.Name;
        node.Name = name;
        AddAudit("node.rename", actor, ip, new { node_id = nodeId, from, to = name });
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Revokes the node and deletes all its tokens in one transaction.</summary>
    public async Task<bool> RevokeAsync(string nodeId, string actor, string? ip = null, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == nodeId, ct);
        if (node is null || node.Status == Revoked)
        {
            return false;
        }

        node.Status = Revoked;
        AddAudit("node.revoke", actor, ip, new { node_id = nodeId, name = node.Name });
        await db.SaveChangesAsync(ct);
        await db.Tokens.Where(t => t.NodeId == nodeId).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>Deletes expired tokens and pending requests older than 24 hours.</summary>
    public async Task<(int Tokens, int Requests)> CleanupAsync(CancellationToken ct = default)
    {
        var now = Now;
        var tokens = await db.Tokens.Where(t => t.ExpiresAt <= now).ExecuteDeleteAsync(ct);

        var cutoff = now - PendingLifetime;
        var expired = await db.Nodes.Where(n => n.Status == Pending && n.CreatedAt <= cutoff).ToListAsync(ct);
        foreach (var node in expired)
        {
            db.Nodes.Remove(node);
            AddAudit("node.enroll_expired", "node:" + node.Id, null, new { name = node.Name });
        }

        await db.SaveChangesAsync(ct);
        return (tokens, expired.Count);
    }

    public async Task AuditAsync(string action, string actor, string? ip, object? details, CancellationToken ct = default)
    {
        AddAudit(action, actor, ip, details);
        await db.SaveChangesAsync(ct);
    }

    // Details are JSON objects, like the entries of AuditLog; saved together with the change they describe.
    private void AddAudit(string action, string actor, string? ip, object? details) =>
        db.Audit.Add(new AuditEntry
        {
            At = Now,
            Actor = actor,
            Ip = ip,
            Action = action,
            Details = details is null ? null : JsonSerializer.Serialize(details, AuditJson),
        });

    private static readonly JsonSerializerOptions AuditJson = new(JsonSerializerDefaults.Web);
}
