using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server;
using Aiflow.Server.Modes;
using Aiflow.Service.Search;
using Aiflow.Testing;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Service.Tests;

/// <summary>The words of the search: folding, terms and snippets.</summary>
public sealed class SearchTextTests
{
    [Theory]
    [InlineData("экспорта", "сделали экспортом отчётов", true)] // another ending
    [InlineData("отчет", "Отчёты готовы", true)] // ё is е, any case, a prefix
    [InlineData("ОТЧЁТ", "отчет", true)]
    [InlineData("exp", "the export", true)]
    [InlineData("port", "the export", false)] // not the middle of a word
    [InlineData("csv-export", "the csv_export function", true)]
    [InlineData("csv-export", "export to csv", false)]
    [InlineData("\"export limit\"", "the export limit is 10", true)]
    [InlineData("\"export limit\"", "the export limits", false)] // a phrase is exact
    [InlineData("«лимит выгрузки»", "есть лимит выгрузки", true)]
    [InlineData("AND", "this and that", true)]
    [InlineData("na*me:(x)", "na me x", true)]
    public void A_term_matches_as_the_user_expects(string query, string text, bool matches)
    {
        var term = Assert.Single(SearchText.Terms(query));

        var tokens = SearchText.Tokens(text);

        Assert.Equal(matches, Enumerable.Range(0, tokens.Count).Any(i => term.At(tokens, i)));
    }

    [Theory]
    [InlineData("a и")]
    [InlineData("?! — \"\"")]
    [InlineData("")]
    public void One_letter_words_and_punctuation_are_no_terms(string query) => Assert.Empty(SearchText.Terms(query));

    [Fact]
    public void A_snippet_is_one_short_line_around_the_words()
    {
        var text = string.Join(' ', Enumerable.Repeat("слово", 200)) + "\n\nэкспорт в\tcsv\n" + string.Join(' ', Enumerable.Repeat("хвост", 200));

        var snippet = SearchText.Snippet(text, SearchText.Terms("csv экспорт"));

        Assert.Contains("экспорт в csv", snippet, StringComparison.Ordinal);
        Assert.InRange(snippet.Length, 100, SearchText.SnippetLength + 2);
        Assert.StartsWith("…", snippet, StringComparison.Ordinal);
        Assert.EndsWith("…", snippet, StringComparison.Ordinal);
    }
}

/// <summary>The search index: what goes into it, when, and what stays.</summary>
public sealed class SearchIndexTests : ServiceCase
{
    private const string Worker = "claude-00000001";
    private const string Second = "claude-00000002";

    private readonly FixedClock _now = new(DateTimeOffset.UtcNow);
    private List<string>? _roots;

    public SearchIndexTests() => _roots = [Root];

    [Fact]
    public void Each_source_is_found_and_tools_and_the_queue_are_not()
    {
        Log(Worker, User("queue", "queueprompt"), Row("tool", "toolline"), Row("text", "agentword"), User("panel", "personword"),
            """{"v":1,"seq":1,"at":"2026-01-02T10:01:00Z","turn":1,"kind":"ask","id":"a1","ask_kind":"question","question":"Which one?","options":[{"label":"answerword"}]}""",
            """{"v":1,"seq":2,"at":"2026-01-02T10:02:00Z","turn":1,"kind":"answer","ask_id":"a1","reply":"answerword"}""");
        Env.Transcript("old-session.jsonl", """
            {"type":"user","timestamp":"2026-01-01T10:00:00Z","message":{"content":"firstprompt"}}
            {"type":"user","timestamp":"2026-01-01T11:00:00Z","message":{"content":"laterword"}}

            """);
        Backdate(Path.Combine(Env.ClaudeDir, "projects", "C--repo", "old-session.jsonl"));
        Log("claude-000000cc", User("panel", "coordinatorword"));
        Usage.TrackCoordinator(Store, "uuid-of-the-chat", "claude-000000cc");
        Task("csv-export", new JsonObject
        {
            ["title"] = "titleword",
            ["text"] = "textword",
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["at"] = "2026-01-02T12:00:00Z", ["text"] = "amendmentword" }),
            ["sessions"] = new JsonObject
            {
                ["planner"] = new JsonArray(new JsonObject { ["id"] = "old", ["session_id"] = "old-session" }),
                ["worker"] = new JsonArray(new JsonObject { ["id"] = Worker, ["session_id"] = "uuid-1" }),
            },
        });
        AiflowJson.Write(Path.Combine(Store.Runs, "csv-export", "report.json"), new JsonObject { ["summary"] = "reportword", ["details"] = "detailsword" });
        using var store = Open();

        Pass(store);

        foreach (var word in (string[])["titleword", "textword", "amendmentword", "reportword", "detailsword", "agentword", "personword", "answerword", "laterword"])
        {
            Assert.Equal((word, "csv-export"), (word, Assert.Single(Find(store, word).Tasks).Task));
        }

        var answer = Assert.Single(Find(store, "answerword").Tasks).Hits;
        Assert.Contains(answer, h => h is { Agent: false, Ref: $"{Worker}:6" });
        var chat = Assert.Single(Find(store, "coordinatorword").Chats);
        Assert.Equal((string.Empty, "coordinator"), (chat.Task, Assert.Single(chat.Hits).Role));
        foreach (var word in (string[])["queueprompt", "toolline", "firstprompt"])
        {
            Assert.Equal((word, 0), (word, Count(store, word)));
        }
    }

    [Fact]
    public void Repeated_history_is_one_hit_and_a_changed_session_replaces_its_rows()
    {
        Task("csv-export", Sessions(Worker, Second));
        Log(Worker, User("panel", "sharedword"));
        Log(Second, User("panel", "sharedword"), Row("text", "secondword"));
        using var store = Open();
        var indexer = Indexer();
        indexer.Pass(store);
        Assert.Single(Assert.Single(Find(store, "sharedword").Tasks).Hits);

        Log(Second, User("panel", "sharedword"), Row("text", "replacedword"));
        File.SetLastWriteTimeUtc(HostedSessions.EventLog(Second), _now.Now.UtcDateTime.AddMinutes(-30)); // another key
        indexer.Pass(store);

        Assert.Equal(0, Count(store, "secondword"));
        Assert.Equal(1, Count(store, "replacedword"));
        Assert.Single(Assert.Single(Find(store, "sharedword").Tasks).Hits);
    }

    [Fact]
    public void Text_stays_after_the_session_files_and_the_folder_are_gone()
    {
        Task("csv-export", Sessions(Worker));
        Log(Worker, User("panel", "keptword"));
        using var store = Open();
        var indexer = Indexer();
        indexer.Pass(store);

        File.Delete(HostedSessions.EventLog(Worker));
        indexer.Pass(store);
        Pass(store); // a restarted service

        Assert.Equal(1, Count(store, "keptword"));
        Directory.Move(Store.Runs, Store.Runs + "-away");
        Pass(store);
        Assert.Equal(1, Count(store, "keptword"));
        Assert.Equal((1, 0), (store.Projects()[0].Done, store.Projects()[0].Left));
    }

    [Fact]
    public void Only_a_project_that_left_the_registry_loses_its_rows()
    {
        Task("csv-export", Sessions(Worker));
        Log(Worker, User("panel", "secretword"));
        using (var store = Open())
        {
            Pass(store);
            _roots = null; // the registry cannot be read
            Pass(store);
            Assert.Equal(1, Count(store, "secretword"));
        }

        _roots = []; // forgotten while the service was off
        using (var store = Open())
        {
            Pass(store);
            Assert.Equal(0, Count(store, "secretword"));
            Assert.Empty(store.Projects());
        }

        var bytes = File.ReadAllBytes(SearchStore.PathIn(Home));
        Assert.Equal(-1, bytes.AsSpan().IndexOf("secretword"u8)); // also not in the free pages of the file
    }

    [Fact]
    public void The_registry_is_unknown_when_it_is_missing_or_damaged()
    {
        Assert.Null(ServiceClient.RegisteredRoots());
        new ServiceClient().Register(Root);
        Assert.Equal([ServiceClient.Norm(Root)], ServiceClient.RegisteredRoots()!);
        File.WriteAllText(Path.Combine(Home, "projects.json"), """{"projects": [{"root": ""}]}""");
        Assert.Null(ServiceClient.RegisteredRoots());
        File.WriteAllText(Path.Combine(Home, "projects.json"), """{"projects": []}""");
        Assert.Empty(ServiceClient.RegisteredRoots()!);
    }

    [Fact]
    public void A_working_session_waits_for_quiet_but_not_longer_than_five_minutes()
    {
        Task("csv-export", Sessions(Worker));
        var logs = new FakeLogs { ["claude-00000001"] = "workword" };
        logs.Written = () => _now.Now; // it writes all the time
        using var store = Open();
        var indexer = Indexer(logs);

        indexer.Pass(store);
        Assert.Equal((0, 1), (store.Projects()[0].Done, store.Projects()[0].Left));
        _now.Now += TimeSpan.FromMinutes(4);
        indexer.Pass(store);
        Assert.Equal(0, Count(store, "workword"));
        _now.Now += TimeSpan.FromMinutes(1);
        indexer.Pass(store);
        Assert.Equal(1, Count(store, "workword"));

        logs["claude-00000001"] = "quietword";
        var written = _now.Now;
        logs.Written = () => written;
        _now.Now += TimeSpan.FromSeconds(9);
        indexer.Pass(store);
        Assert.Equal(0, Count(store, "quietword"));
        _now.Now += TimeSpan.FromSeconds(1);
        indexer.Pass(store);
        Assert.Equal(1, Count(store, "quietword"));
    }

    [Fact]
    public void An_unreadable_session_does_not_stop_the_others_and_is_tried_after_a_change()
    {
        Task("csv-export", Sessions(Worker, Second));
        var logs = new FakeLogs { [Worker] = "brokenword", [Second] = "goodword" };
        logs.Broken = Worker;
        using var store = Open();
        var indexer = Indexer(logs);

        indexer.Pass(store);
        indexer.Pass(store);

        Assert.Equal((0, 1), (Count(store, "brokenword"), Count(store, "goodword")));
        Assert.Equal(1, logs.Reads.Count(r => r == Worker)); // the same file is not read again
        Assert.Equal((1, 0), (store.Projects()[0].Done, store.Projects()[0].Left));
        logs.Broken = null;
        logs[Worker] = "fixedword";
        indexer.Pass(store);
        Assert.Equal(1, Count(store, "fixedword"));
    }

    [Fact]
    public async Task A_queue_pass_and_the_panel_do_not_wait_for_the_indexer()
    {
        new ServiceClient(clock: Clock).Register(Root);
        Task("csv-export", Sessions(Worker));
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var logs = new FakeLogs { [Worker] = "heldword" };
        logs.OnRead = () =>
        {
            inside.Set();
            release.Wait(TimeSpan.FromSeconds(60));
        };
        using var indexer = Indexer(logs);
        indexer.Start();
        Assert.True(inside.Wait(TimeSpan.FromSeconds(30)));
        var ticks = 0;
        var host = new ServiceHost(Seams with
        {
            Tick = _ =>
            {
                ticks++;
                return [];
            },
        });
        await using var app = PanelHost.Build("tok", 0, service: true, () => [Root], TimeProvider.System, host);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Add(LocalAuth.TokenHeader, "tok");

        host.Round(Time.Iso());
        var state = await client.GetStringAsync("/api/state");

        Assert.Equal(1, ticks);
        Assert.Contains("csv-export", state, StringComparison.Ordinal);
        Assert.False(release.IsSet);
        release.Set();
        host.ReleaseProjects();
        await app.StopAsync();
    }

    [Fact]
    public void Tasks_with_all_the_words_come_first_and_partial_ones_follow_only_when_these_are_few()
    {
        Task("in-chat", Sessions(Worker));
        Log(Worker, Row("text", "the csv file"), Row("text", "an export"));
        Task("in-title", new JsonObject { ["title"] = "csv export" });
        Task("half", new JsonObject { ["title"] = "csv import" });
        using var store = Open();
        var indexer = Indexer();
        indexer.Pass(store);

        var few = Find(store, "csv export").Tasks;
        Assert.Equal([("in-title", 2), ("in-chat", 2), ("half", 1)], few.Select(g => (g.Task, g.Found)));

        Task("third", new JsonObject { ["text"] = "export of csv" });
        indexer.Pass(store);
        Assert.DoesNotContain(Find(store, "csv export").Tasks, g => g.Task == "half");
    }

    [Fact]
    public void A_corrupt_index_is_moved_aside_and_a_newer_schema_is_left_alone()
    {
        var path = SearchStore.PathIn(Home);
        File.WriteAllText(path, "this is not a database, it only has the name of one");
        using (var store = Open())
        {
            Assert.True(File.Exists(path + ".bad"));
            Assert.Null(store.UpdatedAt());
        }

        using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA user_version=99;";
            cmd.ExecuteNonQuery();
        }

        var lines = new List<string>();
        Assert.Null(SearchStore.Open(Home, lines.Add));
        Assert.Contains("newer", Assert.Single(lines), StringComparison.Ordinal);
        Assert.True(File.Exists(path));
        Assert.Contains("aiflow update", Assert.Throws<AiflowError>(() => SearchStore.OpenRead(Home)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_imported_session_is_not_indexed_twice()
    {
        Task("csv-export", new JsonObject
        {
            ["sessions"] = new JsonObject
            {
                ["worker"] = new JsonArray(
                    new JsonObject { ["id"] = "short", ["session_id"] = "uuid-1", ["started_at"] = "2026-01-01T10:00:00Z" },
                    new JsonObject { ["id"] = Worker, ["session_id"] = "uuid-1", ["started_at"] = "2026-01-02T00:00:00Z" }),
            },
        });
        Env.Transcript("uuid-1.jsonl", """
            {"type":"assistant","timestamp":"2026-01-01T10:00:00Z","message":{"content":"beforeword"}}
            {"type":"assistant","timestamp":"2026-01-02T10:00:01Z","message":{"content":"afterword"}}

            """);
        Backdate(Path.Combine(Env.ClaudeDir, "projects", "C--repo", "uuid-1.jsonl"));
        Log(Worker, Row("text", "afterword"));
        using var store = Open();

        Pass(store);

        Assert.Equal(1, Count(store, "beforeword"));
        Assert.Equal($"{Worker}:1", Assert.Single(Assert.Single(Find(store, "afterword").Tasks).Hits).Ref);
    }

    private static string User(string source, string text) =>
        $$"""{"v":1,"seq":1,"at":"2026-01-02T10:00:00Z","turn":1,"kind":"user","source":"{{source}}","text":"{{text}}"}""";

    private static string Row(string kind, string text) =>
        $$"""{"v":1,"seq":1,"at":"2026-01-02T10:00:10Z","turn":1,"kind":"{{kind}}","name":"{{text}}","text":"{{text}}"}""";

    private static JsonObject Sessions(params string[] ids) => new()
    {
        ["sessions"] = new JsonObject { ["worker"] = new JsonArray([.. ids.Select((id, i) => new JsonObject { ["id"] = id, ["started_at"] = $"2026-01-0{i + 1}T00:00:00Z" })]) },
    };

    private static void Log(string sid, params string[] lines)
    {
        var path = HostedSessions.EventLog(sid);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join('\n', lines) + "\n");
        Backdate(path);
    }

    private static void Backdate(string path)
    {
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        Transcripts.ForgetCaches();
    }

    private static SearchFound Find(SearchStore store, string query) =>
        SearchQuery.Find(store, SearchText.Terms(query), new SearchScope(null), 10);

    private static int Count(SearchStore store, string query)
    {
        var found = Find(store, query);
        return found.Tasks.Count + found.Chats.Count;
    }

    private void Task(string tid, JsonObject fields)
    {
        var t = new JsonObject { ["id"] = tid, ["title"] = "Something", ["text"] = "Do it", ["created_at"] = "2026-01-01T00:00:00Z", ["state"] = "in_progress" };
        foreach (var (key, value) in fields)
        {
            t[key] = value?.DeepClone();
        }

        Store.SaveTask(t);
    }

    private SearchStore Open() => SearchStore.Open(Home, LogText.WriteLine) ?? throw new InvalidOperationException(LogText.ToString());

    private SearchIndexer Indexer(IChatLogs? logs = null) => new(() => SearchStore.Open(Home, LogText.WriteLine), () => _roots, LogText.WriteLine, _now, logs);

    // a pass of a fresh process
    private void Pass(SearchStore store) => Assert.True(Indexer().Pass(store));

    // sessions of one message each
    private sealed class FakeLogs : Dictionary<string, string>, IChatLogs
    {
        public Func<DateTimeOffset> Written { get; set; } = () => DateTimeOffset.UnixEpoch;

        public string? Broken { get; set; }

        public Action? OnRead { get; set; }

        public List<string> Reads { get; } = [];

        public (string Key, DateTimeOffset Written)? State(string sessionId) =>
            TryGetValue(sessionId, out var text) ? (text + Written().Ticks, Written()) : null;

        public IReadOnlyList<ChatMessage> Messages(string sessionId, bool coordinator, CancellationToken stop)
        {
            Reads.Add(sessionId);
            OnRead?.Invoke();
            return sessionId == Broken ? throw new IOException("unreadable") : [new ChatMessage(1, "2026-01-02T10:00:00Z", ChatAuthor.Agent, this[sessionId])];
        }
    }
}
