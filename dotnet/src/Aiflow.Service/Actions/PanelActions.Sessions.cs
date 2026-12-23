using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue;
using Aiflow.Server.Modes;
using Aiflow.Tools.Sessions;
using static Aiflow.Core.Lang;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>
/// The actions on a session in a holder: <c>session_send</c>, <c>session_unsend</c>, <c>session_answer</c>, <c>session_interrupt</c>,
/// <c>session_continue</c>, <c>session_window</c> (the compaction threshold of this session). The body is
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
    }

    // where the files of a message go: the files folder of the task (the one of add_files) when the session is one of
    // the task of the project, else <home>/sessions/files/<sid>/ (a coordinator chat, a session of no task)
    private string FilesFolder(JsonObject body, string sid, string? tid)
    {
        if (tid is { Length: > 0 } && JsonRead.AsString(body["project"]) is { Length: > 0 } project
            && _c.Projects.TryGetStore(project, out var store) && store.Task(tid) is { } t
            && ((string[])["planner", "worker"]).Any(r =>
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
