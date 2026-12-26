using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;

namespace Aiflow.Server.Tests.Local;

/// <summary>The builds of the panel state shared by the open pages, and the changes that each page gets.</summary>
public sealed class StateFeedTests
{
    private const string Board =
        """
        {"now": "1", "limits": {"warn": 90}, "old": true, "projects": [
          {"key": "a", "name": "A", "hint": "x", "tasks": [{"id": "1", "state": "new"}, {"id": "2", "state": "new"}, {"id": "3", "state": "new"}]},
          {"key": "b", "name": "B", "tasks": []}]}
        """;

    /// <summary>A feed that builds <see cref="State"/>; it starts no build by its timer unless a test sets the interval.</summary>
    private sealed class Source
    {
        private int _builds;

        public Source() => Feed = new StateFeed(BuildAsync, Changes)
        {
            Interval = TimeSpan.FromHours(1),
            HiddenInterval = TimeSpan.FromHours(1),
            LoadingInterval = TimeSpan.FromHours(1),
        };

        public ChangeFeed Changes { get; } = new();

        public StateFeed Feed { get; }

        public string State { get; set; } = Board;

        public Exception? Failure { get; set; }

        /// <summary>A build ends only after this.</summary>
        public Task Gate { get; set; } = Task.CompletedTask;

        public int Builds => Volatile.Read(ref _builds);

        private async Task<JsonObject> BuildAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _builds);
            var (state, failure) = (State, Failure);
            await Gate.WaitAsync(ct);
            return failure is null ? JsonNode.Parse(state)!.AsObject() : throw failure;
        }
    }

    /// <summary>A page: the messages it gets one by one, and the state they add up to.</summary>
    private sealed class Page(StateSubscriber subscriber)
    {
        private readonly Queue<JsonObject> _messages = new();

        public JsonObject State { get; private set; } = [];

        public async Task<JsonObject> NextAsync()
        {
            if (_messages.Count == 0)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                foreach (var bytes in await subscriber.NextAsync(timeout.Token))
                {
                    _messages.Enqueue(JsonNode.Parse(bytes)!.AsObject());
                }
            }

            var message = _messages.Dequeue();
            State = Type(message) switch
            {
                "state" => message["state"]!.DeepClone().AsObject(),
                "patch" => Applied(State, message),
                _ => State,
            };
            return message;
        }
    }

    private static string Type(JsonObject message) => JsonRead.Str(message["type"]);

    // the patch by the rules of the protocol
    private static JsonObject Applied(JsonObject state, JsonObject patch)
    {
        var next = WithFields(state, patch);
        var projects = Rows(next["projects"]!, "key");
        foreach (var change in patch["projects"]!.AsArray().Select(p => p!.AsObject()))
        {
            var key = JsonRead.Str(change["key"]);
            var project = WithFields(projects.GetValueOrDefault(key) ?? [], change);
            if (change.ContainsKey("tasks") || change.ContainsKey("order"))
            {
                var tasks = Rows(project["tasks"]!, "id");
                foreach (var row in change["tasks"]?.AsArray() ?? [])
                {
                    tasks[JsonRead.Str(row!["id"])] = row.DeepClone().AsObject();
                }

                project["tasks"] = List(tasks, change["order"]);
            }

            projects[key] = project;
        }

        next["projects"] = List(projects, patch["order"]);
        return next;
    }

    private static JsonObject WithFields(JsonObject row, JsonObject change)
    {
        var next = row.DeepClone().AsObject();
        foreach (var (name, value) in change["set"]?.AsObject() ?? [])
        {
            next[name] = value?.DeepClone();
        }

        foreach (var name in change["unset"]?.AsArray() ?? [])
        {
            next.Remove(JsonRead.Str(name));
        }

        return next;
    }

    private static Dictionary<string, JsonObject> Rows(JsonNode list, string name) =>
        list.AsArray().ToDictionary(r => JsonRead.Str(r![name]), r => r!.DeepClone().AsObject());

    private static JsonArray List(Dictionary<string, JsonObject> rows, JsonNode? order) =>
        [.. (order?.AsArray().Select(k => JsonRead.Str(k)) ?? rows.Keys).Select(k => rows[k].DeepClone())];

    private static async Task<(Page Page, StateSubscriber Subscriber)> OpenAsync(Source source)
    {
        var subscriber = source.Feed.Subscribe(visible: true);
        var page = new Page(subscriber);
        Assert.Equal("state", Type(await page.NextAsync()));
        return (page, subscriber);
    }

    public static TheoryData<string, string> Changes => new()
    {
        { "nothing", Board },
        { "a field of the state", Board.Replace("\"now\": \"1\"", "\"now\": \"2\"", StringComparison.Ordinal) },
        { "a removed field of the state", Board.Replace("\"old\": true, ", "", StringComparison.Ordinal) },
        { "a field that becomes null", Board.Replace("{\"warn\": 90}", "null", StringComparison.Ordinal) },
        { "a changed task", Board.Replace("\"id\": \"2\", \"state\": \"new\"", "\"id\": \"2\", \"state\": \"done\"", StringComparison.Ordinal) },
        { "a removed task", Board.Replace("{\"id\": \"2\", \"state\": \"new\"}, ", "", StringComparison.Ordinal) },
        { "a new first task", Board.Replace("[{\"id\": \"1\"", "[{\"id\": \"0\"}, {\"id\": \"1\"", StringComparison.Ordinal) },
        { "another order of the tasks", Board.Replace("\"id\": \"1\"", "\"id\": \"x\"", StringComparison.Ordinal)
            .Replace("\"id\": \"3\"", "\"id\": \"1\"", StringComparison.Ordinal).Replace("\"id\": \"x\"", "\"id\": \"3\"", StringComparison.Ordinal) },
        { "a removed field of a project", Board.Replace(", \"hint\": \"x\"", "", StringComparison.Ordinal) },
        { "a project whose tasks went away", Board.Replace(", \"tasks\": []", "", StringComparison.Ordinal) },
        { "a new project", Board.Replace("\"tasks\": []}", "\"tasks\": []}, {\"key\": \"c\", \"tasks\": [{\"id\": \"9\"}]}", StringComparison.Ordinal) },
        { "a removed project", """{"now": "1", "limits": {"warn": 90}, "old": true, "projects": [{"key": "b", "name": "B", "tasks": []}]}""" },
        { "another order of the projects", """{"now": "1", "projects": [{"key": "b", "name": "B", "tasks": []}, {"key": "a", "tasks": []}]}""" },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task A_page_gets_the_full_state_once_and_then_a_patch_that_gives_the_same(string what, string next)
    {
        var source = new Source();
        var (page, subscriber) = await OpenAsync(source);
        using var _ = subscriber;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Board), page.State));

        source.State = next;
        source.Changes.Changed();
        var patch = await page.NextAsync();

        Assert.Equal("patch", Type(patch));
        Assert.Equal(JsonRead.Int(patch["from"]) + 1, JsonRead.Int(patch["rev"]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(next), page.State), what);
    }

    [Fact]
    public async Task A_patch_has_only_the_changed_rows()
    {
        var source = new Source();
        var (page, subscriber) = await OpenAsync(source);
        using var _ = subscriber;

        source.State = Board.Replace("\"id\": \"2\", \"state\": \"new\"", "\"id\": \"2\", \"state\": \"done\"", StringComparison.Ordinal);
        source.Changes.Changed();
        var patch = await page.NextAsync();

        Assert.False(patch.ContainsKey("set") || patch.ContainsKey("unset") || patch.ContainsKey("order"));
        Assert.Equal("""[{"key":"a","tasks":[{"id":"2","state":"done"}]}]""", patch["projects"]!.ToJsonString());
    }

    [Fact]
    public async Task Rows_without_unique_names_are_sent_as_the_full_state()
    {
        var source = new Source();
        var (page, subscriber) = await OpenAsync(source);
        using var _ = subscriber;

        source.State = Board.Replace("\"id\": \"2\"", "\"id\": \"1\"", StringComparison.Ordinal);
        source.Changes.Changed();

        Assert.Equal("state", Type(await page.NextAsync()));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(source.State), page.State));
    }

    [Fact]
    public async Task A_page_that_missed_a_revision_gets_the_full_state()
    {
        var source = new Source();
        var (fast, first) = await OpenAsync(source);
        var (slow, second) = await OpenAsync(source);
        await fast.NextAsync(); // the build for the second page
        using var _ = first;
        using var __ = second;

        foreach (var now in new[] { "2", "3" })
        {
            source.State = Board.Replace("\"now\": \"1\"", $"\"now\": \"{now}\"", StringComparison.Ordinal);
            source.Changes.Changed();
            Assert.Equal("patch", Type(await fast.NextAsync()));
        }

        Assert.Equal("state", Type(await slow.NextAsync()));
        Assert.Equal("3", JsonRead.Str(slow.State["now"]));
        Assert.True(JsonNode.DeepEquals(fast.State, slow.State));
    }

    [Fact]
    public async Task What_is_asked_during_a_build_shares_the_next_one()
    {
        var source = new Source();
        var (page, subscriber) = await OpenAsync(source);
        using var _ = subscriber;
        var gate = new TaskCompletionSource();
        source.Gate = gate.Task;
        subscriber.Refresh(1);
        await Until(() => source.Builds == 2);

        source.State = Board.Replace("\"now\": \"1\"", "\"now\": \"2\"", StringComparison.Ordinal);
        source.Changes.Changed();
        subscriber.Refresh(2);
        subscriber.Refresh(3);
        source.Gate = Task.CompletedTask;
        gate.SetResult();

        var seen = new List<string>();
        while (seen.Count < 5)
        {
            var message = await page.NextAsync();
            seen.Add($"{Type(message)} {JsonRead.Int(message["id"])}".TrimEnd());
        }

        // a refresh is answered by a build that started after it, never by the one that ran then
        Assert.Equal(["patch", "refreshed 1", "patch", "refreshed 2", "refreshed 3"], seen);
        Assert.Equal("2", JsonRead.Str(page.State["now"]));
        Assert.Equal(3, source.Builds);
    }

    [Fact]
    public async Task Without_pages_nothing_is_built_and_the_next_page_starts_with_the_full_state()
    {
        var source = new Source();
        source.Changes.Changed();
        await Task.Delay(100);
        Assert.Equal(0, source.Builds);

        var (_, subscriber) = await OpenAsync(source);
        subscriber.Dispose();
        source.Changes.Changed();
        await Task.Delay(100);
        Assert.Equal(1, source.Builds);

        var (page, next) = await OpenAsync(source);
        using var _ = next;
        Assert.Equal(2, source.Builds);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Board), page.State));
    }

    [Fact]
    public async Task A_failed_build_answers_what_asked_for_it_and_the_next_one_goes_on()
    {
        var source = new Source();
        var (page, subscriber) = await OpenAsync(source);
        using var _ = subscriber;

        source.Failure = new InvalidOperationException("a broken file");
        subscriber.Refresh(1);
        var error = await page.NextAsync();
        source.Failure = null;
        subscriber.Refresh(2);

        Assert.Equal(("error", "a broken file"), (Type(error), JsonRead.Str(error["message"])));
        Assert.Equal("patch", Type(await page.NextAsync()));
        Assert.Equal(2, JsonRead.Int((await page.NextAsync())["id"]));
    }

    [Fact]
    public async Task Hidden_pages_are_built_for_rarely_until_one_is_shown()
    {
        var source = new Source();
        source.Feed.Interval = TimeSpan.FromMilliseconds(20);
        using var subscriber = source.Feed.Subscribe(visible: false);
        await Until(() => source.Builds == 1);
        await Task.Delay(200);
        Assert.Equal(1, source.Builds);

        subscriber.Show(true);

        await Until(() => source.Builds > 3);
    }

    [Fact]
    public async Task While_the_sessions_are_loading_the_next_build_comes_soon()
    {
        var source = new Source { State = Board.Replace("\"hint\": \"x\"", "\"sessions_loading\": true", StringComparison.Ordinal) };
        source.Feed.LoadingInterval = TimeSpan.FromMilliseconds(20);
        using var subscriber = source.Feed.Subscribe(visible: true);
        await Until(() => source.Builds > 2);

        source.State = Board;
        await Task.Delay(200);
        var builds = source.Builds;
        await Task.Delay(200);

        Assert.Equal(builds, source.Builds);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
    }
}
