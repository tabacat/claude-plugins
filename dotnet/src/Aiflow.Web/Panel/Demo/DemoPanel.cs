using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Server.Modes;

namespace Aiflow.Server.Panel.Demo;

/// <summary>
/// The demo panel of <c>aiflow ui --demo</c>: the same page as the local panel, every API route it reads answered with
/// the fixture of a scenario (<see cref="DemoFixture"/>). Nothing is read from or written to a queue, a project or the
/// aiflow home; an action answers success and runs nothing. The scenario of a browser is the cookie
/// <see cref="Cookie"/>, set by <c>GET /?demo=&lt;name&gt;</c> (the page reads only <c>location.hash</c>); without it the
/// scenario of the command. Runs behind the Host and token checks of <see cref="LocalAuth"/>.
/// </summary>
public sealed class DemoPanel(string scenario, TimeProvider time) : IActionTarget
{
    /// <summary>The cookie with the scenario of this browser.</summary>
    public const string Cookie = "aiflow_demo";

    /// <summary>How long <c>/api/state</c> of the scenario <c>loading</c> holds the request at most.</summary>
    public static readonly TimeSpan LoadingHold = TimeSpan.FromMinutes(10);

    /// <summary>How long <c>/api/wait</c> holds the request: the long poll of the page, nothing ever changes.</summary>
    public static readonly TimeSpan WaitHold = LocalAuth.WaitTimeout;

    /// <summary>
    /// The folder whose <c>probe_project</c> answers "exists, no git repository" (the add-project dialog of the mockup
    /// in its bad state); every other folder gets the generic answer.
    /// </summary>
    public const string NoGitFolder = @"C:\Users\me\Downloads\notes";

    private const string TerminalPrefix = "/api/terminal/";

    private const string SessionPrefix = "/api/session/";

    // the terminals of the console scenario that an open action answered, by id
    private readonly ConcurrentDictionary<string, JsonObject> opened = new(StringComparer.Ordinal);

    // the compaction threshold chosen for the session in the holder: in memory, for every browser of this run
    private long chatWindow = DemoFixture.ChatWindow;

    // the model and the effort chosen for it, kept in the same way; null: nothing was chosen
    private volatile DemoFixture.ChatChoice? chatModel;

    // the /api/state requests of the scenario offlinestale since it was chosen
    private int staleCalls;

    /// <summary>The scenario of the command: the one of a browser without the cookie.</summary>
    public string Scenario => scenario;

    /// <summary>
    /// A web app of the demo panel on <c>127.0.0.1:<paramref name="port"/></c> with the in-memory panel token
    /// <paramref name="token"/>; no project source, no action target but the demo, no terminals, no logging.
    /// </summary>
    public static WebApplication BuildHost(string token, int port, string scenario)
    {
        var builder = WebHost.CreateBuilder([]);
        builder.Logging.ClearProviders();
        return WebHost.Build(builder, AuthMode.LocalDemo(token, port, scenario));
    }

    /// <summary>The scenario of this request: the cookie when it names one, else the scenario of the command.</summary>
    public string ScenarioOf(HttpContext context) =>
        context.Request.Cookies[Cookie] is { } name && DemoFixture.Has(name) ? name : scenario;

    /// <summary>
    /// Answers a route of the page with fixture data, or returns false for the rest (the page itself, its assets, the
    /// 404 of unknown routes). <c>GET /?demo=</c> sets the cookie and lets the page be served as usual.
    /// </summary>
    public async Task<bool> TryHandleAsync(HttpContext context, Func<string, bool> tokenOk)
    {
        var request = context.Request;
        var path = request.Path.Value ?? string.Empty;
        var get = HttpMethods.IsGet(request.Method);
        if (get && path == "/")
        {
            if (request.Query.ContainsKey("demo"))
            {
                var name = request.Query["demo"].LastOrDefault() ?? string.Empty;
                Interlocked.Exchange(ref staleCalls, 0);
                context.Response.Cookies.Append(Cookie, DemoFixture.Has(name) ? name : scenario, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Strict,
                    Path = "/",
                });
            }

            return false;
        }

        if (!path.StartsWith("/api/", StringComparison.Ordinal))
        {
            return false;
        }

        var current = ScenarioOf(context);
        var console = current == DemoFixture.ConsoleName;
        if (console && get && path.StartsWith(TerminalPrefix, StringComparison.Ordinal) && path.EndsWith("/ws", StringComparison.Ordinal))
        {
            await SocketAsync(context, Uri.UnescapeDataString(path[TerminalPrefix.Length..^"/ws".Length]), tokenOk);
            return true;
        }

        var token = tokenOk(request.Headers[LocalAuth.TokenHeader].ToString());
        if (console && get && path.StartsWith(SessionPrefix, StringComparison.Ordinal))
        {
            await SessionAsync(context, path[SessionPrefix.Length..], token || tokenOk(request.Query["token"].LastOrDefault() ?? string.Empty));
            return true;
        }

        IResult? result = (request.Method, path) switch
        {
            ("GET", "/api/state") => await StateAsync(context, current),
            ("GET", "/api/settings") => Json(DemoFixture.Settings()),
            ("GET", "/api/daily") => Json(DemoFixture.Daily(current,
                int.TryParse(request.Query["days"].LastOrDefault(), out var days) ? days : DemoFixture.DailyDays,
                request.Query["project"].LastOrDefault() ?? string.Empty, time.GetUtcNow())),
            ("GET", "/api/usage") => Json(DemoFixture.Usage(current, request.Query["period"].LastOrDefault() ?? string.Empty,
                request.Query["project"].LastOrDefault() ?? string.Empty, time.GetUtcNow())),
            ("GET", "/api/version") => Json(DemoFixture.Version()),
            ("GET", "/api/tray") => Json(DemoFixture.Tray(current, time.GetUtcNow())),
            ("GET", "/api/wait") => await WaitAsync(context),
            ("GET", "/api/terminals") => token ? Json(new JsonObject { ["terminals"] = console ? Terminals() : new JsonArray() }) : Forbidden(),
            ("GET", "/api/script_log") => token ? Json(DemoFixture.ScriptLog()) : Forbidden(),
            ("POST", "/api/panel-log") => token ? Results.StatusCode(StatusCodes.Status204NoContent) : Forbidden(),  // fake events never reach the real log
            ("POST", "/api/action") => await ActionAsync(request, current, context.RequestAborted),
            _ when HttpMethods.IsDelete(request.Method) && path.StartsWith(TerminalPrefix, StringComparison.Ordinal) =>
                Closed(Uri.UnescapeDataString(path[TerminalPrefix.Length..])),
            _ when get && path.StartsWith("/api/terminal/", StringComparison.Ordinal) => Json(
                new JsonObject { ["error"] = Lang.L("демо-режим: консолей нет", "demo mode: no consoles") }, StatusCodes.Status404NotFound),
            _ => null,
        };
        if (result is null)
        {
            return false;
        }

        if (!context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
        {
            context.Response.Headers.CacheControl = "no-store";
            await result.ExecuteAsync(context);
        }

        return true;
    }

    /// <summary>The answer of an action in demo mode: success, nothing queued, nothing run.</summary>
    public Task<IResult> RunAsync(HttpContext context, JsonElement body, CancellationToken ct) =>
        Task.FromResult(ActionResult(body, ScenarioOf(context)));

    // the groups of the demo: in memory, shared by every browser of this run; the state shows them, an action changes them
    private readonly object groupsLock = new();
    private IReadOnlyList<ProjectGroup> groups = DemoFixture.DemoGroups();

    private IReadOnlyList<ProjectGroup> Groups()
    {
        lock (groupsLock)
        {
            return groups;
        }
    }

    // the same rules as the service; a project is known when the scenario of the browser has it
    private IResult GroupsAction(JsonElement body, string current)
    {
        var keys = DemoFixture.ProjectKeys(current, time.GetUtcNow());
        var request = JsonNode.Parse(body.GetRawText()) as JsonObject ?? [];
        lock (groupsLock)
        {
            var result = ProjectGroups.Apply(groups, request, keys.Contains);
            if (result.Groups is not { } list)
            {
                return Json(new JsonObject { ["error"] = result.Error }, StatusCodes.Status400BadRequest);
            }

            groups = list;
            return Json(new JsonObject
            {
                ["ok"] = true,
                ["project_groups"] = ProjectGroups.ToJson(ProjectGroups.Visible(list, keys.Contains)),
            });
        }
    }

    /// <summary>The settings of the demo panel.</summary>
    public Task<IResult> SettingsAsync(HttpContext context, string? project, bool refresh, CancellationToken ct) =>
        Task.FromResult(Json(DemoFixture.Settings()));

    // the actions whose answer the page reads come from the fixture; every other one answers the generic success. The
    // open actions of the console scenario answer a terminal of the fixture, which /api/terminals lists from then on
    private IResult ActionResult(JsonElement body, string current)
    {
        var console = current == DemoFixture.ConsoleName;
        var action = Str(body, "action");
        switch (action)
        {
            case "project_groups":
                return GroupsAction(body, current);
            case "get_machine_settings":
                return Json(DemoFixture.MachineSettings());
            case "get_project_config":
                return Json(DemoFixture.ProjectConfig(null, current));
            case "set_project_config":
                return Json(DemoFixture.ProjectConfig(JsonNode.Parse(body.GetRawText()) as JsonObject, current));
            case "get_default_config":
                return Json(DemoFixture.DefaultConfig(null, current));
            case "set_default_config":
                return Json(DemoFixture.DefaultConfig(JsonNode.Parse(body.GetRawText()) as JsonObject, current));
            case "set_ui_port":
                // the demo stays where it is: the page has nowhere to follow
                return Json(new JsonObject
                {
                    ["ok"] = true,
                    ["ui_port"] = body.TryGetProperty("value", out var port) && port.ValueKind == JsonValueKind.Number && port.TryGetInt32(out var p) ? p : 8765,
                    ["url"] = string.Empty,
                });
            case "session_window" when console && body.TryGetProperty("value", out var chosen) && Str(chosen, "sid") == DemoFixture.ChatSid
                && chosen.TryGetProperty("tokens", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out var tokens):
                Interlocked.Exchange(ref chatWindow, tokens);
                return Json(new JsonObject { ["ok"] = true, ["sid"] = DemoFixture.ChatSid, ["window"] = tokens });
            case "session_tools" when console:
                return Json(DemoFixture.ChatTools());
            case "session_models" when console:
                return Json(DemoFixture.ChatModels(body.TryGetProperty("value", out var asked) ? Str(asked, "tool") : null));
            // no session of the demo can take the chat over: a move is an action that the demo does not run
            case "session_model" when console && body.TryGetProperty("value", out var picked) && Str(picked, "sid") == DemoFixture.ChatSid
                && Str(picked, "tool") is null or CliCatalog.Opencode:
                var choice = new DemoFixture.ChatChoice(Str(picked, "model") ?? string.Empty, Str(picked, "effort") ?? string.Empty);
                chatModel = choice;
                return Json(new JsonObject { ["ok"] = true, ["sid"] = DemoFixture.ChatSid, ["model"] = choice.Model, ["effort"] = choice.Effort });
            case "check_update":
                return Json(DemoFixture.CheckUpdate());
            case "get_tools" or "check_tool" or "set_tool" or "add_tool" or "remove_tool" or "refresh_tool_models" or "finish_tools_setup":
                // the demo keeps its rows: every tool action answers the list of the scenario (the wizard answered: set up)
                var tools = DemoFixture.Tools(action == "finish_tools_setup" ? DemoFixture.DefaultScenario : current);
                return Json(tools);
            case "probe_project" when string.Equals(Str(body, "value")?.Trim(), NoGitFolder, StringComparison.OrdinalIgnoreCase):
                return Json(NoGitProbe(NoGitFolder));
            case "open_session" or "open_reviewer" or "open_orchestrator" when console:
                var task = action == "open_orchestrator" ? null : Str(body, "id");
                if (DemoFixture.ConsoleOpen(action, task, Str(body, "sid"), time.GetUtcNow()) is not { } open)
                {
                    return ActionResult();
                }

                if (open["terminal"] is { } terminal)
                {
                    var id = terminal.GetValue<string>();
                    var project = task is null ? "~home" : Str(body, "project") ?? string.Empty;
                    opened[id] = new TerminalInfo(id, JsonRead.Str(open["kind"]), task, project, JsonRead.Str(open["sid"]), TerminalInfo.Running, null,
                        time.GetUtcNow()).ToJson();
                }

                return Json(open);
            default:
                return ActionResult();
        }
    }

    private async Task<IResult> ActionAsync(HttpRequest request, string current, CancellationToken ct)
    {
        try
        {
            using var body = await JsonDocument.ParseAsync(request.Body, cancellationToken: ct);
            return ActionResult(body.RootElement.Clone(), current);
        }
        catch (JsonException)
        {
            return ActionResult(); // not JSON: the generic answer
        }
    }

    private static string? Str(JsonElement body, string key) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.String
            ? a.GetString()
            : null;

    // a closed console tab: the terminal leaves the list, so a reload does not bring the tab back
    private IResult Closed(string id)
    {
        opened.TryRemove(id, out _);
        return Results.StatusCode(StatusCodes.Status204NoContent);
    }

    // the terminals the open actions of the console scenario answered, oldest first
    private JsonArray Terminals() =>
        [.. opened.Values.OrderBy(t => JsonRead.Str(t["createdAt"]), StringComparer.Ordinal).Select(t => (JsonNode?)t.DeepClone())];

    // the WebSocket of a terminal of the console scenario: the token in the address and the Origin of the panel, as the
    // service checks them; then the canned screen, the size (this page owns it). The input is read and
    // dropped.
    private static async Task SocketAsync(HttpContext context, string id, Func<string, bool> tokenOk)
    {
        if (!tokenOk(context.Request.Query["token"].LastOrDefault() ?? string.Empty) || !TerminalRoutes.OriginOk(context))
        {
            await Forbidden().ExecuteAsync(context);
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            await Json(new JsonObject { ["error"] = "websocket only" }, StatusCodes.Status400BadRequest).ExecuteAsync(context);
            return;
        }

        var ct = context.RequestAborted;
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(DemoFixture.ConsoleOutput(id)), WebSocketMessageType.Binary, endOfMessage: true, ct);
            await SendTextAsync(socket, new JsonObject { ["type"] = TerminalEvent.Size, ["cols"] = 110, ["rows"] = 32, ["owner"] = true }, ct);
            var buffer = new byte[4096];
            while (socket.State == WebSocketState.Open)
            {
                if ((await socket.ReceiveAsync(buffer, ct)).MessageType == WebSocketMessageType.Close)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
            // the page went away
        }
    }

    // the routes of the session in the holder (SessionRoutes): the history of the fixture session, and its event stream:
    // every event after ?after=, the status, then nothing new, kept open with comments as the service does
    private async Task SessionAsync(HttpContext context, string rest, bool token)
    {
        var ct = context.RequestAborted;
        var parts = rest.Split('/');
        var sid = Uri.UnescapeDataString(parts[0]);
        IResult? error = !token ? Forbidden()
            : parts.Length != 2 || sid is not (DemoFixture.ChatSid or DemoFixture.ReviewerChatSid) || parts[1] is not ("history" or "events")
                ? Json(new JsonObject { ["error"] = Lang.L("нет такой сессии", "no such session") }, StatusCodes.Status404NotFound)
                : null;
        context.Response.Headers.CacheControl = "no-store";
        if (error is not null)
        {
            await error.ExecuteAsync(context);
            return;
        }

        var now = time.GetUtcNow();
        var reviewer = sid == DemoFixture.ReviewerChatSid;
        var events = reviewer ? DemoFixture.ReviewerChatEvents(now) : DemoFixture.ChatEvents(now);
        var status = reviewer ? DemoFixture.ReviewerChatStatus(now) : DemoFixture.ChatStatus(now, Interlocked.Read(ref chatWindow), chatModel);
        if (parts[1] == "history")
        {
            await Json(new JsonObject { ["sid"] = sid, ["status"] = status, ["events"] = events }).ExecuteAsync(context);
            return;
        }

        var after = long.TryParse(context.Request.Query["after"].LastOrDefault(), out var a) ? a : 0;
        var response = context.Response;
        response.Headers.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        try
        {
            var text = new StringBuilder();
            foreach (var e in events.OfType<JsonObject>().Where(e => (JsonRead.Int(e["seq"]) ?? 0) > after))
            {
                text.Append($"id: {JsonRead.Int(e["seq"])}\nevent: event\ndata: {e.ToJsonString()}\n\n");
            }

            text.Append($"event: session\ndata: {status.ToJsonString()}\n\n");
            await response.WriteAsync(text.ToString(), Encoding.UTF8, ct);
            await response.Body.FlushAsync(ct);
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(15), time, ct);
                await response.WriteAsync(": keep-alive\n\n", Encoding.UTF8, ct);
                await response.Body.FlushAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            // the page went away
        }
    }

    private static Task SendTextAsync(WebSocket socket, JsonObject message, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, endOfMessage: true, ct);

    // the answer of the service for a folder that exists and is not a git repository (ProjectSetup.Probe)
    private static JsonObject NoGitProbe(string path) => new()
    {
        ["ok"] = true,
        ["path"] = path,
        ["exists"] = true,
        ["git"] = false,
        ["branch"] = string.Empty,
        ["branches"] = new JsonArray(),
        ["origin"] = false,
        ["origin_url"] = string.Empty,
        ["initialized"] = false,
        ["registered"] = false,
        ["name"] = string.Empty,
        ["base"] = string.Empty,
        ["concurrency"] = 1,
        ["review_concurrency"] = 1,
    };

    private static IResult ActionResult() => Json(new JsonObject
    {
        ["ok"] = true,
        ["queued"] = false,
        ["notice"] = Lang.L("демо-режим: действие не выполнено", "demo mode: the action was not run"),
        ["warnings"] = new JsonArray(),
    });

    // loading: the page shows the placeholder "Loading projects…" while the request hangs; offline: the connection breaks (a network error, not
    // an HTTP status, so the page says the service does not answer)
    private async Task<IResult> StateAsync(HttpContext context, string current)
    {
        if (current == DemoFixture.Loading)
        {
            try
            {
                await Task.Delay(LoadingHold, time, context.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                return Results.Empty;
            }

            return Json(new JsonObject { ["error"] = "loading" }, StatusCodes.Status503ServiceUnavailable);
        }

        // offlinestale: the first answer is the board, then the connection breaks (the counter restarts with the scenario)
        if (current == DemoFixture.Offline || (current == DemoFixture.OfflineStale && Interlocked.Increment(ref staleCalls) > 1))
        {
            context.Abort();
            return Results.Empty;
        }

        return Json(DemoFixture.State(current, time.GetUtcNow(), Groups()));
    }

    private async Task<IResult> WaitAsync(HttpContext context)
    {
        if (context.Request.Query.ContainsKey("gen"))
        {
            try
            {
                await Task.Delay(WaitHold, time, context.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                return Results.Empty;
            }
        }

        return Json(new JsonObject { ["gen"] = DemoFixture.Gen });
    }

    private static IResult Forbidden() => Json(new JsonObject { ["error"] = "forbidden" }, StatusCodes.Status403Forbidden);

    private static IResult Json(JsonObject body, int status = StatusCodes.Status200OK) => Results.Json(body, statusCode: status);
}
