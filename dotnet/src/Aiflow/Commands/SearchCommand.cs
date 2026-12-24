using Aiflow.Core;
using Aiflow.Service;
using Aiflow.Service.Search;
using Microsoft.Data.Sqlite;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow search</c>: finds past work by the words of the tasks and their chats in the index of the service
/// (<see cref="SearchStore"/>). Read only: it reads no session log, and calls no model, no <c>gh</c> and no network.
/// </summary>
public static class SearchCommand
{
    /// <summary>Tasks shown by default.</summary>
    public const long DefaultLimit = 8;

    // the output is limited anyway
    private const int MaxLimit = 50;
    private const int MaxQueryShown = 200;
    private const int Neighbours = 5;

    public static int Run(RootlessContext c)
    {
        var query = string.Join(" ", c.Args.List("words") ?? []).Trim();
        var around = c.Args.Str("around");
        if (around is not null == query.Length > 0)
        {
            throw new AiflowError(Lang.L("нужны слова для поиска или --around <ref>, что-то одно: aiflow search экспорт csv",
                "give the words to find or --around <ref>, one of them: aiflow search csv export"));
        }

        var projects = Projects(c);
        var current = c.Root is { } root ? PanelLinks.ProjectKey(root) : null;
        using var store = SearchStore.OpenRead(ServiceClient.Home());
        try
        {
            c.Stdout.Write(around is not null ? Around(c, store, projects, current, around.Trim('[', ']', ' ')) : Find(c, store, projects, current, query));
        }
        catch (SqliteException e)
        {
            throw SearchStore.Unreadable(e);
        }

        return 0;
    }

    private static string Find(RootlessContext c, SearchStore? store, Dictionary<string, (string Root, string Name)> projects, string? current,
        string query)
    {
        var terms = SearchText.Terms(query);
        if (terms.Count == 0)
        {
            throw new AiflowError(Lang.L("в запросе нет слов длиннее одной буквы; пример: aiflow search экспорт csv",
                "the query has no word longer than one letter; example: aiflow search csv export"));
        }

        var scope = Scope(c, projects, current);
        var limit = c.Args.Int("limit") ?? DefaultLimit;
        if (limit <= 0)
        {
            throw new AiflowError(Lang.L("--limit: число больше нуля", "--limit: a number above zero"));
        }

        var found = store is null ? new SearchFound([], [], 0) : SearchQuery.Find(store, terms, scope, (int)Math.Min(limit, MaxLimit));
        return Output(c, projects, current).Found(SearchText.Window(SearchText.OneLine(query), 0, MaxQueryShown), terms.Count, found,
            State(store, scope, projects), c.Args.Flag("json"));
    }

    private static string Around(RootlessContext c, SearchStore? store, Dictionary<string, (string Root, string Name)> projects, string? current,
        string reference)
    {
        if (store is null || SearchQuery.Around(store, reference, current, Neighbours, Neighbours) is not { } got)
        {
            throw new AiflowError(Lang.L($"нет сообщения {AiflowJson.Line(reference)}: возьмите ref из квадратных скобок в выводе aiflow search",
                $"there is no message {AiflowJson.Line(reference)}: take the ref in square brackets from the output of aiflow search"));
        }

        return Output(c, projects, current).Around(got.Target, got.Group, State(store, new SearchScope([got.Group.Project]), projects), c.Args.Flag("json"));
    }

    private static SearchOutput Output(RootlessContext c, Dictionary<string, (string Root, string Name)> projects, string? current) =>
        new(projects, current, (c.Seams.Links ?? new PanelLinksProvider()).PanelUrl(), c.Seams.Time);

    // where to search: --task project/id, --project, --all, else the current project
    private static SearchScope Scope(RootlessContext c, Dictionary<string, (string Root, string Name)> projects, string? current)
    {
        var name = c.Args.Str("project");
        var all = c.Args.Flag("all");
        if (name is not null && all)
        {
            throw new AiflowError(Lang.L("--project и --all вместе не нужны: оставьте одно", "--project and --all: give one of them"));
        }

        string? task = null;
        if (c.Args.Str("task") is { } given)
        {
            var (project, id) = Deps.SplitDep(given);
            task = id;
            name = project ?? name;
            all &= project is null;
        }

        DateTimeOffset? since = null;
        if (c.Args.Int("days") is { } days)
        {
            if (days is <= 0 or > 36500)
            {
                throw new AiflowError(Lang.L("--days: число дней больше нуля", "--days: a number of days above zero"));
            }

            since = Time.Now(c.Seams.Time).AddDays(-days);
        }

        if (all)
        {
            return new SearchScope(null, task, since);
        }

        if (name is not null)
        {
            // two folders of one name: both
            var keys = projects.Where(p => string.Equals(p.Value.Name, name, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToList();
            return keys.Count > 0 ? new SearchScope(keys, task, since) : throw new AiflowError(Lang.L(
                $"в службе нет проекта {name}; есть: {string.Join(", ", projects.Values.Select(p => p.Name).Order(StringComparer.Ordinal))}",
                $"the service has no project {name}; it has: {string.Join(", ", projects.Values.Select(p => p.Name).Order(StringComparer.Ordinal))}"));
        }

        return current is not null ? new SearchScope([current], task, since) : throw new AiflowError(Lang.L(
            "вне git-репозитория укажите, где искать: --project ИМЯ, --all или --task <проект>/<id>",
            "outside a git repository say where to search: --project NAME, --all or --task <project>/<id>"));
    }

    // the projects of the service, and the current one also when it is not there
    private static Dictionary<string, (string Root, string Name)> Projects(RootlessContext c)
    {
        var output = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        foreach (var root in c.Seams.Service.Projects().Concat(c.Root is { } own ? [own] : []))
        {
            output.TryAdd(PanelLinks.ProjectKey(root), (root, CliContext.Name(root)));
        }

        return output;
    }

    private static SearchIndexState State(SearchStore? store, SearchScope scope, Dictionary<string, (string Root, string Name)> projects)
    {
        var indexed = (store?.Projects() ?? []).ToDictionary(p => p.Key, StringComparer.Ordinal);
        var (done, left) = (0, 0);
        foreach (var (key, project) in projects.Where(p => scope.Projects?.Contains(p.Key) ?? true))
        {
            if (indexed.TryGetValue(key, out var p))
            {
                done += p.Done;
                left += p.Left;
            }
            else
            {
                left += SearchSources.Count(new Store(project.Root)); // the indexer has not come to it yet
            }
        }

        return new SearchIndexState(store?.UpdatedAt(), done, left, store is null ? new SearchReach(0, null, null) : SearchQuery.Reach(store, scope));
    }
}
