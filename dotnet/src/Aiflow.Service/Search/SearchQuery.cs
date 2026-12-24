using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Aiflow.Service.Search;

/// <summary>
/// Where to search. <paramref name="Projects"/>: the project keys, null for all. <paramref name="Task"/>: one task.
/// <paramref name="Since"/>: only messages from this time on.
/// </summary>
public sealed record SearchScope(IReadOnlyList<string>? Projects, string? Task = null, DateTimeOffset? Since = null);

/// <summary>A place in a chat or in a task that fits the query. <paramref name="Ref"/> goes to <c>--around</c>.</summary>
public sealed record SearchHit(string Ref, string Role, string Kind, bool Agent, string? At, string Text);

/// <summary>
/// A task (or a coordinator chat: <paramref name="Task"/> is empty) with its hits. <paramref name="Found"/>: how many terms
/// of the query occur in it.
/// </summary>
public sealed record SearchGroup(string Project, string Task, string Source, int Found, string? First, string? Last, List<SearchHit> Hits);

/// <summary>The groups, the best first; <paramref name="More"/>: how many tasks more the query has.</summary>
public sealed record SearchFound(List<SearchGroup> Tasks, List<SearchGroup> Chats, int More);

/// <summary>What the index covers in a scope.</summary>
public sealed record SearchReach(int Sessions, string? First, string? Last);

/// <summary>The queries to the search index.</summary>
public static class SearchQuery
{
    /// <summary>Snippets of one task.</summary>
    public const int Snippets = 3;

    /// <summary>Coordinator chats of one answer.</summary>
    public const int Chats = 3;

    /// <summary>With fewer full matches than this the partial ones follow.</summary>
    public const int EnoughFull = 3;

    /// <summary>
    /// The tasks and the coordinator chats that have the terms anywhere in them, not in one message. A term in the title,
    /// the text or the report of the task counts above the chat, then the relevance of the engine, then the newer one.
    /// </summary>
    public static SearchFound Find(SearchStore store, IReadOnlyList<SearchTerm> terms, SearchScope scope, int limit)
    {
        var groups = new Dictionary<(string Project, string Task, string Source), Matches>();
        for (var i = 0; i < terms.Count; i++)
        {
            var (where, parameters) = Where(scope);
            using var cmd = store.Command($"""
                SELECT m.id, m.project, m.source, m.task, m.kind, m.at, bm25(words) FROM words
                JOIN message m ON m.id = words.rowid WHERE words MATCH $q{where};
                """, [("$q", terms[i].Match), .. parameters]);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var task = reader.GetString(3);
                var key = (reader.GetString(1), task, task.Length > 0 ? string.Empty : reader.GetString(2));
                if (!groups.TryGetValue(key, out var group))
                {
                    groups[key] = group = new Matches(terms.Count);
                }

                group.Add(reader.GetInt64(0), i, reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetDouble(6));
            }
        }

        var ranked = groups.OrderByDescending(g => g.Value.Found).ThenByDescending(g => g.Value.InHead)
            .ThenBy(g => Math.Round(g.Value.Relevance, 1)).ThenByDescending(g => g.Value.Last, StringComparer.Ordinal).ToList();
        var full = ranked.Count(g => g.Key.Task.Length > 0 && g.Value.Found == terms.Count);
        if (full >= EnoughFull)
        {
            ranked.RemoveAll(g => g.Value.Found < terms.Count);
        }

        var tasks = ranked.Where(g => g.Key.Task.Length > 0).ToList();
        return new SearchFound(
            [.. tasks.Take(limit).Select(g => Group(store, g.Key, g.Value, terms))],
            [.. ranked.Where(g => g.Key.Task.Length == 0).Take(Chats).Select(g => Group(store, g.Key, g.Value, terms))],
            Math.Max(0, tasks.Count - limit));
    }

    /// <summary>How many sessions the scope has in the index and the times of its first and last message.</summary>
    public static SearchReach Reach(SearchStore store, SearchScope scope)
    {
        var (where, parameters) = Where(scope with { Since = null });
        using var cmd = store.Command($"""
            SELECT (SELECT count(*) FROM source m WHERE m.role <> 'task'{where}), min(m.at), max(m.at) FROM message m WHERE 1 = 1{where};
            """, [.. parameters]);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return new SearchReach(reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    /// <summary>
    /// The text <paramref name="reference"/> names with the ones before and after it in the same source, in their order;
    /// the first number is the index of the named one. Null: there is no such text. Of two projects of one name the one in
    /// <paramref name="prefer"/> wins.
    /// </summary>
    public static (int Target, SearchGroup Group)? Around(SearchStore store, string reference, string? prefer, int before, int after)
    {
        var colon = reference.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(reference[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            return null;
        }

        var source = reference[..colon];
        string project;
        string task;
        using (var find = store.Command("""
            SELECT project, task FROM message WHERE source = $s AND n = $n ORDER BY project = $prefer DESC, id LIMIT 1;
            """, ("$s", source), ("$n", n), ("$prefer", prefer ?? string.Empty)))
        using (var reader = find.ExecuteReader())
        {
            if (!reader.Read())
            {
                return null;
            }

            (project, task) = (reader.GetString(0), reader.GetString(1));
        }

        var hits = Rows("m.n < $n ORDER BY m.n DESC LIMIT $count", before);
        hits.Reverse();
        var target = hits.Count;
        hits.AddRange(Rows("m.n >= $n ORDER BY m.n LIMIT $count", after + 1));
        return (target, new SearchGroup(project, task, source, 0, hits[0].At, hits[^1].At, hits));

        List<SearchHit> Rows(string rest, int count)
        {
            using var cmd = store.Command($"{HitSql} WHERE m.project = $p AND m.source = $s AND {rest};",
                ("$p", project), ("$s", source), ("$n", n), ("$count", count));
            return Hits(cmd, body => body);
        }
    }

    private const string HitSql = """
        SELECT m.source, m.n, coalesce(s.role, ''), m.kind, m.agent, m.at, m.body FROM message m
        LEFT JOIN source s ON s.project = m.project AND s.id = m.source
        """;

    private static List<SearchHit> Hits(SqliteCommand cmd, Func<string, string> text)
    {
        var output = new List<SearchHit>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            output.Add(new SearchHit($"{reader.GetString(0)}:{reader.GetInt64(1).ToString(CultureInfo.InvariantCulture)}", reader.GetString(2),
                reader.GetString(3), reader.GetInt64(4) != 0, reader.IsDBNull(5) ? null : reader.GetString(5), text(reader.GetString(6))));
        }

        return output;
    }

    private static SearchGroup Group(SearchStore store, (string Project, string Task, string Source) key, Matches m, IReadOnlyList<SearchTerm> terms)
    {
        var hits = new List<SearchHit>();
        foreach (var id in m.Best(Snippets))
        {
            using var cmd = store.Command($"{HitSql} WHERE m.id = $id;", ("$id", id));
            hits.AddRange(Hits(cmd, body => SearchText.Snippet(body, terms)));
        }

        return new SearchGroup(key.Project, key.Task, key.Source, m.Found, m.First, m.Last, [.. hits.OrderBy(h => h.At, StringComparer.Ordinal)]);
    }

    // the condition on the row "m" and its parameters
    private static (string Sql, List<(string Name, object? Value)> Parameters) Where(SearchScope scope)
    {
        var sql = string.Empty;
        var parameters = new List<(string, object?)>();
        if (scope.Projects is { } projects)
        {
            var names = projects.Select((p, i) => (Name: $"$p{i.ToString(CultureInfo.InvariantCulture)}", Value: (object?)p)).ToList();
            sql += $" AND m.project IN ({string.Join(", ", names.Select(p => p.Name))})";
            parameters.AddRange(names);
        }

        if (scope.Task is { } task)
        {
            sql += " AND m.task = $task";
            parameters.Add(("$task", task));
        }

        if (scope.Since is { } since)
        {
            sql += " AND m.at >= $since";
            parameters.Add(("$since", SearchStore.Stamp(since)));
        }

        return (sql, parameters);
    }

    // the messages of one task that have a term
    private sealed class Matches(int terms)
    {
        private readonly double[] _best = new double[terms];
        private readonly bool[] _found = new bool[terms];
        private readonly bool[] _head = new bool[terms];
        private readonly Dictionary<long, (HashSet<int> Terms, string Kind, double Score, string? At)> _messages = [];

        public int Found => _found.Count(f => f);

        public int InHead => _head.Count(f => f);

        // the engine gives a smaller number to a better match
        public double Relevance => _best.Sum();

        public string? First => _messages.Values.Select(m => m.At).Where(at => at is not null).Min(StringComparer.Ordinal);

        public string? Last => _messages.Values.Select(m => m.At).Where(at => at is not null).Max(StringComparer.Ordinal);

        public void Add(long id, int term, string kind, string? at, double score)
        {
            _found[term] = true;
            _head[term] |= kind != "message";
            _best[term] = Math.Min(_best[term], score);
            _messages[id] = _messages.TryGetValue(id, out var m)
                ? ([.. m.Terms, term], kind, m.Score + score, at)
                : ([term], kind, score, at);
        }

        // each next message is the one with the most terms that are not shown yet; the title is in the header already
        public List<long> Best(int count)
        {
            var output = new List<long>();
            var left = _messages.Where(m => m.Value.Kind != "title").ToList();
            var shown = new HashSet<int>();
            while (output.Count < count && left.Count > 0)
            {
                var next = left.OrderByDescending(m => m.Value.Terms.Count(t => !shown.Contains(t))).ThenByDescending(m => m.Value.Terms.Count)
                    .ThenBy(m => m.Value.Score).ThenByDescending(m => m.Value.At, StringComparer.Ordinal).First();
                output.Add(next.Key);
                shown.UnionWith(next.Value.Terms);
                left.Remove(next);
            }

            return output;
        }
    }
}
