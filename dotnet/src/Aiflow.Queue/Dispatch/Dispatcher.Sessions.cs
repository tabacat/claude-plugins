using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>The sessions: launch, wake, remind, resume, adopt and retire.</summary>
public partial class Dispatcher
{
    /// <summary><c>touch</c>: the session was just woken: its snapshot in claude agents is old, the counters start over.</summary>
    public void Touch(JsonObject t, string role)
    {
        var e = Cur(t, role);
        if (e is not null)
        {
            e["resumed_at"] = Iso();
        }

        t["state_at"] = Iso();
    }

    /// <summary><c>fresh</c>: the session was woken less than two minutes ago.</summary>
    public bool Fresh(JsonObject? e) => e is not null && Py.Truthy(e["resumed_at"]) && AgeMinutes(e["resumed_at"]) < 2;

    /// <summary><c>nudge</c>: the session ended its turn without a report: remind it once, only then call a human.</summary>
    public void Nudge(JsonObject t, string role, string state, string reason)
    {
        var e = Cur(t, role);
        if (Fresh(e) || StoppedByLimit(t, role, e))
        {
            return;
        }

        var counts = SetDefaultObject(t, "nudged");
        if (Count(counts, role) < 1)
        {
            var id = Py.Str(t["id"]);
            var finish = P.ResumeFinish.GetValueOrDefault(state, "Report by your instructions.")
                .Replace("{id}", id, StringComparison.Ordinal)
                .Replace("{pr}", Py.Str(t["pr"]), StringComparison.Ordinal);
            var text = $"You ended your turn on task {id} without a final report, so the queue does not know the "
                + "result. If the work is not complete, complete it. If you need a reply or a decision from a human, "
                + $"run aiflow report {id} --role {role} --status blocked --summary \"<what you need>\". " + finish;
            if (Wake(t, role, text, why: "nudge"))
            {
                counts[role] = Count(counts, role) + 1;
                Touch(t, role);
                Emit(t, "nudged", Lang.L($"{id}: {role} закончил ход без отчёта — напомнили",
                    $"{id}: {role} ended its turn without a report — reminded it"), key: $"nudge:{role}:{Iso()}");
                return;
            }
        }

        ToHuman(t, reason, "silent");
    }

    /// <summary>
    /// <c>forget_answered_wait</c>: the recorded question of a session (<c>waits</c>) goes when the session works
    /// again: it got an answer. Otherwise, after its next turn, the panel would show the old question again.
    /// </summary>
    public void ForgetAnsweredWait(JsonObject t)
    {
        if (Py.Or(t["waits"], null) is JsonObject w
            && Py.AsString(Sessions.GetValueOrDefault(Py.Str(w["sid"]))?["state"]) == "working")
        {
            t.Remove("waits");
        }
    }

    /// <summary><c>blocked</c>: the session waits for an answer: always tell the human; also check that it is not a limit.</summary>
    public void Blocked(JsonObject t, string role, JsonObject e)
    {
        if (StoppedByLimit(t, role, e))
        {
            return; // the turn ended with a limit error: not a question to a human, the queue resumes the session
        }

        var id = Py.Str(t["id"]);
        var askedFor = Py.Or(Sess(e)?["waitingFor"], null);
        var w = askedFor is null ? Lang.L("ответ", "a reply") : Py.Str(askedFor);
        var who = role == "planner" ? Lang.L("планировщик", "the planner") : role;
        // what exactly it waits for is in its last message: without it the panel shows only "the session waits"
        var said = Transcripts.LastWords(SessionUuid(e));
        t["waits"] = new JsonObject { ["sid"] = e["id"]?.DeepClone(), ["text"] = said };
        NotePathAsk(t, said);
        Emit(t, "needs_input", Lang.L($"{id}: {who} ждёт вас в своей сессии ({w})", $"{id}: {who} needs you in its session ({w})")
            + (said.Length > 0 ? $": {HumanCodes.ShortReason(said, 200)}" : string.Empty),
            key: $"blocked:{Py.Str(e["id"])}:{(askedFor is null ? "ответ" : Py.Str(askedFor))}");
        CheckLimit(e, t);
    }

    /// <summary>
    /// <c>try_resume</c>: resume the same session of the role. <paramref name="auto"/>: the monitor itself, at most
    /// <c>auto_resume</c> times in a row.
    /// </summary>
    public bool TryResume(JsonObject t, string role, string state, string why, bool auto)
    {
        var e = Cur(t, role);
        if (e is null)
        {
            return false;
        }

        var counts = SetDefaultObject(t, "auto_resumed");
        if (auto)
        {
            if (Count(counts, role) >= Count(Cfg, "auto_resume"))
            {
                return false;
            }

            counts[role] = Count(counts, role) + 1;
        }

        if (!Wake(t, role, P.ResumePrompt(t, state, why, BaseBranch), why: "resume"))
        {
            return false;
        }

        Cur(t, role)!["resumed_at"] = Iso();
        var id = Py.Str(t["id"]);
        var verb = auto ? Lang.L("возобновлена автоматически", "resumed automatically") : Lang.L("возобновлена", "resumed");
        Emit(t, "resumed", Lang.L($"{id}: сессия {role} {verb} ({why})", $"{id}: the {role} session {verb} ({why})"),
            key: $"resumed:{role}:{Iso()}");
        return true;
    }

    /// <summary><c>lost</c>: the session stopped or is gone: an automatic resume first, a human otherwise.</summary>
    public void Lost(JsonObject t, string role, string state, string why, string reason)
    {
        var e = Cur(t, role);
        if (Fresh(e))
        {
            return; // just resumed: claude agents can still show the old state
        }

        if (StoppedByLimit(t, role, e))
        {
            return;
        }

        if (!TryResume(t, role, state, why, auto: true))
        {
            ToHuman(t, reason, "session");
        }
    }

    // -- launching

    /// <summary>
    /// <c>launch</c>: starts a session of the role. <paramref name="agent"/> is the plugin agent instead of the one
    /// named as the role: an interactive session is the role worker with the agent session.
    /// </summary>
    public bool Launch(JsonObject t, string role, string prompt, JsonNode? model = null, JsonNode? effort = null,
        string? agent = null)
    {
        var id = Py.Str(t["id"]);
        if ((Q["pauses"] as JsonObject)?["integration_red"] is JsonObject red && Py.Truthy(red) && role == "worker"
            && !Py.Truthy(t["base_fix"]))
        {
            // otherwise the worker, seeing the failed tests of the base branch, fixes them in its PR: a second fix
            var note = Py.Str(Py.Or(red["note"], JsonValue.Create(string.Empty)));
            prompt += $"\nThe CI of the base branch {BaseBranch} is red now"
                + (note.StartsWith("http", StringComparison.Ordinal) ? $" ({Py.Str(red["note"])})" : string.Empty)
                + ". Its repair is a separate task or the user's decision: do not correct that failure in "
                + "your PR. Tests that fail on the base branch for the same cause are not your regression.";
        }

        // the attached folders of the role: the prompt names them, --add-dir lets the session read them
        var folders = AttachedFolders.ForRole(Cfg, role);
        prompt += folders.Block;
        foreach (var f in folders.Missing)
        {
            Store.Log(id, new JsonObject { ["kind"] = "folder_missing", ["label"] = f.Label, ["path"] = f.Path, ["role"] = role });
        }

        if (role == "planner" && AttachedFolders.Times(Cfg) is { Count: > 0 } times)
        {
            // the reviewer marks a folder that changed after the plan was written
            t[TaskKeys.FolderTimes] = times;
        }

        var name = $"{role}: {id}";
        t["launching"] = new JsonObject { ["role"] = role, ["name"] = name, ["at"] = Iso() };
        Store.SaveTask(t);
        var window = Models.ContextChoice(Cfg, t, role);
        var spec = new LaunchSpec
        {
            Agent = $"aiflow:{agent ?? role}",
            Name = name,
            Prompt = prompt,
            Model = Py.AsString(model),
            Effort = Py.AsString(effort),
            Worktree = id,
            Mode = Py.AsString(Cfg["permission_mode"]),
            Window = window,
            WindowDefault = window,
            WindowSetting = role + "_context",
            Dirs = folders.Dirs.Count > 0 ? folders.Dirs : null,
        };
        IAgentCli? cli = null;
        var output = string.Empty;
        try
        {
            cli = Clis.For(Models.ToolChoice(Cfg, t, role));
        }
        catch (AiflowError e)
        {
            output = e.Message; // a CLI without sessions in the row: the launch fails with the cause
        }

        string? sid = null;
        if (cli is not null)
        {
            (sid, output) = cli.Launch(spec);
        }

        if (string.IsNullOrEmpty(sid))
        {
            if (output.Contains("not trusted", StringComparison.OrdinalIgnoreCase))
            {
                Pause("trust", null, Lang.L("папка репозитория не помечена как доверенная: "
                    + "откройте в ней claude интерактивно и примите доверие, затем aiflow resume",
                    "the repository folder is not trusted: open claude in it interactively "
                    + "and accept the trust prompt, then run aiflow resume"));
            }

            t.Remove("launching");
            Store.Log(id, new JsonObject { ["launch_failed"] = Tail(output, 800) });
            Emit(t, "error", Lang.L($"{id}: не удалось запустить {role}: {Tail(output, 200)}",
                $"{id}: could not start the {role}: {Tail(output, 200)}"), key: $"launchfail:{role}:{Tail(output, 60)}");
            return false;
        }

        var first = !(t["sessions"] as JsonObject ?? []).Any(x => Py.Truthy(x.Value));
        Adopt(t, role, sid, name, model, effort, window);
        if (first && (Cfg["worktree_setup"] as JsonArray ?? []).Any(c => Py.Str(c).Trim().Length > 0))
        {
            // Only for a new task: in the worktree of a running task the worker can be building the project, and a
            // reinstall of the dependencies under it would break the build.
            t["setup"] = new JsonObject { ["wanted"] = Iso() };
            SetupWorktree(t); // at once: while the session reads the task, the packages are restored
        }

        return true;
    }

    /// <summary>The command that opens the session in a terminal, for the texts of the events.</summary>
    public static string OpenHint(string sid)
    {
        if (HostedSessions.ToolOf(sid) is null)
        {
            return $"claude attach {sid}";
        }

        // a session of `aiflow agent-host` (an older one, a CLI the user added) has no channel to type into
        return HostedSessions.Read(sid) is { } record && !HolderEvents.IsFormat(record)
            ? $"aiflow session-view {sid}"
            : $"aiflow session-events {sid} --chat";
    }

    /// <summary><c>adopt</c>: a new session entry of the role.</summary>
    public void Adopt(JsonObject t, string role, string sid, string name, JsonNode? model = null, JsonNode? effort = null,
        long window = 0)
    {
        var entry = new JsonObject { ["id"] = sid, ["name"] = name, ["started_at"] = Iso(), ["session_id"] = null };
        if (HostedSessions.ToolOf(sid) is { } tool)
        {
            // a hosted session: its CLI stays with the entry, and its full id is the short one (the thread id of the
            // CLI is not a session of aiflow)
            entry["tool"] = tool;
            entry["session_id"] = sid;
        }

        if (window > 0)
        {
            entry["window"] = window; // the context window the session was started with: the console's context share
        }

        if (Py.Truthy(model))
        {
            entry["model"] = model!.DeepClone();
        }

        if (Py.Truthy(effort))
        {
            entry["effort"] = effort!.DeepClone();
        }

        SetDefaultArray(SetDefaultObject(t, "sessions"), role).Add(entry);
        t.Remove("launching");
        Store.Log(Py.Str(t["id"]), new JsonObject { ["launched"] = entry.DeepClone(), ["role"] = role });
    }

    /// <summary>
    /// <c>retire_forks</c>: stop the earlier sessions of each role that still live and idle. <see cref="Wake"/>
    /// continues the conversation with claude --resume --bg, which is a new session with the same name; the earlier
    /// one stayed a live process. claude stop does not delete the conversation.
    /// </summary>
    public void RetireForks(JsonObject t)
    {
        foreach (var (role, node) in t["sessions"] as JsonObject ?? [])
        {
            var list = node as JsonArray ?? [];
            foreach (var e in list.Take(Math.Max(0, list.Count - 1)).OfType<JsonObject>())
            {
                var s = Sess(e);
                if (s is not null && Py.Truthy(s["pid"]) && Py.AsString(s["state"]) is "blocked" or "done"
                    && Clis.Of(Py.Str(e["id"])).Stop(Py.Str(e["id"])))
                {
                    s["state"] = "stopped";
                    s.Remove("pid");
                    Store.Log(Py.Str(t["id"]), new JsonObject { ["retired"] = e["id"]?.DeepClone(), ["role"] = role });
                }
            }
        }
    }

    // one line of the service log: the queue continued the session with a new one, which displaces an attach to the old one
    private void LogHandoff(string task, string oldId, string newId, Attachment watched)
    {
#pragma warning disable CA1031 // a failing log never stops a wake
        try
        {
            Spawners.Log($"attach open: project={PanelLinks.ProjectKey(Root)} task={task} sid={newId} kind=resume by=queue-handoff "
                + $"from={oldId} watched={watched.ToString().ToLowerInvariant()}");
        }
        catch (Exception)
        {
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// <c>wake</c>: continue the conversation of the role's session with a new turn. <paramref name="why"/> is why
    /// it is woken (<c>WAKE_REASONS</c>): it goes into the entry of the new session.
    /// </summary>
    public bool Wake(JsonObject t, string role, string prompt, string? why = null)
    {
        var entry = Cur(t, role);
        var sidFull = Py.AsString(Py.Or(entry?["session_id"], null));
        if (entry is not null && string.IsNullOrEmpty(sidFull))
        {
            sidFull = Py.AsString(Py.Or(Sess(entry)?["sessionId"], null));
        }

        if (entry is null || string.IsNullOrEmpty(sidFull))
        {
            return false;
        }

        var id = Py.Str(t["id"]);
        var oldId = Py.Str(entry["id"]);
        var cwd = Py.AsString(Py.Or(entry["cwd"], Sess(entry)?["cwd"]));
        // The session is open in a terminal tab (claude attach). --resume copies a live session instead of continuing
        // it, and retire_forks stops the earlier one: the tab closed. So the tab of the new session is opened, but
        // only when the earlier tab was open in an external terminal: a console of the panel follows the continuation
        // by itself (continues), and an external tab for it would take the session out of the panel.
        // the CLI of the entry, whatever the settings say now
        var cli = Clis.Of(oldId);
        var watched = cli.Attached(oldId);
        var (model, effort) = SessionModel(t, role, entry);
        var defaultName = $"{role}: {id}";
        var window = Models.ContextChoice(Cfg, t, role);
        var dirs = AttachedFolders.ForRole(Cfg, role).Dirs;
        var (newId, output) = cli.Resume(sidFull, prompt, new LaunchSpec
        {
            Mode = Py.AsString(Cfg["permission_mode"]),
            Cwd = cwd,
            Model = Py.AsString(model),
            Effort = Py.AsString(effort),
            Window = window,
            WindowDefault = window,
            WindowSetting = role + "_context",
            Name = Py.AsString(Py.Or(entry["name"], null)) ?? defaultName,
            Dirs = dirs.Count > 0 ? dirs : null,
        });
        if (!string.IsNullOrEmpty(newId) && newId != oldId)
        {
            Adopt(t, role, newId, entry.ContainsKey("name") ? Py.Str(entry["name"]) : defaultName, model, effort, window);
            var fresh = Cur(t, role)!;
            if (!string.IsNullOrEmpty(cwd))
            {
                fresh["cwd"] = cwd;
            }

            if (!string.IsNullOrEmpty(why))
            {
                fresh["why"] = why;
            }

            // the new session is a copy of the earlier conversation: by this the panel opens it instead of the stopped one
            fresh["continues"] = oldId;
            LogHandoff(id, oldId, newId, watched);
            RetireForks(t);
            if (watched == Attachment.Panel)
            {
                Store.Log(id, new JsonObject { ["tab_in_panel"] = newId });
            }
            else if (watched == Attachment.External)
            {
                try
                {
                    Spawners.OpenTab(Root, t, newId);
                    Store.Log(id, new JsonObject { ["tab_reopened"] = newId });
                }
                catch (Exception e) // the tab is a convenience: the wake already happened
                {
                    Store.Log(id, new JsonObject { ["tab_reopen_failed"] = Head(e.Message, 300) });
                }
            }
        }
        else if (string.IsNullOrEmpty(newId))
        {
            Store.Log(id, new JsonObject { ["resume_failed"] = Tail(output, 800) });
            return false;
        }

        Store.Log(id, new JsonObject { ["woke"] = role });
        return true;
    }

    /// <summary>
    /// <c>session_model</c>: the model and effort the session was started with. Entries of old versions have none:
    /// then by the settings; the session of a planner that did the task itself was started as a planner.
    /// </summary>
    public (JsonNode? Model, JsonNode? Effort) SessionModel(JsonObject t, string role, JsonObject entry)
    {
        if (Py.Truthy(entry["model"]))
        {
            return (entry["model"], entry["effort"]);
        }

        var asPlanner = role == "planner" || Py.Str(Py.Or(entry["name"], JsonValue.Create(string.Empty)))
            .StartsWith("planner:", StringComparison.Ordinal);
        if (asPlanner)
        {
            var kind = Py.AsString(t["kind"]);
            var ask = kind == "ask";
            var talk = kind is not null && TaskStates.TalkKinds.Contains(kind);
            return Models.PlannerChoice(Cfg, t, talk ? TalkDefault(ask) : null);
        }

        return Models.WorkerChoice(Cfg, t);
    }

    // the model of a talk task (discuss or ask) when the task does not name one
    private (JsonNode? Model, JsonNode? Effort) TalkDefault(bool ask) => (
        Py.Or(Cfg[ask ? "ask_model" : "discuss_model"], JsonValue.Create(ask ? "sonnet" : "opus")),
        Py.Or(Cfg[ask ? "ask_effort" : "discuss_effort"], null));

    /// <summary><c>resolve_launching</c>: a launch whose answer was lost is found among the sessions by its name.</summary>
    public void ResolveLaunching(JsonObject t)
    {
        if (Py.Or(t["launching"], null) is not JsonObject info)
        {
            return;
        }

        foreach (var (sid, s) in Sessions)
        {
            if (JsonNode.DeepEquals(s["name"], info["name"]))
            {
                var role = Py.Str(info["role"]);
                var (model, effort) = SessionModel(t, role, []);
                Adopt(t, role, sid, Py.Str(info["name"]), model, effort, Models.ContextChoice(Cfg, t, role));
                return;
            }
        }

        if (AgeMinutes(info["at"]) > 5)
        {
            t.Remove("launching");
        }
    }

    /// <summary><c>fill_session_ids</c>: the full id and the folder of each session, once.</summary>
    public void FillSessionIds(JsonObject t)
    {
        foreach (var (_, list) in t["sessions"] as JsonObject ?? [])
        {
            foreach (var e in (list as JsonArray ?? []).OfType<JsonObject>())
            {
                var s = Sessions.GetValueOrDefault(Py.Str(e["id"]));
                if (s is not null && !Py.Truthy(e["session_id"]) && Py.Truthy(s["sessionId"]))
                {
                    e["session_id"] = s["sessionId"]!.DeepClone();
                }

                if (s is not null && Py.Truthy(s["cwd"]) && !Py.Truthy(e["cwd"]))
                {
                    e["cwd"] = s["cwd"]!.DeepClone(); // to wake in the same worktree (kept once)
                }
            }
        }
    }

    /// <summary>
    /// <c>settle</c>: close the wait of sessions whose question no longer waits for anyone (the plan is approved,
    /// the task is finished). claude stop does not delete the conversation.
    /// </summary>
    public void Settle(JsonObject t, params string[] roles)
    {
        foreach (var role in roles.Length > 0 ? roles : ["planner", "worker"])
        {
            foreach (var e in (Py.Or((t["sessions"] as JsonObject)?[role], null) as JsonArray ?? []).OfType<JsonObject>())
            {
                if (SState(e) == "blocked" && Clis.Of(Py.Str(e["id"])).Stop(Py.Str(e["id"])))
                {
                    if (Sessions.TryGetValue(Py.Str(e["id"]), out var s))
                    {
                        s["state"] = "stopped";
                    }

                    Store.Log(Py.Str(t["id"]), new JsonObject { ["settled"] = e["id"]?.DeepClone() });
                }
            }
        }
    }
}
