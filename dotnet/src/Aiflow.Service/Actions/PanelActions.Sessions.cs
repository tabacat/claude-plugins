using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Queue;
using Aiflow.Server.Modes;
using Aiflow.Tools.Sessions;
using static Aiflow.Core.Lang;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>
/// The actions on a session in a holder: <c>session_send</c>, <c>session_unsend</c>, <c>session_answer</c>, <c>session_interrupt</c>,
/// <c>session_continue</c>, <c>session_window</c> (the compaction threshold of this session), <c>session_model</c> (its model
/// and effort from the next turn on; with the <c>tool</c> of another CLI the chat goes on in a new session there,
/// <see cref="ChatMove"/>), <c>session_tools</c> (the CLIs it can have), <c>session_models</c> (what its CLI, or
/// <c>tool</c>, offers) and <c>session_edit</c> (another text for the message whose answer the user stopped). The body is
/// <c>{action, project, value:{sid, ...}}</c>; the session is found by its sid among the hosted sessions, so a session of
/// the home folder (<c>~home</c>) works as well.
/// </summary>
public sealed partial class PanelActions
{
    private const int MaxMessage = 100_000;
    private const long MinWindow = 100_000;
    private const long MaxWindow = 1_000_000;

    private void AddSessionHandlers(Dictionary<string, ActionHandler> handlers)
    {
        handlers["session_send"] = (s, b, _) => SessionAction(s, b, (cli, sid, v) =>
        {
            var text = JsonRead.AsString(v["text"]) ?? string.Empty;
            var items = v["files"] as JsonArray ?? [];
            if ((text.Trim().Length == 0 && items.Count == 0) || text.Length > MaxMessage)
            {
                return Error(400, L("нужен текст сообщения", "the text of the message is needed"));
            }

            if (items.Count > 0)
            {
                var files = new List<(string Name, byte[] Data)>();
                try
                {
                    foreach (var f in items.OfType<JsonObject>())
                    {
                        var name = JsonRead.Truthy(f["name"]) ? JsonRead.Str(f["name"]) : "file";
                        files.Add((name, Convert.FromBase64String(JsonRead.Truthy(f["data"]) ? JsonRead.Str(f["data"]) : string.Empty)));
                    }
                }
                catch (FormatException)
                {
                    return Error(400, L("файл повреждён при передаче", "a file was damaged in transfer"));
                }

                List<string> saved;
                try
                {
                    saved = TaskControl.SaveFiles(FilesFolder(b, sid, JsonRead.AsString(v["task"])), files);
                }
                catch (AiflowError e)
                {
                    return Error(400, e.Message);
                }

                // the session reads the files by their full path, like the attachments of a task
                text = (text.Trim().Length > 0 ? text.TrimEnd() + "\n\n" : string.Empty)
                    + string.Join("\n", saved.Select(p => "Attached: " + p));
            }

            var (sent, error) = cli.Send(sid, text, "panel");
            return sent is null ? Error(409, error) : Ok(new JsonObject { ["sid"] = sid });
        });
        handlers["session_unsend"] = (s, b, _) => SessionAction(s, b, (cli, sid, v) =>
        {
            var (text, error) = cli.Unsend(sid, JsonRead.AsString(v["id"]) ?? string.Empty);
            return text is null ? Error(409, error ?? string.Empty) : Ok(new JsonObject { ["sid"] = sid, ["text"] = text });
        });
        handlers["session_answer"] = (s, b, _) => SessionAction(s, b, (cli, sid, v) =>
        {
            if (JsonRead.AsString(v["ask_id"]) is not { Length: > 0 } askId || v["reply"] is null)
            {
                return Error(400, L("нужны ask_id и reply", "ask_id and reply are needed"));
            }

            var (ok, error) = cli.Answer(sid, askId, v["reply"], JsonRead.AsString(v["text"]));
            return ok ? Ok(new JsonObject { ["sid"] = sid }) : Error(409, error ?? string.Empty);
        });
        handlers["session_interrupt"] = (s, b, _) => SessionAction(s, b, (cli, sid, _) =>
        {
            var (ok, error) = cli.Interrupt(sid);
            return ok ? Ok(new JsonObject { ["sid"] = sid }) : Error(409, error ?? string.Empty);
        });
        handlers["session_continue"] = (s, b, _) => SessionAction(s, b, (cli, sid, _) =>
        {
            var (done, error) = cli.Continue(sid);
            return done is null ? Error(409, error) : Ok(new JsonObject { ["sid"] = sid });
        });
        handlers["session_window"] = (s, b, _) => SessionAction(s, b, (cli, sid, v) =>
        {
            if (JsonRead.Int(v["tokens"]) is not (>= MinWindow and <= MaxWindow and var tokens))
            {
                return Error(400, L("порог сжатия: от 100 000 до 1 000 000 токенов",
                    "the compaction threshold: from 100,000 to 1,000,000 tokens"));
            }

            var (ok, error) = cli.Window(sid, tokens);
            return ok ? Ok(new JsonObject { ["sid"] = sid, ["window"] = tokens }) : Error(409, error ?? string.Empty);
        });
        handlers["session_tools"] = (s, b, _) => SessionAction(s, b, (_, sid, _) =>
        {
            var own = SpecOf(sid);
            var tools = _c.ToolsDetector.Ready().Where(t => t.Id != own.Id).Prepend(own);
            return Ok(new JsonObject
            {
                ["tool"] = own.Id,
                ["tools"] = new JsonArray([.. tools.Select(t => (JsonNode?)new JsonObject { ["id"] = t.Id, ["name"] = t.Name })]),
            });
        });
        handlers["session_models"] = (s, b, _) => SessionAction(s, b, (cli, sid, v) =>
            Target(cli, sid, v, out var target, out var spec) is { } refused ? Error(400, refused) : Ok(SessionModels(target, spec)));
        handlers["session_model"] = (s, b, _) => SessionAction(s, b, (cli, sid, v) =>
        {
            if (Target(cli, sid, v, out var target, out var spec) is { } refused)
            {
                return Error(400, refused);
            }

            if (SessionModelError(target, spec, v, out var model, out var effort) is { } wrong)
            {
                return Error(400, wrong);
            }

            if (target != cli)
            {
                // a project that the panel does not have is the home folder: there only its coordinator chat can move
                var moved = _c.Projects.TryGetStore(JsonRead.AsString(b["project"]) ?? string.Empty, out var store)
                    ? ChatMove.Project(store, cli, target, sid, model, effort, JsonRead.AsString(v["task"]), _c.Clock)
                    : ChatMove.Home(_c.HostedSeams?.Home ?? AiflowPaths.Home(), cli, target, sid, model, effort);
                return Ok(new JsonObject { ["sid"] = moved, ["moved"] = sid, ["tool"] = spec.Id, ["model"] = model, ["effort"] = effort });
            }

            var shown = (model.Length > 0 ? model : L("модель по умолчанию", "default model")) + (effort.Length > 0 ? " · " + effort : string.Empty);
            var (ok, error) = cli.Model(sid, model, effort, L($"Модель чата изменена: {shown}", $"The model of the chat was changed: {shown}"));
            return ok ? Ok(new JsonObject { ["sid"] = sid, ["model"] = model, ["effort"] = effort }) : Error(409, error ?? string.Empty);
        });
        handlers["session_edit"] = (s, b, _) => SessionAction(s, b, (cli, sid, v) =>
        {
            var text = JsonRead.AsString(v["text"]) ?? string.Empty;
            if (text.Trim().Length == 0 || text.Length > MaxMessage)
            {
                return Error(400, L("нужен текст сообщения", "the text of the message is needed"));
            }

            if (JsonRead.Int(v["turn"]) is not (> 0 and var turn))
            {
                return Error(400, L("нужен номер хода", "the number of the turn is needed"));
            }

            var (sent, error) = cli.Edit(sid, turn, text);
            return sent is null ? Error(409, error) : Ok(new JsonObject { ["sid"] = sid });
        });
    }

    // the CLI of a session in a holder: only the CLIs of the catalogue have one
    private static CliToolSpec SpecOf(string sid) => CliCatalog.Find(HostedSessions.ToolOf(sid)!)!;

    // the CLI that value.tool names, for the project of the session; none: its own. The error: the chat cannot go to that one
    private string? Target(HolderCli own, string sid, JsonObject value, out HolderCli cli, out CliToolSpec spec)
    {
        (cli, spec) = (own, SpecOf(sid));
        if (value["tool"] is null || JsonRead.AsString(value["tool"]) == spec.Id)
        {
            return null;
        }

        var tool = JsonRead.Str(value["tool"]);
        if (CliCatalog.Find(tool) is not { Session: true } other || SessionClis.HostedFor(tool, own.Root, _c.HostedSeams) is not HolderCli hosted)
        {
            return L($"чат не может перейти в «{tool}»", $"the chat cannot go to “{tool}”");
        }

        (cli, spec) = (hosted, other);
        var state = JsonRead.Str(_c.ToolsDetector.Row(other, models: false)["state"]);
        return state == CliStates.Ok ? null
            : L($"чат не может перейти в {other.Name}: ", $"the chat cannot go to {other.Name}: ") + CliTools.CliDetector.Why(state);
    }

    // what the chat can choose from: {tool, name, models: [{value, label}], efforts: [..] | null, error?}. `efforts` null:
    // the CLI has no effort setting; `error`: why a list could not be made
    private JsonObject SessionModels(HolderCli cli, CliToolSpec spec)
    {
        IEnumerable<(string Id, string Label)> models;
        JsonNode? efforts;
        string? error = null;
        if (spec.Id == CliCatalog.Claude)
        {
            models = ProjectOptions.ClaudeModels;
            efforts = new JsonArray([.. Models.Efforts.Select(e => (JsonNode?)e)]);
        }
        else
        {
            // opencode has its models from its own list, kept longer than a detection
            var opencode = spec.Id == CliCatalog.Opencode;
            var row = _c.ToolsDetector.Row(spec, models: !opencode);
            IEnumerable<string> ids;
            if (opencode)
            {
                (ids, error) = _c.Models(cli.Root).Get();
            }
            else
            {
                ids = (row["models"] as JsonArray ?? []).Select(JsonRead.Str);
                error = JsonRead.AsString(row["models_error"]) ?? JsonRead.AsString(row["error"])
                    ?? (JsonRead.AsString(row["state"]) == CliStates.Missing ? JsonRead.AsString(row["why"]) : null);
            }

            models = ids.Select(m => (m, m));
            efforts = row["efforts"]?.DeepClone();
        }

        var answer = new JsonObject
        {
            ["tool"] = spec.Id,
            ["name"] = spec.Name,
            ["models"] = new JsonArray([.. models.Select(m => (JsonNode?)new JsonObject { ["value"] = m.Id, ["label"] = m.Label })]),
            ["efforts"] = efforts,
        };
        if (error is { Length: > 0 })
        {
            answer["error"] = error;
        }

        return answer;
    }

    // the checks of a role of the project settings, with the CLI of the session as its tool
    private string? SessionModelError(HolderCli cli, CliToolSpec spec, JsonObject value, out string model, out string effort)
    {
        model = effort = string.Empty;
        var modelError = ProjectOptions.Check(new ProjectOption("model", OptionKind.Model), value["model"], out var checkedModel, spec.Id);
        var effortError = ProjectOptions.Check(new ProjectOption("effort", OptionKind.Effort), value["effort"], out var checkedEffort, spec.Id);
        if ((modelError ?? effortError) is { } error)
        {
            return error;
        }

        model = JsonRead.Str(checkedModel);
        effort = JsonRead.Str(checkedEffort);
        if (spec.Id != CliCatalog.Opencode)
        {
            return null;
        }

        // the levels of the catalogue hold only when the installed opencode has --variant
        return effort.Length > 0 && _c.ToolsDetector.Row(spec, models: false)["efforts"] is null
            ? L($"effort у {spec.Name} не настраивается: установленная версия его не принимает",
                $"{spec.Name} has no effort setting: the installed version does not take it")
            : ReviewerModelError(_c.Models(cli.Root), model);
    }

    // where the files of a message go: the files folder of the task (the one of add_files) when the session is one of
    // the task of the project, else <home>/sessions/files/<sid>/ (a coordinator chat, a session of no task)
    private string FilesFolder(JsonObject body, string sid, string? tid)
    {
        if (tid is { Length: > 0 } && JsonRead.AsString(body["project"]) is { Length: > 0 } project
            && _c.Projects.TryGetStore(project, out var store) && store.Task(tid) is { } t
            && TaskStates.SessionRoles.Any(r =>
                ((t["sessions"] as JsonObject)?[r] as JsonArray)?.OfType<JsonObject>().Any(e => JsonRead.AsString(e["id"]) == sid) == true))
        {
            return TaskControl.TaskFilesDir(store, tid);
        }

        return Path.Combine(_c.HostedSeams?.Home ?? AiflowPaths.Home(), "sessions", "files", sid);
    }

    // the holder session of value.sid and its CLI; 400 for a bad request, 404 for no such session
    private (int, JsonObject) SessionAction(Store? store, JsonObject body, Func<HolderCli, string, JsonObject, (int, JsonObject)> act)
    {
        var value = body["value"] as JsonObject ?? [];
        var sid = JsonRead.AsString(value["sid"]) ?? string.Empty;
        if (HostedSessions.ToolOf(sid) is null)
        {
            return Error(400, L($"некорректный id сессии: {sid}", $"invalid session id: {sid}"));
        }

        var seams = _c.HostedSeams;
        if (HostedSessions.Read(sid, seams?.Home) is not { } record)
        {
            return Error(404, L($"нет сессии {sid}", $"there is no session {sid}"));
        }

        // a launch fixed by the queue is a reviewer: only the queue writes to it, the panel shows it read only
        if (HolderCli.FixedLaunch(record))
        {
            return Error(409, L("сессию ревьюера ведёт очередь: здесь только просмотр", "the queue leads the reviewer session: it is view only"));
        }

        // the project of the session, not its folder: a task session works in a worktree, and the trust of the user is
        // for the main checkout
        var root = store?.Root ?? JsonRead.AsString(record["root"]) ?? JsonRead.AsString(record["cwd"]) ?? seams?.Home ?? AiflowPaths.Home();
        if (SessionClis.OwnerOf(sid, root, seams) is not HolderCli cli)
        {
            return Error(400, L("эта сессия не работает в держателе", "this session does not run in a holder"));
        }

        try
        {
            return act(cli, sid, value);
        }
        catch (AiflowError e)
        {
            return Error(409, e.Message);
        }
    }
}
