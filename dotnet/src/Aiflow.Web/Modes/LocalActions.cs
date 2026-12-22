using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Server.Modes;

/// <summary>
/// The handler of one action (a function of <c>REGISTRY</c>): the store of the project (<c>null</c> for an action that
/// needs none), the body of the request and its origin; it answers an HTTP status and a JSON body.
/// </summary>
public delegate (int Status, JsonObject Body) ActionHandler(Store? store, JsonObject body, string origin);

/// <summary>
/// The actions of the local panel (<c>Actions.run</c> of <c>aiflow_actions.py</c>, origin <see cref="Panel"/>): the
/// project is found and checked as <see cref="ActionRegistry"/> says, then the handler of the action runs. An action of
/// the registry without a handler answers 501: it is not ported yet.
/// <paramref name="handled"/>: the service panel is told (project key, task id) when an action of
/// <see cref="HandlesTask"/> succeeded: the user took up the task, its desktop notifications are no longer needed.
/// </summary>
public sealed class LocalActions(IReadOnlyDictionary<string, ActionHandler> handlers, LocalProjects projects,
    Action<string, string>? handled = null) : IActionTarget
{
    /// <summary><c>PANEL</c>: the origin of the actions of the local panel.</summary>
    public const string Panel = "panel";

    /// <summary><c>HANDLES_TASK</c>: the actions with which the user takes up a task.</summary>
    public static readonly IReadOnlySet<string> HandlesTask = new HashSet<string>(StringComparer.Ordinal)
    {
        "retry", "approve", "cancel", "hold", "amend", "add_files", "after", "open_session", "open_reviewer", "allow_paths",
    };

    /// <summary>
    /// <c>run</c>: the status and the JSON answer of the action in <paramref name="body"/>. An <paramref name="origin"/>
    /// other than <see cref="Panel"/> (<c>remote:&lt;user&gt;</c>, a command through the server) gets fixed, untranslated
    /// codes: <c>bad_command</c> (400) for a body that is not an object, an unknown action or an <c>id</c> that is not one
    /// name (<see cref="TaskStates.IsTaskFolder"/>), <c>local_only</c> (403) for an action of this machine only,
    /// <c>unknown_project</c> (404) when the project is not named, not initialized or closed to the server
    /// (<c>"remote": false</c>), also for an action that needs no project.
    /// </summary>
    public (int Status, JsonObject Body) Run(JsonNode? body, string origin = Panel)
    {
        var remote = origin != Panel;
        if (body is not JsonObject request)
        {
            return remote ? Error(400, "bad_command") : Unknown();
        }

        var name = request["action"] is JsonValue value && value.TryGetValue<string>(out var s) ? s : null;
        ActionRegistry.TryGet(name, out var entry);
        if (remote && entry is null)
        {
            return Error(400, "bad_command");
        }

        if (remote && !entry!.RemoteOk)
        {
            return Error(403, "local_only");
        }

        if (remote && JsonRead.Truthy(request["id"]) && !TaskStates.IsTaskFolder(JsonRead.AsString(request["id"])))
        {
            return Error(400, "bad_command");
        }

        try
        {
            Store? store = null;
            var storeKey = string.Empty;
            var need = entry?.Need ?? ActionNeed.Init;
            var key = request["project"] is JsonValue p && p.TryGetValue<string>(out var k) ? k : string.Empty;
            if (remote)
            {
                // the server always names the project, and the project must be open to it
                if (!projects.TryGetStore(key, out var named) || !named.Initialized || Closed(named))
                {
                    return Error(404, "unknown_project");
                }

                (storeKey, store) = (key, named);
            }
            else if (need != ActionNeed.None && !HomeCoordinator(entry, request))
            {
                var all = projects.Stores();
                store = all.FirstOrDefault(e => e.Key == key).Value;
                storeKey = key;
                if (store is null && all.Count == 1 && !JsonRead.Truthy(request["project"]))
                {
                    (storeKey, store) = all[0];
                }

                if (store is null)
                {
                    return Error(400, Lang.L("не указан проект", "no project given"));
                }

                if (need == ActionNeed.Init && !store.Initialized)
                {
                    return Error(400, Lang.L("проект не инициализирован", "project is not initialized"));
                }
            }

            if (entry is null)
            {
                return Unknown();
            }

            if (!handlers.TryGetValue(entry.Name, out var handler))
            {
                return Error(501, Lang.L(
                    $"действие «{entry.Name}» ещё не перенесено в .NET", $"action \"{entry.Name}\" is not ported to .NET yet"));
            }

            var reply = handler(store, request, origin);
            if (reply.Status < 400 && handled is not null && store is not null && HandlesTask.Contains(entry.Name)
                && JsonRead.Truthy(request["id"]))
            {
                handled(storeKey, JsonRead.Str(request["id"]));
            }

            return reply;
        }
        catch (Exception e) when (e is ArgumentException or IOException or AiflowError)
        {
            return Error(400, e.Message);
        }
    }

    public Task<IResult> RunAsync(HttpContext context, JsonElement body, CancellationToken ct) =>
        Task.FromResult(ToResult(Run(JsonSerializer.SerializeToNode(body))));

    /// <summary>
    /// <c>GET /api/settings</c>: 404 for an unknown or uninitialized project, otherwise the action <c>get_settings</c>.
    /// </summary>
    public Task<IResult> SettingsAsync(HttpContext context, string? project, bool refresh, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(project) || !projects.TryGetStore(project, out var store) || !store.Initialized)
        {
            return Task.FromResult(ToResult(Error(404, Lang.L("нет такого проекта", "no such project"))));
        }

        var body = new JsonObject { ["action"] = ActionRegistry.GetSettings, ["project"] = project, ["refresh"] = refresh };
        return Task.FromResult(ToResult(Run(body)));
    }

    /// <summary>
    /// <c>open_orchestrator</c> with <c>home</c>: the aiflow coordinator of the home folder, which belongs to no project.
    /// The local panel only: <c>open_orchestrator</c> is not open to the server.
    /// </summary>
    private static bool HomeCoordinator(ActionInfo? entry, JsonObject request) =>
        entry?.Name == "open_orchestrator" && JsonRead.Truthy(request["home"]);

    /// <summary>The project is closed to the server: <c>"remote": false</c> in its config.</summary>
    private static bool Closed(Store store) => store.Config()["remote"] is JsonValue v && v.GetValueKind() == JsonValueKind.False;

    private static (int Status, JsonObject Body) Unknown() => Error(400, Lang.L("неизвестное действие", "unknown action"));

    private static (int Status, JsonObject Body) Error(int status, string message) => (status, new JsonObject { ["error"] = message });

    private static IResult ToResult((int Status, JsonObject Body) reply) => Results.Json(reply.Body, statusCode: reply.Status);
}
