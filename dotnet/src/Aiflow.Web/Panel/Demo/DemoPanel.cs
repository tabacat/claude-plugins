using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;

namespace Aiflow.Server.Panel.Demo;

/// <summary>
/// The demo panel of <c>takt ui --demo</c>: the same page as the local panel, every API route it reads answered with
/// the fixture of a scenario (<see cref="DemoFixture"/>). Nothing is read from or written to a queue, a project or the
/// takt home; an action answers success and runs nothing. The scenario of a browser is the cookie
/// <see cref="Cookie"/>, set by <c>GET /?demo=&lt;name&gt;</c> (the page reads only <c>location.hash</c>); without it the
/// scenario of the command. Runs behind the Host and token checks of <see cref="LocalAuth"/>.
/// </summary>
public sealed class DemoPanel(string scenario, TimeProvider time) : IActionTarget
{
    /// <summary>The cookie with the scenario of this browser.</summary>
    public const string Cookie = "takt_demo";

    /// <summary>How long the scenario <c>loading</c> holds the state at most.</summary>
    public static readonly TimeSpan LoadingHold = TimeSpan.FromMinutes(10);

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

    // the states asked for in the scenario offlinestale since it was chosen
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
        if (get && path == "/api/live")
        {
            await LiveAsync(context, current, tokenOk);
            return true;
        }

        if (console && get && path.StartsWith(TerminalPrefix, StringComparison.Ordinal) && path.EndsWith("/ws", StringComparison.Ordinal))
        {
            await SocketAsync(context, Uri.UnescapeDataString(path[TerminalPrefix.Length..^"/ws".Length]), tokenOk);
            return true;
        }

        var token = tokenOk(request.Headers[LocalAuth.TokenHeader].ToString());
        if (console && get && path.StartsWith(SessionPrefix, StringComparison.Ordinal))
        {
            await SessionAsync(context, path[SessionPrefix.Length..], token);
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
            ("GET", "/api/limit_efficiency") => Json(DemoFixture.LimitEfficiency(current,
                int.TryParse(request.Query["days"].LastOrDefault(), out var efDays) ? efDays : Aiflow.View.LimitEfficiency.DefaultDays,
                time.GetUtcNow())),
            ("GET", "/api/version") => token ? Json(DemoFixture.Version()) : Forbidden(),
            ("GET", "/api/tray") => Json(DemoFixture.Tray(current, time.GetUtcNow())),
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
                && Str(picked, "tool") is null or "opencode":
                var choice = new DemoFixture.ChatChoice(Str(picked, "model") ?? string.Empty, Str(picked, "effort") ?? string.Empty);
                chatModel = choice;
                return Json(new JsonObject { ["ok"] = true, ["sid"] = DemoFixture.ChatSid, ["model"] = choice.Model, ["effort"] = choice.Effort });
            case "check_update":
                return Json(DemoFixture.CheckUpdate());
            case "get_tools" or "check_tool" or "set_tool" or "add_tool" or "remove_tool" or "refresh_tool_models" or "finish_tools_setup":
                // the demo keeps its rows: every tool action answers the list of the scenario (the wizard answered: set up)
                var tools = DemoFixture.Tools(action == "finish_tools_setup" ? DemoFixture.DefaultScenario : current);
                return Json(tools);
            case "get_app_plugins" or "refresh_app_plugins" or "add_app_plugin_source" or "remove_app_plugin_source" or "install_app_plugin"
                or "enable_app_plugin" or "restart_app_plugin" or "remove_app_plugin" or "set_app_plugin_task_limit":
                return Json(DemoFixture.AppPlugins());
            case "prepare_app_plugin":
                return Json(DemoFixture.AppPluginPackage());
            case "get_app_plugin_log":
                return Json(new JsonObject { ["log"] = "2026-12-20T09:40:00+00:00 hello\n" });
            case "get_task_review":
                return Json(DemoFixture.TaskReview(Str(body, "id"), time.GetUtcNow()));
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

    // the history of the session in the holder (SessionRoutes)
    private Task SessionAsync(HttpContext context, string rest, bool token)
    {
        var sessions = new DemoSessions(this, time.GetUtcNow());
        var parts = rest.Split('/');
        var sid = Uri.UnescapeDataString(parts[0]);
        context.Response.Headers.CacheControl = "no-store";
        var result = !token ? Forbidden()
            : parts is not [_, "history"] || sessions.Events(sid, 0) is not { } events
                ? Json(new JsonObject { ["error"] = Lang.L("нет такой сессии", "no such session") }, StatusCodes.Status404NotFound)
                : Json(new JsonObject { ["sid"] = sid, ["status"] = sessions.Status(sid), ["events"] = new JsonArray([.. events]) });
        return result.ExecuteAsync(context);
    }

    // the socket of the page (LiveRoutes) over the fixture; offline: the connection breaks before the handshake ends
    private async Task LiveAsync(HttpContext context, string current, Func<string, bool> tokenOk)
    {
        if (current == DemoFixture.Offline || (current == DemoFixture.OfflineStale && Volatile.Read(ref staleCalls) > 0))
        {
            context.Abort();
            return;
        }

        var sessions = current == DemoFixture.ConsoleName ? new DemoSessions(this, time.GetUtcNow()) : null;
        var states = new StateFeed(async ct => await StateAsync(context, current, ct) ?? throw new IOException("offline"), new ChangeFeed());
        var result = await LiveRoutes.ServeAsync(context, tokenOk, states, sessions);
        if (!context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
        {
            await result.ExecuteAsync(context);
        }
    }

    /// <summary>
    /// The sessions of the console scenario: no event ever comes, the status changes with what the user chooses.
    /// <paramref name="now"/>: the moment that the times of the fixture are counted from.
    /// </summary>
    private sealed class DemoSessions(DemoPanel panel, DateTimeOffset now) : ISessionFeed
    {
        public IReadOnlyList<JsonObject>? Events(string sid, long after)
        {
            var events = sid switch
            {
                DemoFixture.ChatSid => DemoFixture.ChatEvents(now),
                DemoFixture.ReviewerChatSid => DemoFixture.ReviewerChatEvents(now),
                _ => null,
            };
            return events?.OfType<JsonObject>().Where(e => (JsonRead.Int(e["seq"]) ?? 0) > after).Select(e => e.DeepClone().AsObject()).ToList();
        }

        public ISessionTail? Tail(string sid, long after) => Events(sid, after) is { } events ? new Once(events) : null;

        public JsonObject? Status(string sid) => sid switch
        {
            DemoFixture.ChatSid => DemoFixture.ChatStatus(now, Interlocked.Read(ref panel.chatWindow), panel.chatModel),
            DemoFixture.ReviewerChatSid => DemoFixture.ReviewerChatStatus(now),
            _ => null,
        };

        private sealed class Once(IReadOnlyList<JsonObject> events) : ISessionTail
        {
            private IReadOnlyList<JsonObject> _left = events;

            public IReadOnlyList<JsonObject> Next()
            {
                var next = _left;
                _left = [];
                return next;
            }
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

    // loading: the page shows the placeholder "Loading projects…" while the state does not come; offline: the connection
    // breaks (a network error, not an HTTP status, so the page says the service does not answer) and there is no state
    private async Task<JsonObject?> StateAsync(HttpContext context, string current, CancellationToken ct)
    {
        if (current == DemoFixture.Loading)
        {
            await Task.Delay(LoadingHold, time, ct);
            throw new TimeoutException("loading");
        }

        // offlinestale: the first answer is the board, then the connection breaks (the counter restarts with the scenario)
        if (current == DemoFixture.Offline || (current == DemoFixture.OfflineStale && Interlocked.Increment(ref staleCalls) > 1))
        {
            context.Abort();
            return null;
        }

        return DemoFixture.State(current, time.GetUtcNow(), Groups());
    }

    private async Task<IResult> StateAsync(HttpContext context, string current)
    {
        try
        {
            return await StateAsync(context, current, context.RequestAborted) is { } state ? Json(state) : Results.Empty;
        }
        catch (OperationCanceledException)
        {
            return Results.Empty;
        }
        catch (TimeoutException e)
        {
            return Json(new JsonObject { ["error"] = e.Message }, StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static IResult Forbidden() => Json(new JsonObject { ["error"] = "forbidden" }, StatusCodes.Status403Forbidden);

    private static IResult Json(JsonObject body, int status = StatusCodes.Status200OK) => Results.Json(body, statusCode: status);
}
