using System.Reflection;
using System.Text.Json.Nodes;
using Aiflow.Server.Commands;
using Aiflow.Server.Data;
using Aiflow.Server.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Aiflow.Server.State;

/// <summary>The last snapshot of each node (one row per node) and the user view built from them.</summary>
public sealed class SnapshotStore(AiflowDbContext db, TimeProvider time, CommandTimings timings)
{
    private static readonly string Version =
        typeof(SnapshotStore).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "0.0.0";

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

    /// <summary>
    /// <c>GET /api/state</c>: the top level of the local panel and the projects of every approved node with a
    /// snapshot, keyed <c>&lt;node_id&gt;/&lt;project_key&gt;</c>, each with its <c>node</c> object.
    /// </summary>
    public async Task<JsonObject> BuildStateAsync(string lang, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var rows = await db.Snapshots.AsNoTracking()
            .Where(s => s.Node!.Status == NodeRegistry.Approved)
            .Select(s => new { s.NodeId, s.Json, s.ReceivedAt, s.Node!.Name, s.Node.LastSeenAt, s.Node.PluginVersion })
            .ToListAsync(ct);

        var projects = new JsonArray();
        foreach (var row in rows.OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.NodeId, StringComparer.Ordinal))
        {
            var lastSeen = row.LastSeenAt is { } seen ? DateTime.SpecifyKind(seen, DateTimeKind.Utc) : (DateTime?)null;
            var node = new JsonObject
            {
                ["id"] = row.NodeId,
                ["name"] = row.Name,
                ["online"] = lastSeen is { } at && now.UtcDateTime - at <= timings.OnlineWindow,
                ["last_seen"] = lastSeen is { } last ? CommandDtos.Time(last) : null,
                ["plugin_version"] = row.PluginVersion,
                ["snapshot_at"] = CommandDtos.Time(row.ReceivedAt),
            };

            if (JsonNode.Parse(row.Json) is not JsonObject snapshot || snapshot["projects"] is not JsonArray items)
            {
                continue;
            }

            var list = items.ToList();
            items.Clear();
            foreach (var item in list)
            {
                if (item is JsonObject project && project["key"]?.GetValue<string>() is { } key)
                {
                    project["key"] = row.NodeId + "/" + key;
                    project["node"] = node.DeepClone();
                    projects.Add(project);
                }
            }
        }

        return new JsonObject
        {
            ["version"] = Version,
            ["lang"] = lang,
            ["service"] = true,
            ["now"] = NodeProtocol.FormatTime(now),
            ["projects"] = projects,
        };
    }
}
