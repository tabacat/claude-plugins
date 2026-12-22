using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service;
using Aiflow.Service.Mcp;
using Aiflow.View;

namespace Aiflow.Tests;

/// <summary>
/// The MCP server of the Claude app (<c>McpServer</c> of <c>test_dispatcher.py</c> and the added scenarios): the
/// protocol, the two tools, the stdio loop, the data source and <c>aiflow mcp</c>. Russian texts.
/// </summary>
public sealed class McpServerTests : CliCase
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private readonly FixedClock _clock = new(Now);
    private List<JsonObject> _projects = [];
    private Exception? _failure;

    private McpServer Server => new(new FakeProjects(() => _failure is null ? _projects : throw _failure), _clock);

    [Fact]
    public void HandshakeToolsAndTheUiResource()
    {
        var server = Server;
        Assert.Equal("2025-06-18", Result(server, "initialize", new JsonObject { ["protocolVersion"] = "2025-06-18" })["protocolVersion"]!.GetValue<string>());
        Assert.Equal("2025-11-25", Result(server, "initialize", new JsonObject { ["protocolVersion"] = "1999-01-01" })["protocolVersion"]!.GetValue<string>());
        Assert.Equal("2025-11-25", Result(server, "initialize")["protocolVersion"]!.GetValue<string>());
        Assert.Equal(-32601, Ask(server, "server/discover")["error"]!["code"]!.GetValue<int>());
        Assert.Null(server.Handle(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }));
        Assert.Null(server.Handle(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = null, ["method"] = "ping" }));
        var tools = (JsonArray)Result(server, "tools/list")["tools"]!;
        Assert.Equal(["aiflow_tasks", "aiflow_usage"], tools.Select(t => t!["name"]!.GetValue<string>()));
        Assert.Equal(["Задачи aiflow", "Расход токенов aiflow"], tools.Select(t => t!["title"]!.GetValue<string>()));
        foreach (var tool in tools)
        {
            Assert.Equal(McpServer.AppUri, tool!["_meta"]!["ui"]!["resourceUri"]!.GetValue<string>());
            Assert.Equal(McpServer.AppUri, tool["_meta"]!["ui/resourceUri"]!.GetValue<string>());
            Assert.True(tool["annotations"]!["readOnlyHint"]!.GetValue<bool>());
            Assert.Equal("object", tool["inputSchema"]!["type"]!.GetValue<string>());
        }

        var page = (JsonObject)Result(server, "resources/read", new JsonObject { ["uri"] = McpServer.AppUri })["contents"]![0]!;
        Assert.Equal("text/html;profile=mcp-app", page["mimeType"]!.GetValue<string>());
        Assert.True(page["_meta"]!["ui"]!["prefersBorder"]!.GetValue<bool>());
        Assert.Contains("ui/initialize", page["text"]!.GetValue<string>());
        Assert.Equal(-32002, Ask(server, "resources/read", new JsonObject { ["uri"] = "ui://other" })["error"]!["code"]!.GetValue<int>());
        Assert.Equal(McpServer.AppUri, Result(server, "resources/list")["resources"]![0]!["uri"]!.GetValue<string>());
        Assert.Equal(BuildInfo.Current, Result(server, "initialize")["serverInfo"]!["version"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("null", 14)]
    [InlineData("0", 14)]
    [InlineData("false", 14)]
    [InlineData("\"\"", 14)]
    [InlineData("\"7\"", 7)]
    [InlineData("7.9", 7)]
    [InlineData("true", 1)]
    [InlineData("500", 90)]
    [InlineData("-5", 1)]
    [InlineData("\"x\"", 14)]
    [InlineData("[1]", 14)]
    public void DaysOfAnyJsonKindBecomeANumberInTheAllowedRange(string days, int expected)
    {
        var args = new JsonObject { ["days"] = AiflowJson.Parse(days) };
        var data = (JsonObject)Server.CallTool("aiflow_usage", args)["structuredContent"]!;
        Assert.Equal(expected, data["days"]!.GetValue<int>());
    }

    [Fact]
    public void TasksToolFiltersByProjectAndReturnsTheBoard()
    {
        Add("a");
        var state = ViewState.BuildState(Store, clock: _clock, links: NoPanel.Instance);
        state["key"] = "k1";
        state["name"] = "demo";
        _projects = [state];
        var server = Server;
        var res = server.CallTool("aiflow_tasks", new JsonObject { ["project"] = "DEM" });
        Assert.Contains("demo: 1 in work", res["content"]![0]!["text"]!.GetValue<string>());
        var board = (JsonObject)res["structuredContent"]!;
        Assert.Equal("tasks", board["view"]!.GetValue<string>());
        Assert.Equal("active", board["scope"]!.GetValue<string>());
        Assert.Equal("ru", board["lang"]!.GetValue<string>());
        Assert.Equal("2026-12-14T12:00:00+00:00", board["generated"]!.GetValue<string>());
        Assert.Equal("a", board["projects"]![0]!["tasks"]![0]!["id"]!.GetValue<string>());
        Assert.Null(res["isError"]);

        var none = (JsonObject)server.CallTool("aiflow_tasks", new JsonObject { ["project"] = "zzz" })["structuredContent"]!;
        Assert.Empty((JsonArray)none["projects"]!);
        Assert.True(server.CallTool("nope", [])["isError"]!.GetValue<bool>());
        Assert.Equal("unknown tool: nope", server.CallTool("nope", [])["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void ProjectIsPickedByExactNameOrKeyBeforeAPart()
    {
        _projects = [Proj("web", []), Proj("webshop", [])];
        _projects[1]["key"] = "abc";
        Assert.Equal(["web"], Names(Board(new JsonObject { ["project"] = "WEB" })));
        Assert.Equal(["webshop"], Names(Board(new JsonObject { ["project"] = "abc" })));
        Assert.Equal(["web", "webshop"], Names(Board(new JsonObject { ["project"] = "we" })));
        Assert.Equal(["web", "webshop"], Names(Board([])));
        Assert.Empty(Names(Board(new JsonObject { ["project"] = "none" })));
        var text = Server.CallTool("aiflow_tasks", new JsonObject { ["project"] = "none" })["content"]![0]!["text"]!.GetValue<string>();
        Assert.Equal("No such project in aiflow.", text);
    }

    [Fact]
    public void FailingLoaderIsAnErrorResult()
    {
        _failure = new InvalidOperationException("disk is gone");
        var res = Server.CallTool("aiflow_tasks", []);
        Assert.True(res["isError"]!.GetValue<bool>());
        Assert.Equal("aiflow: disk is gone", res["content"]![0]!["text"]!.GetValue<string>());
        Assert.True(Server.CallTool("aiflow_usage", [])["isError"]!.GetValue<bool>());
    }

    [Fact]
    public void ActiveScopeHidesAnOldFinishedTaskAndAllKeepsIt()
    {
        _projects =
        [
            Proj("demo",
            [
                Item("work", "in_progress", Before(30)),
                Item("fresh", "merged", Before(60)),
                Item("old", "merged", Before(60 * 48)),
            ]),
        ];
        var active = Board([]);
        Assert.Equal(["work", "fresh"], TaskIds(active));
        Assert.Equal(3, active["projects"]![0]!["total"]!.GetValue<int>());
        Assert.Equal(1, active["projects"]![0]!["hidden"]!.GetValue<int>());
        var all = Board(new JsonObject { ["scope"] = "all" });
        Assert.Equal(["work", "fresh", "old"], TaskIds(all));
        Assert.Equal("all", all["scope"]!.GetValue<string>());
        Assert.Equal(0, all["projects"]![0]!["hidden"]!.GetValue<int>());
    }

    [Fact]
    public void ActiveTasksComeFirstNewestFirst()
    {
        _projects =
        [
            Proj("demo",
            [
                Item("done", "done", Before(5)),
                Item("older", "in_progress", Before(50)),
                Item("newer", "in_progress", Before(10)),
                Item("untimed", "in_progress", null),
            ]),
        ];
        Assert.Equal(["newer", "older", "untimed", "done"], TaskIds(Board([])));
    }

    [Fact]
    public void ATaskWithoutATimeIsAsOldAsTheClockSaysAndFinishedOnesAreHidden()
    {
        _projects = [Proj("demo", [Item("gone", "merged", null), Item("busy", "queued", null)])];
        Assert.Equal(["busy"], TaskIds(Board([])));
    }

    [Fact]
    public void BoardIsLimitedToSixtyTasks()
    {
        _projects = [Proj("demo", [.. Enumerable.Range(0, 70).Select(i => Item($"t{i}", "in_progress", Before(i)))])];
        var board = Board([]);
        var project = board["projects"]![0]!;
        Assert.Equal(McpServer.MaxTasks, ((JsonArray)project["tasks"]!).Count);
        Assert.Equal(70, project["total"]!.GetValue<int>());
        Assert.Equal(10, project["hidden"]!.GetValue<int>());
    }

    [Fact]
    public void TextNamesWhatWaitsAndThePausedQueue()
    {
        var waiting = Item("ask", "waiting", Before(1));
        waiting["needs"] = "approve the plan";
        waiting["pr"] = 12;
        waiting["label"] = "plan";
        var project = Proj("demo", [waiting]);
        project["paused"] = true;
        _projects = [project];
        var text = Server.CallTool("aiflow_tasks", [])["content"]![0]!["text"]!.GetValue<string>();
        Assert.Equal(
            "demo: 1 in work, 1 wait for the user, 1 tasks in total (queue paused)\n  - ask [plan] PR #12 — waits: approve the plan",
            text);
        var row = (JsonObject)Board([])["projects"]![0]!["tasks"]![0]!;
        Assert.Equal("approve the plan", row["needs"]!.GetValue<string>());
        Assert.Null(row["state_at"]);
    }

    [Fact]
    public void UsageToolSumsCostByDayAndModel()
    {
        _projects =
        [
            Proj("demo",
            [
                Spent("a", 3.0, 30, Before(1), Usage("claude-opus-5-5", 1, 2, 20, 7, 2.5), Usage("opencode-go/deepseek", 0, 0, 0, 0, 0.5)),
                Spent("old", 9.0, 1, "2020-01-01T00:00:00+00:00", Usage("claude-sonnet-5-5", 0, 0, 0, 0, 9.0)),
            ]),
        ];
        var use = (JsonObject)Server.CallTool("aiflow_usage", new JsonObject { ["days"] = 7 })["structuredContent"]!;
        Assert.Equal("usage", use["view"]!.GetValue<string>());
        Assert.Equal(3.0, use["total"]!.GetValue<double>());
        Assert.Equal(["Opus", "Ревьюер"], use["models"]!.AsArray().Select(m => m!.GetValue<string>()));
        var day = (JsonObject)use["by_day"]![0]!;
        Assert.Equal(("2026-12-14", 2.5, 0.5), (day["day"]!.GetValue<string>(), day["Opus"]!.GetValue<double>(), day["Ревьюер"]!.GetValue<double>()));
        var opus = (JsonObject)use["by_model"]![0]!;
        Assert.Equal(("Opus", 2.5, 30L, 2L, 20L), (opus["model"]!.GetValue<string>(), opus["cost"]!.GetValue<double>(),
            opus["tokens"]!.GetValue<long>(), opus["output"]!.GetValue<long>(), opus["cache_read"]!.GetValue<long>()));
        Assert.Equal(["a"], use["top"]!.AsArray().Select(t => t!["id"]!.GetValue<string>()));
        Assert.Equal((3.0, 30L), (use["by_project"]![0]!["cost"]!.GetValue<double>(), use["by_project"]![0]!["tokens"]!.GetValue<long>()));
        Assert.Equal(
            "aiflow usage for the last 7 days: $3.00 in total.\n  - Opus: $2.50, 30 tokens\n  - Ревьюер: $0.50, 0 tokens\n  most expensive task: a ($3.00)",
            Server.CallTool("aiflow_usage", new JsonObject { ["days"] = 7 })["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void ModelFamiliesAreNamedInTheInterfaceLanguage()
    {
        Assert.Equal(["Opus", "Sonnet", "Haiku", "Fable", "Ревьюер", "Другое"],
            new[] { "claude-opus-5", "CLAUDE-SONNET", "haiku-4", "fable", "go/x", "gpt" }.Select(McpTools.ModelFamily));
        SetLang("en");
        Assert.Equal(["Reviewer", "Other"], new[] { "go/x", "gpt" }.Select(McpTools.ModelFamily));
    }

    [Fact]
    public void UsageHasTheCoordinatorChatAndFormatsThousands()
    {
        var project = Proj("demo", [Spent("a", 1.0, 1234567, Before(1), Usage("claude-opus-5", 1234567, 0, 0, 0, 1.0))]);
        project["coordinator"] = new JsonObject
        {
            ["chats"] = new JsonArray(
                new JsonObject { ["at"] = Before(5), ["usage"] = Usage("claude-opus-5", 10, 5, 100, 3, 4.0) },
                new JsonObject { ["at"] = "2020-02-02T00:00:00+00:00", ["usage"] = Usage("claude-opus-5", 1, 1, 1, 1, 50.0) }),
        };
        _projects = [project];
        var res = Server.CallTool("aiflow_usage", []);
        var use = (JsonObject)res["structuredContent"]!;
        Assert.Equal(5.0, use["total"]!.GetValue<double>());
        var top = use["top"]!.AsArray();
        Assert.Equal(["координатор", "a"], top.Select(t => t!["id"]!.GetValue<string>()));
        Assert.Equal((4.0, 18L), (top[0]!["cost"]!.GetValue<double>(), top[0]!["tokens"]!.GetValue<long>())); // no cache_read
        Assert.Equal("Чат «Дать задачу»", top[0]!["title"]!.GetValue<string>());
        Assert.Null(top[0]!["pr_url"]);
        Assert.Equal((5.0, 1234585L), (use["by_project"]![0]!["cost"]!.GetValue<double>(), use["by_project"]![0]!["tokens"]!.GetValue<long>()));
        Assert.Contains("  - Opus: $5.00, 1,234,685 tokens", res["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void ToolTitlesAndTheTaskBoardFollowTheLanguage()
    {
        Add("a");
        var state = ViewState.BuildState(Store, clock: _clock, links: NoPanel.Instance);
        state["key"] = "k1";
        state["name"] = "demo";
        _projects = [state];
        SetLang("en");
        var titles = ((JsonArray)Result(Server, "tools/list")["tools"]!).ToDictionary(t => t!["name"]!.GetValue<string>(), t => t!["title"]!.GetValue<string>());
        Assert.Equal(new Dictionary<string, string> { ["aiflow_tasks"] = "aiflow tasks", ["aiflow_usage"] = "aiflow token usage" }, titles);
        var board = (JsonObject)Server.CallTool("aiflow_tasks", [])["structuredContent"]!;
        Assert.Equal(("en", "a"), (board["lang"]!.GetValue<string>(), board["projects"]![0]!["tasks"]![0]!["id"]!.GetValue<string>()));
    }

    [Fact]
    public void UsageSeriesAndTheCoordinatorAreNamedInEnglish()
    {
        var project = Proj("demo", [Spent("a", 3.0, 30, Before(1), Usage("claude-opus-5-5", 1, 2, 0, 0, 2.5), Usage("opencode-go/deepseek", 0, 0, 0, 0, 0.5))]);
        project["coordinator"] = new JsonObject
        {
            ["chats"] = new JsonArray(new JsonObject { ["at"] = Before(5), ["usage"] = Usage("x-model", 0, 5, 0, 0, 1.0) }),
        };
        _projects = [project];
        SetLang("en");
        var use = (JsonObject)Server.CallTool("aiflow_usage", new JsonObject { ["days"] = 7 })["structuredContent"]!;
        Assert.Equal("en", use["lang"]!.GetValue<string>());
        Assert.Equal(["Opus", "Reviewer", "Other"], use["models"]!.AsArray().Select(m => m!.GetValue<string>()));
        var day = (JsonObject)use["by_day"]![0]!;
        Assert.Equal(["Opus", "Reviewer", "Other"], day.Select(p => p.Key).Where(k => k != "day"));
        Assert.Equal("“Give a task” chat", use["top"]!.AsArray().Single(t => t!["id"]!.GetValue<string>() == "coordinator")!["title"]!.GetValue<string>());
    }

    [Fact]
    public void WidgetPageTranslatesWithTheFunctionT()
    {
        var page = File.ReadAllText(Page("mcp_app.html"), Encoding.UTF8);
        Assert.Contains("function T(ru, en)", page, StringComparison.Ordinal);
        Assert.Contains("setLang(data.lang)", page, StringComparison.Ordinal);
        foreach (var en in new[] { "\"Refresh\"", "\"Most expensive tasks\"", "\"By model\"", "\"Cache read\"", "\"M\")", "\" min ago\"", "\"waiting for you\"", "\"Reviewer\": \"--s5\"" })
        {
            Assert.Contains(en, page, StringComparison.Ordinal);
        }

        // every Russian line of the script goes through T(), except the series names
        var script = page.Split("<script>", 2)[1];
        foreach (var line in script.Split('\n'))
        {
            var code = line.Contains("//", StringComparison.Ordinal) && !line.Contains("://", StringComparison.Ordinal) ? line.Split("//", 2)[0] : line;
            if (System.Text.RegularExpressions.Regex.IsMatch(code, "[А-Яа-яЁё]") && !code.Contains("SERIES", StringComparison.Ordinal))
            {
                Assert.True(code.Contains("T(", StringComparison.Ordinal), line);
            }
        }
    }

    [Theory]
    [InlineData("mcp_app.html", 0)]
    [InlineData("ui.html", 1)]
    public void NoLocalNameHidesTheTranslatorOfAPage(string name, int expected)
    {
        // once the padding of the chart was called T: the call T(…) inside failed and the usage chart was not drawn at all.
        // The script of the panel is its ES modules (Panel/web/js/): all of them together hold the one declaration of T.
        var script = name == "ui.html"
            ? string.Concat(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(Page(name))!, "web", "js"), "*.js")
                .Order(StringComparer.Ordinal).Select(f => File.ReadAllText(f, Encoding.UTF8) + "\n"))
            : File.ReadAllText(Page(name), Encoding.UTF8);
        // an import or export list (import { $, T } from "./core.js") binds the same T: it hides nothing
        script = System.Text.RegularExpressions.Regex.Replace(script, @"^\s*(?:import|export)\s*\{[^}]*\}[^;\n]*;", "",
            System.Text.RegularExpressions.RegexOptions.Multiline);
        var hidden = System.Text.RegularExpressions.Regex.Matches(script, @"[^\w.]T\s*=(?!=)[^>]|[(,]\s*T\s*[,)](?!\s*=>)");
        Assert.Equal(expected, hidden.Count);
    }

    // the pages live next to the code that serves them: the widget in Aiflow.Service, the panel in Aiflow.Web
    private static string Page(string name) => Path.Combine(RepoPaths.Root, "dotnet", "src",
        name == "ui.html" ? Path.Combine("Aiflow.Web", "Panel") : Path.Combine("Aiflow.Service", "Mcp"), name);

    [Fact]
    public void StdioLoopAnswersLineByLine()
    {
        var input = Bytes("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\"}\nnot json\n\n[1, 2]\n  \r\n", [0xff, 0xfe, 0x0a],
            "{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"nope\"}");
        using var stdin = new MemoryStream(input);
        using var stdout = new StringWriter();
        Assert.Equal(0, Server.Serve(stdin, stdout));
        var lines = stdout.ToString().Split('\n');
        Assert.Equal(5, lines.Length); // four answers and the end of the last line
        Assert.Equal("{\"jsonrpc\": \"2.0\", \"id\": 7, \"result\": {}}", lines[0]);
        Assert.Equal("{\"jsonrpc\": \"2.0\", \"id\": null, \"error\": {\"code\": -32700, \"message\": \"parse error\"}}", lines[1]);
        Assert.Equal(lines[1], lines[2]);
        Assert.Equal(-32601, ((JsonObject)AiflowJson.Parse(lines[3])!)["error"]!["code"]!.GetValue<int>());
        Assert.Equal(string.Empty, lines[4]);
    }

    [Fact]
    public void AnswerIsUtf8WithoutEscapes()
    {
        _projects = [Proj("проект", [])];
        var input = Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"aiflow_tasks\"}}\n");
        using var stdout = new StringWriter();
        Server.Serve(new MemoryStream(input), stdout);
        Assert.Contains("проект: 0 in work", stdout.ToString());
    }

    [Fact]
    public void ProjectsComeFromTheServiceWhenItAnswers()
    {
        var asked = new List<string>();
        var handler = new StubHandler(r =>
        {
            asked.Add(r.RequestUri!.ToString());
            Assert.Equal(ServiceClient.PanelToken(), Assert.Single(r.Headers.GetValues("X-Aiflow-Token")));
            return Json("{\"projects\": [{\"name\": \"live\", \"key\": \"k\", \"tasks\": []}, 5]}");
        });
        var projects = new McpProjects(new ServiceClient(handler, () => Base), NoPanel.Instance, _clock, handler).Load();
        Assert.Equal([Base + "api/state"], asked);
        Assert.Equal("live", Assert.Single(projects)["name"]!.GetValue<string>());
        Assert.Empty(new McpProjects(new ServiceClient(null, () => Base), NoPanel.Instance, _clock, new StubHandler(_ => Json("{\"projects\": null}"))).Load());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    public void ProjectsComeFromTheFoldersWhenTheServiceFails(string body)
    {
        Add("a");
        var service = new ServiceClient(null, () => Base);
        Assert.True(service.Register(Root));
        var dead = Path.Combine(Tmp, "not-initialized");
        Directory.CreateDirectory(dead);
        Assert.True(service.Register(dead));
        foreach (var handler in new[] { new StubHandler(_ => Json(body)), new StubHandler(_ => throw new HttpRequestException("down")), new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)) })
        {
            var projects = new McpProjects(service, NoPanel.Instance, _clock, handler).Load();
            var project = Assert.Single(projects); // the folder without .aiflow is skipped
            Assert.Equal(Path.GetFileName(Root), project["name"]!.GetValue<string>());
            Assert.Equal(PanelLinks.ProjectKey(Root), project["key"]!.GetValue<string>());
            Assert.Equal("a", project["tasks"]![0]!["id"]!.GetValue<string>());
        }
    }

    [Fact]
    public void NoServiceReadsTheFoldersToo()
    {
        Add("a");
        var service = new ServiceClient(null, () => string.Empty);
        service.Register(Root);
        var projects = new McpProjects(service, NoPanel.Instance, _clock, new StubHandler(_ => throw new InvalidOperationException("no request expected"))).Load();
        Assert.Equal("a", Assert.Single(projects)["tasks"]![0]!["id"]!.GetValue<string>());
    }

    [Fact]
    public void AiflowMcpAnswersAPingAndExitsWithZero()
    {
        var (code, output, err) = RunWithInput("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}\n", "mcp");
        Assert.Equal(0, code);
        Assert.Equal("{\"jsonrpc\": \"2.0\", \"id\": 1, \"result\": {}}\n", output);
        Assert.Equal(string.Empty, err);
        var empty = RunWithInput(string.Empty, "mcp");
        Assert.Equal((0, string.Empty), (empty.Code, empty.Out));
    }

    private static byte[] Bytes(string head, byte[] raw, string tail) => [.. Encoding.UTF8.GetBytes(head), .. raw, .. Encoding.UTF8.GetBytes(tail)];

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static JsonObject Ask(McpServer server, string method, JsonObject? args = null) =>
        server.Handle(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = args ?? [] })!;

    private static JsonObject Result(McpServer server, string method, JsonObject? args = null) =>
        (JsonObject)Ask(server, method, args)["result"]!;

    private JsonObject Board(JsonObject args) => (JsonObject)Server.CallTool("aiflow_tasks", args)["structuredContent"]!;

    private static List<string> Names(JsonObject board) =>
        [.. board["projects"]!.AsArray().Select(p => p!["name"]!.GetValue<string>())];

    private static List<string> TaskIds(JsonObject board) =>
        [.. board["projects"]![0]!["tasks"]!.AsArray().Select(t => t!["id"]!.GetValue<string>())];

    private static string Before(double minutes) => Time.Iso(Now - TimeSpan.FromMinutes(minutes));

    private static JsonObject Proj(string name, IEnumerable<JsonObject> tasks) =>
        new() { ["name"] = name, ["key"] = "k-" + name, ["tasks"] = new JsonArray([.. tasks.Select(t => (JsonNode)t)]) };

    private static JsonObject Item(string id, string state, string? updated) =>
        new() { ["id"] = id, ["title"] = "t " + id, ["state"] = state, ["updated_at"] = updated };

    private static JsonObject Spent(string id, double cost, long tokens, string updated, params JsonObject[] usage)
    {
        var task = Item(id, "merged", updated);
        task["cost"] = cost;
        task["tokens"] = tokens;
        var byModel = new JsonObject();
        foreach (var u in usage)
        {
            foreach (var (model, value) in u)
            {
                byModel[model] = value!.DeepClone();
            }
        }

        task["usage"] = byModel;
        return task;
    }

    private static JsonObject Usage(string model, long input, long output, long cacheRead, long cacheWrite, double cost) => new()
    {
        [model] = new JsonObject
        {
            ["input"] = input,
            ["output"] = output,
            ["cache_read"] = cacheRead,
            ["cache_write"] = cacheWrite,
            ["cost"] = cost,
        },
    };

    private sealed class FakeProjects(Func<List<JsonObject>> load) : IMcpProjects
    {
        public List<JsonObject> Load() => load();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            System.Threading.Tasks.Task.FromResult(answer(request));
    }
}
