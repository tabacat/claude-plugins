using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service.Search;

/// <summary>What the command knows about the index: null <paramref name="UpdatedAt"/> means there is none yet.</summary>
public sealed record SearchIndexState(DateTimeOffset? UpdatedAt, int Done, int Left, SearchReach Reach);

/// <summary>
/// The answer of <c>aiflow search</c> as text and as JSON, never longer than <see cref="MaxLength"/>. The title, the state,
/// the dates and the PR of a task come from its <c>task.json</c>, not from the index.
/// </summary>
/// <param name="roots">Project key → root and name.</param>
/// <param name="current">The key of the current project: its tasks are shown without the project name.</param>
/// <param name="panelUrl">The panel of the running service or <c>""</c>.</param>
/// <param name="clock">The clock with the local time zone.</param>
public sealed class SearchOutput(IReadOnlyDictionary<string, (string Root, string Name)> roots, string? current, string panelUrl, TimeProvider clock)
{
    /// <summary>The most characters of an answer.</summary>
    public const int MaxLength = 8000;

    private const int TitleLength = 160;

    private readonly Dictionary<(string, string), Head?> _heads = [];

    /// <summary>The found tasks and coordinator chats.</summary>
    public string Found(string query, int terms, SearchFound found, SearchIndexState index, bool json)
    {
        var tasks = found.Tasks.ToList();
        var chats = found.Chats.ToList();
        var cut = 0;
        while (true)
        {
            var text = json ? FoundJson(query, terms, tasks, chats, found.More + cut, index) : FoundText(query, terms, tasks, chats, found.More + cut, index);
            if (text.Length <= MaxLength || tasks.Count + chats.Count == 0)
            {
                return text;
            }

            // first fewer snippets from the end, then fewer groups
            if (Shorten(chats, 1) || Shorten(tasks, 1))
            {
                continue;
            }

            if (chats.Count > 1 || tasks.Count == 0)
            {
                chats.RemoveAt(chats.Count - 1);
            }
            else
            {
                tasks.RemoveAt(tasks.Count - 1);
                cut++;
            }
        }
    }

    /// <summary>The messages around a hit; the one at <paramref name="target"/> is the hit.</summary>
    public string Around(int target, SearchGroup group, SearchIndexState index, bool json)
    {
        var hits = group.Hits.ToList();
        var length = 3000;
        while (true)
        {
            var shown = hits.Select((h, i) => h with { Text = SearchText.Window(h.Text, 0, i == target ? length : Math.Min(1000, length), lines: true) }).ToList();
            var text = json ? AroundJson(target, group with { Hits = shown }, index) : AroundText(target, group with { Hits = shown }, index);
            if (text.Length <= MaxLength)
            {
                return text;
            }

            if (hits.Count == 1)
            {
                length /= 2;
            }
            else if (target >= hits.Count - target)
            {
                hits.RemoveAt(0); // the farthest one
                target--;
            }
            else
            {
                hits.RemoveAt(hits.Count - 1);
            }
        }
    }

    private static bool Shorten(List<SearchGroup> groups, int keep)
    {
        var i = groups.FindLastIndex(g => g.Hits.Count > keep);
        if (i < 0)
        {
            return false;
        }

        groups[i] = groups[i] with { Hits = groups[i].Hits[..^1] };
        return true;
    }

    private string FoundText(string query, int terms, List<SearchGroup> tasks, List<SearchGroup> chats, int more, SearchIndexState index)
    {
        var output = new StringBuilder();
        void Print(string line) => output.Append(line).Append('\n');

        if (tasks.Count + chats.Count == 0)
        {
            Print(index.UpdatedAt is null
                ? Lang.L("Индекса поиска ещё нет: его создаёт служба aiflow (aiflow up).", "There is no search index yet: the aiflow service makes it (aiflow up).")
                : index.Left > 0
                    ? Lang.L($"В уже готовой части индекса нет: {query}", $"Not in the part of the index that is ready: {query}")
                    : Lang.L($"Ничего не найдено: {query}", $"Nothing found: {query}"));
            if (index.Reach.Sessions > 0)
            {
                Print(Lang.L($"В индексе сессий: {index.Reach.Sessions}, сообщения с {Day(index.Reach.First)} по {Day(index.Reach.Last)}.",
                    $"Sessions in the index: {index.Reach.Sessions}, messages from {Day(index.Reach.First)} to {Day(index.Reach.Last)}."));
            }
        }

        for (var i = 0; i < tasks.Count; i++)
        {
            var g = tasks[i];
            var head = HeadOf(g);
            Print($"{(i + 1).ToString(CultureInfo.InvariantCulture)}. {Link(g)}{(head is null ? string.Empty : $" — {head.Title}")}{Partial(g, terms)}");
            Print("   " + (head is null
                ? Lang.L($"задачи больше нет; сообщения с {Day(g.First)} по {Day(g.Last)}", $"the task is gone; messages from {Day(g.First)} to {Day(g.Last)}")
                : string.Join(" · ", Facts(head))));
            PrintHits(g);
        }

        if (more > 0)
        {
            Print(Lang.L($"Ещё задач: {more} (уточните слова, --days или --task).", $"More tasks: {more} (narrow the words, --days or --task)."));
        }

        if (chats.Count > 0)
        {
            Print(Lang.L("Чаты координатора:", "Coordinator chats:"));
            foreach (var g in chats)
            {
                Print($"- {Lang.L("чат координатора", "coordinator chat")}{(g.Project == current ? string.Empty : $" {NameOf(g.Project)}")}, "
                    + (Day(g.First) == Day(g.Last) ? Day(g.First) : $"{Day(g.First)} — {Day(g.Last)}") + Partial(g, terms));
                PrintHits(g);
            }
        }

        Print(State(index));
        return output.ToString();

        void PrintHits(SearchGroup g)
        {
            foreach (var h in g.Hits)
            {
                Print($"   - {Who(h)} [{h.Ref}]: {h.Text}");
            }
        }
    }

    private string AroundText(int target, SearchGroup g, SearchIndexState index)
    {
        var output = new StringBuilder();
        var head = HeadOf(g);
        output.Append(g.Task.Length == 0 ? $"{Lang.L("Чат координатора", "Coordinator chat")} {NameOf(g.Project)}"
            : $"{Link(g)}{(head is null ? string.Empty : $" — {head.Title}\n{string.Join(" · ", Facts(head))}")}").Append('\n');
        for (var i = 0; i < g.Hits.Count; i++)
        {
            output.Append($"\n{(i == target ? ">>> " : string.Empty)}{Who(g.Hits[i])} [{g.Hits[i].Ref}]:\n{g.Hits[i].Text}\n");
        }

        return output.Append('\n').Append(State(index)).Append('\n').ToString();
    }

    private string FoundJson(string query, int terms, List<SearchGroup> tasks, List<SearchGroup> chats, int more, SearchIndexState index) =>
        AiflowJson.Indented(new JsonObject
        {
            ["query"] = query,
            ["tasks"] = new JsonArray([.. tasks.Select(g =>
            {
                var o = TaskJson(g);
                o["partial"] = g.Found < terms;
                o["hits"] = HitsJson(g);
                return o;
            })]),
            ["more_tasks"] = more,
            ["coordinator_chats"] = new JsonArray([.. chats.Select(g => new JsonObject
            {
                ["project"] = NameOf(g.Project),
                ["first_at"] = g.First,
                ["last_at"] = g.Last,
                ["partial"] = g.Found < terms,
                ["hits"] = HitsJson(g),
            })]),
            ["index"] = IndexJson(index),
        }, 2) + "\n";

    private string AroundJson(int target, SearchGroup g, SearchIndexState index) => AiflowJson.Indented(new JsonObject
    {
        ["task"] = g.Task.Length > 0 ? TaskJson(g) : null,
        ["ref"] = g.Hits[target].Ref,
        ["messages"] = HitsJson(g),
        ["index"] = IndexJson(index),
    }, 2) + "\n";

    private JsonObject TaskJson(SearchGroup g)
    {
        var head = HeadOf(g);
        return new JsonObject
        {
            ["id"] = g.Task,
            ["project"] = NameOf(g.Project),
            ["open_url"] = Url(g),
            ["title"] = head?.Title,
            ["state"] = head?.State,
            ["created_at"] = head?.Created,
            ["finished_at"] = head?.Finished,
            ["pr"] = head?.Pr,
            ["pr_url"] = head?.PrUrl,
        };
    }

    private static JsonArray HitsJson(SearchGroup g) => new([.. g.Hits.Select(h => new JsonObject
    {
        ["ref"] = h.Ref,
        ["at"] = h.At,
        ["role"] = h.Role,
        ["kind"] = h.Kind,
        ["who"] = h.Agent ? "agent" : "person",
        ["text"] = h.Text,
    })]);

    private static JsonObject IndexJson(SearchIndexState index) => new()
    {
        ["updated_at"] = index.UpdatedAt is { } at ? SearchStore.Stamp(at) : null,
        ["sessions_done"] = index.Done,
        ["sessions_left"] = index.Left,
        ["first_at"] = index.Reach.First,
        ["last_at"] = index.Reach.Last,
    };

    // the last line: how old the index is, and what is not in it yet
    private string State(SearchIndexState index)
    {
        var age = index.UpdatedAt is { } at
            ? Lang.L($"Индекс обновлён {Local(at)}.", $"Index updated {Local(at)}.")
            : string.Empty;
        var fill = index.Left > 0
            ? Lang.L($"Индекс ещё неполный: сессий готово {index.Done}, осталось {index.Left}.", $"The index is not complete yet: sessions done {index.Done}, left {index.Left}.")
            : string.Empty;
        return $"{fill} {age}".Trim();
    }

    private string Link(SearchGroup g)
    {
        var name = g.Project == current ? g.Task : $"{NameOf(g.Project)}/{g.Task}";
        return Url(g) is { Length: > 0 } url ? $"[{name}]({url})" : name;
    }

    private string Url(SearchGroup g) => PanelLinks.TaskOpenUrl(g.Project, g.Task, panelUrl, app: false);

    private string NameOf(string project) => roots.TryGetValue(project, out var p) ? p.Name : project;

    private static string Partial(SearchGroup g, int terms) => g.Found >= terms ? string.Empty
        : " " + Lang.L($"(частично: слов {g.Found} из {terms})", $"(partial: {g.Found} of {terms} words)");

    private IEnumerable<string> Facts(Head head)
    {
        yield return TaskStates.StageLabel.TryGetValue(head.State, out var label) ? label : head.State;
        yield return Lang.L("создана ", "created ") + Day(head.Created);
        if (head.Finished is not null)
        {
            yield return Lang.L("завершена ", "finished ") + Day(head.Finished);
        }

        if (head.Pr is { } pr)
        {
            yield return head.PrUrl is { } url ? $"[PR #{pr}]({url})" : $"PR #{pr}";
        }
    }

    private string Who(SearchHit h)
    {
        var who = h.Kind switch
        {
            "title" => Lang.L("название задачи", "task title"),
            "text" => Lang.L("текст задачи", "task text"),
            "amendment" => Lang.L("дополнение", "amendment"),
            "report" => Lang.L("отчёт", "report"),
            _ => $"{h.Role}, {(h.Agent ? Lang.L("агент", "agent") : Lang.L("человек", "person"))}",
        };
        return Time.ParseIso(h.At) is { } at ? $"{Local(at)} {who}" : who;
    }

    private string Day(string? at) => Time.ParseIso(at) is { } t
        ? TimeZoneInfo.ConvertTime(t, clock.LocalTimeZone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "?";

    private string Local(DateTimeOffset at) =>
        TimeZoneInfo.ConvertTime(at, clock.LocalTimeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private Head? HeadOf(SearchGroup g)
    {
        if (g.Task.Length == 0)
        {
            return null;
        }

        if (!_heads.TryGetValue((g.Project, g.Task), out var head))
        {
            _heads[(g.Project, g.Task)] = head = roots.TryGetValue(g.Project, out var p) && new Store(p.Root).Task(g.Task) is { } t ? Read(t, p.Root) : null;
        }

        return head;
    }

    private static Head Read(JsonObject t, string root)
    {
        var state = JsonRead.Str(t["state"]);
        var pr = JsonRead.Int(t["pr"]);
        var finished = TaskStates.Terminal.Contains(state)
            ? (t["history"] as JsonArray ?? []).OfType<JsonObject>().LastOrDefault(h => JsonRead.AsString(h["to"]) == state) is { } last
                ? JsonRead.AsString(last["at"]) : JsonRead.AsString(t["state_at"])
            : null;
        return new Head(SearchText.Window(SearchText.OneLine(JsonRead.Str(t["title"])), 0, TitleLength), state, JsonRead.AsString(t["created_at"]),
            finished, pr, pr is null || RepoUrls.Known(root) is not { } url ? null : $"{url}/pull/{pr}");
    }

    private sealed record Head(string Title, string State, string? Created, string? Finished, long? Pr, string? PrUrl);
}
