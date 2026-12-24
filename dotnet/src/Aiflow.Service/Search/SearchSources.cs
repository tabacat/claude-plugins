using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Service.Search;

/// <summary>
/// A session to index. <paramref name="Before"/>: only its messages before this time; the later ones are in the log of
/// the hosted session that took it over.
/// </summary>
public sealed record SearchUnit(SearchSource Source, DateTimeOffset? Before = null)
{
    public bool Coordinator => Source.Role == SearchStore.CoordinatorRole;
}

/// <summary>What of a project goes into the search index.</summary>
public static class SearchSources
{
    /// <summary>The id of the source with the texts of the task itself; a session id has no slash.</summary>
    public static string HeadId(string project, string tid) => $"{project}/{tid}";

    /// <summary>The title, the text, the amendments and the last report of a task, and a key that changes with them.</summary>
    public static (SearchSource Source, List<SearchRow> Rows, string Key) Head(string project, JsonObject t, JsonNode? report)
    {
        var created = JsonRead.AsString(t["created_at"]);
        var rows = new List<SearchRow>();
        Add(1, "title", false, created, JsonRead.AsString(t["title"]));
        Add(2, "text", false, created, JsonRead.AsString(t["text"]));
        if (report is JsonObject r)
        {
            Add(3, "report", true, JsonRead.AsString(r["at"]), $"{JsonRead.AsString(r["summary"])}\n\n{JsonRead.AsString(r["details"])}");
        }

        var amendments = (t["amendments"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        for (var i = 0; i < amendments.Count; i++)
        {
            Add(10 + i, "amendment", false, JsonRead.AsString(amendments[i]["at"]), JsonRead.AsString(amendments[i]["text"]));
        }

        var tid = JsonRead.Str(t["id"]);
        return (new SearchSource(HeadId(project, tid), tid, "task", created), rows, Hash(rows));

        void Add(int n, string kind, bool agent, string? at, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                rows.Add(new SearchRow(n, kind, agent, at, text.Trim()));
            }
        }
    }

    /// <summary>The sessions of a task under every role but the reviewer's, in the order they started.</summary>
    public static List<SearchUnit> OfTask(JsonObject t)
    {
        var tid = JsonRead.Str(t["id"]);
        var entries = (t["sessions"] as JsonObject ?? [])
            .Where(p => !p.Key.Contains("review", StringComparison.Ordinal))
            .SelectMany(p => (p.Value as JsonArray ?? []).OfType<JsonObject>().Select(e => (Role: p.Key, Entry: e)))
            .ToList();
        var output = new Dictionary<string, SearchUnit>(StringComparer.Ordinal);
        foreach (var (role, e) in entries)
        {
            var own = JsonRead.AsString(e["id"]);
            var claude = JsonRead.AsString(e["session_id"]);
            var hosted = HostedSessions.ToolOf(own) is not null;
            if ((hosted ? own : claude) is not { Length: > 0 } sid || output.ContainsKey(sid))
            {
                continue;
            }

            // a session of Claude Code that aiflow took over: its transcript goes on beside the log of the hosted session
            DateTimeOffset? before = hosted ? null : entries
                .Where(o => HostedSessions.ToolOf(JsonRead.AsString(o.Entry["id"])) is not null && JsonRead.AsString(o.Entry["session_id"]) == sid)
                .Select(o => Time.ParseIso(JsonRead.AsString(o.Entry["started_at"]))).Min();
            output[sid] = new SearchUnit(new SearchSource(sid, tid, role, JsonRead.AsString(e["started_at"])), before);
        }

        return [.. output.Values.OrderBy(u => u.Source.StartedAt ?? string.Empty, StringComparer.Ordinal)];
    }

    /// <summary>The coordinator chats of a project.</summary>
    public static List<SearchUnit> Coordinators(Store store)
    {
        var output = new Dictionary<string, SearchUnit>(StringComparer.Ordinal);
        foreach (var (key, node) in Usage.CoordinatorSessions(store))
        {
            var sid = JsonRead.AsString((node as JsonObject)?["sid"]);
            var id = HostedSessions.ToolOf(sid) is not null ? sid! : key;
            output.TryAdd(id, new SearchUnit(new SearchSource(id, string.Empty, SearchStore.CoordinatorRole,
                JsonRead.AsString((node as JsonObject)?["started_at"]))));
        }

        return [.. output.Values];
    }

    /// <summary>How many sessions of the project have a log now: what is left to index when there is no index.</summary>
    public static int Count(Store store) =>
        store.Tasks().SelectMany(OfTask).Concat(Coordinators(store)).Count(u => ChatLog.State(u.Source.Id) is not null);

    /// <summary>The messages of a session as rows: the words of the person and of the agent, not of the queue.</summary>
    public static IEnumerable<SearchRow> Rows(SearchUnit unit, IEnumerable<ChatMessage> messages) => messages
        .Where(m => m.Author != ChatAuthor.Queue && (unit.Before is null || Time.ParseIso(m.At) is not { } at || at < unit.Before))
        .Select(m => new SearchRow(m.N, "message", m.Author == ChatAuthor.Agent, m.At, m.Text));

    private static string Hash(IEnumerable<SearchRow> rows) => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join('\0', rows.Select(r => $"{r.N}\0{r.At}\0{r.Body}")))))[..32];
}
