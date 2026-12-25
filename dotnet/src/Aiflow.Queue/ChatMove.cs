using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue;

/// <summary>
/// A chat goes on in a session of another CLI, because the user picked one for it: a role of a task, the coordinator of a
/// project, the aiflow coordinator. The new session gets the conversation as text (<see cref="Handover"/>) and starts with
/// its first message; the old one is stopped, and the queue does not resume it. A refusal is an <see cref="AiflowError"/>
/// and changes nothing.
/// </summary>
public static class ChatMove
{
    /// <summary>How long a move waits for a pass of the queue.</summary>
    public const double WaitSeconds = 20;

    /// <summary>
    /// Moves the chat <paramref name="sid"/> of the project of <paramref name="store"/> from <paramref name="own"/> to
    /// <paramref name="target"/>; returns the new session. Only a chat that the queue works with now can move: the last
    /// session of a role of a task (<paramref name="task"/> is the one to look at first) or the coordinator chat.
    /// </summary>
    public static string Project(Store store, HolderCli own, HolderCli target, string sid, string? model, string? effort,
        string? task = null, TimeProvider? clock = null, double waitSeconds = WaitSeconds)
    {
        Check(own, target, sid);
        var gate = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, clock);
        if (!gate.Acquire(waitSeconds))
        {
            throw new AiflowError(Lang.L("очередь занята, попробуйте ещё раз", "the queue is busy, try again"));
        }

        try
        {
            var markPath = Coordinator.MarkPath(store);
            if (AiflowJson.Read(markPath) is JsonObject mark && JsonRead.AsString(mark["sid"]) == sid)
            {
                var moved = Move(own, target, sid, old => Spec(old, model, effort) with { System = Coordinator.System(store) }, next =>
                {
                    mark["sid"] = next;
                    mark["session_id"] = target.SessionId(next);
                    AiflowJson.Write(markPath, mark);
                });
                Usage.TrackCoordinator(store, target.SessionId(moved), moved, clock);
                return moved;
            }

            var (t, roles) = Place(store, sid, task) ?? throw NotCurrent();
            return ProjectTask(store, own, target, sid, model, effort, t, roles, clock);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Moves the aiflow coordinator chat of <paramref name="home"/>, as <see cref="Project"/> does.</summary>
    public static string Home(string home, HolderCli own, HolderCli target, string sid, string? model, string? effort,
        double waitSeconds = WaitSeconds)
    {
        Check(own, target, sid);
        var gate = HomeCoordinator.Gate(home);
        if (!gate.Acquire(waitSeconds))
        {
            throw new AiflowError(Lang.L("координатор aiflow сейчас открывается, попробуйте ещё раз",
                "the aiflow coordinator is being opened now, try again"));
        }

        try
        {
            var markPath = Path.Combine(home, HomeCoordinator.MarkFile);
            if (AiflowJson.Read(markPath) is not JsonObject mark || JsonRead.AsString(mark["sid"]) != sid)
            {
                throw NotCurrent();
            }

            var setting = JsonRead.AsString(mark[HomeCoordinator.SettingField]) ?? own.Tool;
            return Move(own, target, sid, old => Spec(old, model, effort) with { System = HomeCoordinator.System(home, target.Tool) },
                next => HomeCoordinator.Write(markPath, next, target.SessionId(next), setting));
        }
        finally
        {
            gate.Release();
        }
    }

    private static string ProjectTask(Store store, HolderCli own, HolderCli target, string sid, string? model, string? effort,
        JsonObject t, List<string> roles, TimeProvider? clock)
    {
        var role = roles[^1]; // the worker, when the planner went on as the worker
        var window = Models.ContextChoice(store.Config(), t, role);
        JsonObject? entry = null;
        var moved = Move(own, target, sid, old => Spec(old, model, effort) with
        {
            Window = window,
            WindowDefault = window,
            WindowSetting = Dispatcher.WindowSetting(t, role),
            CacheSetting = Dispatcher.CacheSetting(t, role),
        }, next =>
        {
            var last = Dispatcher.Cur(t, role)!;
            entry = new JsonObject
            {
                ["id"] = next,
                ["name"] = last["name"]?.DeepClone(),
                ["started_at"] = Time.Iso(clock ?? TimeProvider.System),
                ["session_id"] = target.SessionId(next),
                ["tool"] = target.Tool,
                ["continues"] = sid,
            };
            if (JsonRead.Truthy(last["cwd"]))
            {
                entry["cwd"] = last["cwd"]!.DeepClone();
            }

            if (window > 0)
            {
                entry["window"] = window;
            }

            if (model is { Length: > 0 })
            {
                entry["model"] = model;
            }

            if (effort is { Length: > 0 })
            {
                entry["effort"] = effort;
            }

            foreach (var r in roles)
            {
                ((JsonArray)t["sessions"]![r]!).Add(entry.DeepClone());
            }

            Forget(t, sid, next);
            store.SaveTask(t);
        });
        foreach (var r in roles)
        {
            store.Log(JsonRead.Str(t["id"]), new JsonObject { ["launched"] = entry!.DeepClone(), ["role"] = r });
        }

        return moved;
    }

    // what the task keeps of the old session: its question and the counts of its failures say nothing of the new one; the
    // pause after a limit goes on, and its end wakes the new session
    private static void Forget(JsonObject t, string sid, string next)
    {
        foreach (var key in new[] { "waits", TaskKeys.LimitHits })
        {
            if (JsonRead.AsString((t[key] as JsonObject)?["sid"]) == sid)
            {
                t.Remove(key);
            }
        }

        (t[TaskKeys.ApiRetries] as JsonObject)?.Remove(sid);
        if (t[TaskKeys.LimitStopped] is JsonObject limit && JsonRead.AsString(limit["sid"]) == sid)
        {
            limit["sid"] = next;
        }
    }

    // the task whose role the session leads now, with every such role: a planner that went on as the worker has two
    private static (JsonObject Task, List<string> Roles)? Place(Store store, string sid, string? task)
    {
        List<string> Roles(JsonObject t) => [.. TaskStates.SessionRoles.Where(r => JsonRead.AsString(Dispatcher.Cur(t, r)?["id"]) == sid)];
        if (task is { Length: > 0 } && store.Task(task) is { } named && Roles(named) is { Count: > 0 } own)
        {
            return (named, own);
        }

        foreach (var t in store.Tasks())
        {
            if (Roles(t) is { Count: > 0 } roles)
            {
                return (t, roles);
            }
        }

        return null;
    }

    // before the lock: a check of the CLI can start a program, and a pass of the queue must not wait for it
    private static void Check(HolderCli own, HolderCli target, string sid)
    {
        if ((target.StartError() ?? own.LeaveError(sid)) is { } error)
        {
            throw new AiflowError(error);
        }
    }

    // only what the old session is and where it works goes along; the rest comes from its place
    private static LaunchSpec Spec(JsonObject old, string? model, string? effort) => new()
    {
        Agent = JsonRead.AsString(old["agent"]),
        Name = JsonRead.Str(old["name"]),
        Cwd = JsonRead.AsString(old["cwd"]),
        Mode = JsonRead.AsString(old["mode"]),
        Dirs = old["dirs"] is JsonArray dirs ? [.. dirs.Select(JsonRead.Str)] : null,
        Model = model,
        Effort = effort,
    };

    // the new record, then the end of the old session, then the place (`take`): until the old one is stopped the new one is
    // not known to anybody, and after a crash between the two the queue resumes the old one
    private static string Move(HolderCli own, HolderCli target, string sid, Func<JsonObject, LaunchSpec> spec, Action<string> take)
    {
        var name = CliCatalog.Find(target.Tool)?.Name ?? target.Tool;
        if (own.CloseToLeave(sid, Lang.L($"Чат продолжается в {name}", $"The chat goes on in {name}")) is { } busy)
        {
            throw new AiflowError(busy);
        }

        // read after the close: the holder has written its last events
        var old = HostedSessions.Read(sid, own.Seams.Home)
            ?? throw new AiflowError(Lang.L($"нет сессии {sid}", $"there is no session {sid}"));
        var (next, output) = target.Receive(old, spec(old));
        if (next is null)
        {
            throw new AiflowError(output);
        }

        try
        {
            if (own.Retire(sid) is { } late)
            {
                throw new AiflowError(late);
            }

            take(next);
            return next;
        }
        catch (Exception e) when (e is AiflowError or IOException or UnauthorizedAccessException or JsonException)
        {
            target.Rm(next);
            throw e as AiflowError ?? new AiflowError(e.Message);
        }
    }

    private static AiflowError NotCurrent() => new(Lang.L("этот чат уже не ведёт работу: в другой харнесс переходит только текущая сессия",
        "this chat does not lead the work any more: only the current session can go to another harness"));
}
