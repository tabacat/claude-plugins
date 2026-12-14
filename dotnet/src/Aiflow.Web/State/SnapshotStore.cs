using Aiflow.Server.Data;
using Aiflow.Server.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Aiflow.Server.State;

/// <summary>
/// The last snapshot of each node (one row per node). The user view of them is <see cref="Modes.NodeProjects"/>.
/// </summary>
public sealed class SnapshotStore(AiflowDbContext db, TimeProvider time)
{

    /// <summary>
    /// Stores the snapshot only if its <c>seq</c> is greater than the stored one; true when stored. The node's
    /// <c>PluginVersion</c> follows <c>plugin_version</c> of every valid snapshot, also an ignored one.
    /// </summary>
    public async Task<bool> SaveAsync(string nodeId, ParsedSnapshot snapshot, CancellationToken ct = default)
    {
        var now = time.GetUtcNow().UtcDateTime;

        if (snapshot.PluginVersion is { } version)
        {
            await db.Nodes.Where(n => n.Id == nodeId && n.PluginVersion != version)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.PluginVersion, version), ct);
        }

        // One statement: insert, or replace only an older snapshot of the same node.
        var changed = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "Snapshots" ("NodeId", "Seq", "Json", "ReceivedAt") VALUES ({nodeId}, {snapshot.Seq}, {snapshot.Json}, {now})
            ON CONFLICT ("NodeId") DO UPDATE SET "Seq" = excluded."Seq", "Json" = excluded."Json", "ReceivedAt" = excluded."ReceivedAt"
            WHERE excluded."Seq" > "Snapshots"."Seq"
            """,
            ct);
        return changed > 0;
    }

    /// <summary>True when the node is approved and its last snapshot has the project.</summary>
    public async Task<bool> HasProjectAsync(string nodeId, string projectKey, CancellationToken ct = default)
    {
        var json = await db.Snapshots.AsNoTracking()
            .Where(s => s.NodeId == nodeId && s.Node!.Status == NodeRegistry.Approved)
            .Select(s => s.Json)
            .FirstOrDefaultAsync(ct);
        return json is not null && SnapshotReader.ProjectKeys(json).Contains(projectKey, StringComparer.Ordinal);
    }
}
