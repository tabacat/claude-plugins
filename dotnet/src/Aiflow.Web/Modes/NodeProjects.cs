using System.Text.Json.Nodes;
using Aiflow.Server.Commands;
using Aiflow.Server.Data;
using Aiflow.Server.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Aiflow.Server.Modes;

/// <summary>
/// The projects of the hub: those of every approved node with a snapshot, keyed <c>&lt;node_id&gt;/&lt;project_key&gt;</c>,
/// each with its <c>node</c> object. Nodes go by name, then by id.
/// </summary>
public sealed class NodeProjects(AiflowDbContext db, TimeProvider time, CommandTimings timings) : IProjectSource
{
    public async Task<IReadOnlyList<JsonObject>> ProjectsAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var rows = await db.Snapshots.AsNoTracking()
            .Where(s => s.Node!.Status == NodeRegistry.Approved)
            .Select(s => new { s.NodeId, s.Json, s.ReceivedAt, s.Node!.Name, s.Node.LastSeenAt, s.Node.PluginVersion })
            .ToListAsync(ct);

        var projects = new List<JsonObject>();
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

        return projects;
    }
}
