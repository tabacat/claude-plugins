using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service;
using Aiflow.Service.Search;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using Microsoft.Data.Sqlite;

namespace Aiflow.Tests;

/// <summary><c>aiflow search</c>: the scope, the output and the states of the index.</summary>
public sealed class SearchCommandTests : CliCase
{
    private const string Worker = "claude-00000001";

    private readonly string _lib;

    public SearchCommandTests()
        : base("en")
    {
        _lib = Path.Combine(Tmp, "lib");
        Directory.CreateDirectory(Path.Combine(_lib, ".aiflow"));
        AiflowJson.Write(Path.Combine(_lib, ".aiflow", "config.json"), new JsonObject());
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "projects.json"), new JsonObject
        {
            ["projects"] = new JsonArray(new JsonObject { ["root"] = Root }, new JsonObject { ["root"] = _lib }),
        });
        Links = new FixedLinks(Base);
        SeamsTime = new UtcClock();
    }

    [Fact]
    public void A_task_is_found_by_its_chat_and_shown_with_its_facts()
    {
        Export();
        RepoUrls.Save(Root, "https://github.com/acme/webshop");
        Index();

        var (code, stdout, stderr) = Run("search", "separator", "tab");

        Assert.Equal((0, string.Empty), (code, stderr));
        var lines = stdout.Split('\n');
        Assert.Equal($"1. [csv-export]({PanelLinks.TaskOpenUrl(PanelLinks.ProjectKey(Root), "csv-export", Base, app: false)}) — Export to CSV", lines[0]);
        Assert.Equal("   merged · created 2026-01-01 · finished 2026-01-05 · [PR #12](https://github.com/acme/webshop/pull/12)", lines[1]);
        Assert.Equal($"   - 2026-01-02 10:00 worker, person [{Worker}:1]: The separator must be a tab", lines[2]);
        Assert.StartsWith("Index updated 20", lines[^2], StringComparison.Ordinal);
        Assert.Equal(0, Claude.LaunchCalls);
        Assert.Empty(Gh.Calls);
        Assert.Empty(Runner.Calls);
    }

    [Fact]
    public void The_search_reads_no_session_log()
    {
        Export();
        Index();
        var before = Run("search", "separator").Out;

        File.WriteAllText(HostedSessions.EventLog(Worker), "\0\0 not a log");
        using (new FileStream(HostedSessions.EventLog(Worker), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(before, Run("search", "separator").Out);
        }
    }

    [Fact]
    public void The_header_is_read_live_and_a_missing_task_shows_the_dates_of_its_messages()
    {
        Export();
        Index();
        Patch("csv-export", new JsonObject { ["title"] = "A new title", ["state"] = "in_review" });
        var changed = Run("search", "separator").Out;
        Assert.Contains("A new title", changed, StringComparison.Ordinal);
        Assert.Contains("in review · created 2026-01-01 · PR #12", changed, StringComparison.Ordinal);

        Directory.Delete(Path.Combine(Store.Runs, "csv-export"), recursive: true);

        Assert.Contains("the task is gone; messages from 2026-01-02 to 2026-01-02", Run("search", "separator").Out, StringComparison.Ordinal);
    }

    [Fact]
    public void The_options_choose_the_project_the_task_and_the_days()
    {
        Export();
        Add("shared", new JsonObject { ["title"] = "Shared separator", ["created_at"] = "2020-01-01T00:00:00Z" }, new Store(_lib));
        Index();

        Assert.Equal(["csv-export"], Ids("search", "separator"));
        Assert.Equal(["shared"], Ids("search", "separator", "--project", "lib"));
        Assert.Equal(["csv-export", "shared"], Ids("search", "separator", "--all").Order());
        Assert.Contains("[lib/shared](", Run("search", "separator", "--all").Out, StringComparison.Ordinal);
        Assert.Equal(["shared"], Ids("search", "separator", "--task", "lib/shared"));
        Assert.Empty(Ids("search", "separator", "--task", "other"));
        Assert.Equal(["csv-export"], Ids("search", "separator", "--all", "--days", "3650").Where(id => id != "shared"));
        Assert.Empty(Ids("search", "separator", "--project", "lib", "--days", "30"));
        Assert.Single(Ids("search", "separator", "--all", "--limit", "1"));
        Assert.Contains("the service has no project shop; it has: lib, repo", Run("search", "separator", "--project", "shop").Err, StringComparison.Ordinal);
        Assert.Equal(1, Run("search", "separator", "--project", "lib", "--all").Code);
        Assert.Equal(1, Run("search", "separator", "--days", "0").Code);
    }

    [Fact]
    public void Outside_a_repository_the_scope_must_be_named()
    {
        Export();
        Index();
        RepoRoot = () => throw new AiflowError("not a git repository");

        var (code, _, stderr) = Run("search", "separator");

        Assert.Equal(1, code);
        Assert.Contains("--project NAME, --all or --task <project>/<id>", stderr, StringComparison.Ordinal);
        Assert.Equal(1, Run("search", "separator", "--task", "csv-export").Code);
        foreach (var scope in (string[][])[["--all"], ["--project", "repo"], ["--task", "repo/csv-export"]])
        {
            Assert.Equal(["csv-export"], Ids(["search", "separator", .. scope]));
        }

        Assert.Contains(">>> ", Run("search", "--around", $"{Worker}:1").Out, StringComparison.Ordinal);
    }

    [Fact]
    public void The_messages_around_a_hit_stay_in_their_order()
    {
        Export();
        Index();

        var (code, stdout, _) = Run("search", "--around", $"[{Worker}:2]");

        Assert.Equal(0, code);
        Assert.Contains($">>> 2026-01-02 10:01 worker, agent [{Worker}:2]:\nDone, a tab", stdout, StringComparison.Ordinal);
        Assert.True(stdout.IndexOf("The separator must", StringComparison.Ordinal) < stdout.IndexOf("Done, a tab", StringComparison.Ordinal));
        var json = (JsonObject)JsonNode.Parse(Run("search", "--around", $"{Worker}:2", "--json").Out)!;
        Assert.Equal(2, ((JsonArray)json["messages"]!).Count);
        Assert.Contains("there is no message", Run("search", "--around", "nope").Err, StringComparison.Ordinal);
        Assert.Equal(1, Run("search", "word", "--around", $"{Worker}:2").Code);
    }

    [Fact]
    public void No_output_is_longer_than_the_limit()
    {
        var words = string.Join(' ', Enumerable.Repeat("everything matches here \\\"quoted\\\"", 700));
        for (var i = 0; i < 60; i++)
        {
            var sid = $"claude-{i:x8}";
            Add($"task-{i}", new JsonObject { ["title"] = new string('t', 500), ["sessions"] = SessionsOf(sid) });
            Log(sid, [.. Enumerable.Range(0, 8).Select(n => Row($"2026-01-02T10:0{n}:00Z", "text", words))]);
            Usage.TrackCoordinator(Store, $"claude-{i + 100:x8}", $"claude-{i + 100:x8}");
            Log($"claude-{i + 100:x8}", Row("2026-01-02T10:00:00Z", "text", words));
        }

        Index();

        foreach (var args in (string[][])[["everything"], ["everything", "--limit", "1000"], ["--around", "claude-00000003:4"], ["everything", .. Enumerable.Repeat("word", 4000)]])
        {
            var text = Run(["search", .. args]);
            Assert.Equal(0, text.Code);
            Assert.InRange(text.Out.Length, 500, SearchOutput.MaxLength);
            Assert.Contains("Index updated", text.Out, StringComparison.Ordinal);
            var json = Run(["search", .. args, "--json"]).Out;
            Assert.InRange(json.Length, 500, SearchOutput.MaxLength);
            Assert.NotNull(JsonNode.Parse(json));
        }

        Assert.Contains("More tasks: ", Run("search", "everything").Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Query_syntax_is_plain_text_and_an_empty_query_is_an_error()
    {
        Export();
        Index();

        foreach (var query in (string[])["separator*", "sep\"arator", "NEAR(separator)", "tab -separator", "body:separator", "(separator OR", "'separator'"])
        {
            Assert.Equal((query, 0), (query, Run("search", query, "--json").Code));
        }

        Assert.Equal(["csv-export"], Ids("search", "tab -separator")); // no exclusion
        Assert.Equal(["csv-export"], Ids("search", "(separator)*"));
        Assert.Equal(["csv-export"], Ids("search", "\"must be a tab\""));
        Assert.Contains("example: aiflow search csv export", Run("search", "a", "?").Err, StringComparison.Ordinal);
        Assert.Equal(1, Run("search").Code);
    }

    [Fact]
    public void Without_an_index_or_during_the_first_fill_the_output_says_what_is_left()
    {
        Export();

        var none = Run("search", "separator");

        Assert.Equal(0, none.Code);
        Assert.Contains("There is no search index yet", none.Out, StringComparison.Ordinal);
        Assert.Contains("sessions done 0, left 1", none.Out, StringComparison.Ordinal);
        Assert.False(File.Exists(SearchStore.PathIn(Env.AiflowHome))); // the command creates nothing

        Index();
        using (var store = SearchStore.Open(Env.AiflowHome, _ => { })!)
        {
            store.SetProject(store.Projects().Single(p => p.Name == "repo") with { Left = 3 });
        }

        var filling = Run("search", "absentword").Out;
        Assert.Contains("Not in the part of the index that is ready", filling, StringComparison.Ordinal);
        Assert.Contains("sessions done 1, left 3", filling, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing found", filling, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_found_names_the_reach_of_the_index()
    {
        Export();
        Index();

        var (code, stdout, _) = Run("search", "absentword");

        Assert.Equal(0, code);
        Assert.StartsWith("Nothing found: absentword\nSessions in the index: 1, messages from 20", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void An_index_that_cannot_be_used_is_an_error()
    {
        var path = SearchStore.PathIn(Env.AiflowHome);
        File.WriteAllText(path, "this is not a database, it only has the name of one");
        var broken = Run("search", "word");
        Assert.Equal(1, broken.Code);
        Assert.Contains("cannot be read", broken.Err, StringComparison.Ordinal);
        Assert.Equal("this is not a database, it only has the name of one", File.ReadAllText(path));

        File.Delete(path);
        using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA user_version=99;";
            cmd.ExecuteNonQuery();
        }

        Assert.Contains("run aiflow update", Run("search", "word").Err, StringComparison.Ordinal);
    }

    [Fact]
    public void The_command_is_allowed_in_a_new_project() =>
        Assert.Contains("\"Bash(aiflow search:*)\"", AppFiles.Text("templates/settings.json"), StringComparison.Ordinal);

    private static JsonObject SessionsOf(string sid) => new()
    {
        ["worker"] = new JsonArray(new JsonObject { ["id"] = sid, ["started_at"] = "2026-01-02T09:00:00Z" }),
    };

    private static string Row(string at, string kind, string text) =>
        $$"""{"v":1,"seq":1,"at":"{{at}}","turn":1,"kind":"{{kind}}","source":"panel","text":"{{text}}"}""";

    private static void Log(string sid, params string[] lines)
    {
        var path = HostedSessions.EventLog(sid);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join('\n', lines) + "\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
    }

    // a merged task whose worker chat has the decision
    private void Export()
    {
        Add("csv-export", new JsonObject
        {
            ["title"] = "Export to CSV",
            ["created_at"] = "2026-01-01T00:00:00Z",
            ["state"] = "merged",
            ["pr"] = 12,
            ["history"] = new JsonArray(new JsonObject { ["at"] = "2026-01-05T08:00:00Z", ["from"] = "in_review", ["to"] = "merged" }),
            ["sessions"] = SessionsOf(Worker),
        });
        Log(Worker, Row("2026-01-02T10:00:00Z", "user", "The separator must be a tab"), Row("2026-01-02T10:01:00Z", "text", "Done, a tab"));
    }

    // what the service does in the background
    private void Index()
    {
        using var store = SearchStore.Open(Env.AiflowHome, _ => { })!;
        using var indexer = new SearchIndexer(() => null, ServiceClient.RegisteredRoots, line => throw new InvalidOperationException(line));
        while (!indexer.Pass(store))
        {
        }
    }

    private List<string> Ids(params string[] args)
    {
        var (code, stdout, stderr) = Run([.. args, "--json"]);
        Assert.Equal((0, string.Empty), (code, stderr));
        return [.. ((JsonArray)JsonNode.Parse(stdout)!["tasks"]!).Select(t => JsonRead.Str(t!["id"]))];
    }

    private sealed class FixedLinks(string url) : IPanelLinks
    {
        public string PanelUrl() => url;

        public bool ProtocolRegistered() => false;
    }

    private sealed class UtcClock : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
