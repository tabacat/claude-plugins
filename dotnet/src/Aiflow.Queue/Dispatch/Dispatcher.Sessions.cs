using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>The sessions: launch, wake, remind, resume, adopt and retire.</summary>
public partial class Dispatcher
{
    /// <summary>The session was just woken: its snapshot in this pass is old, the counters start over.</summary>
    public void Touch(JsonObject t, string role)
    {
        var e = Cur(t, role);
        if (e is not null)
        {
            e["resumed_at"] = Iso();
        }

        t["state_at"] = Iso();
    }

    /// <summary>The session was woken less than two minutes ago.</summary>
    public bool Fresh(JsonObject? e) => e is not null && JsonRead.Truthy(e["resumed_at"]) && AgeMinutes(e["resumed_at"]) < 2;

    // the resumed session is failed again: a resume clears that state, so in a map read now it is not the old one
    private bool DiedAgain(JsonObject e)
    {
        var id = JsonRead.Str(e["id"]);
        return JsonRead.AsString(Clis.Of(id).Sessions().GetValueOrDefault(id)?["state"]) == "failed";
    }

    /// <summary>The session ended its turn without a report: remind it once, only then call a human.</summary>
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
            if (HeldWake(t, role))
            {
                return;
            }

            if (role == "worker" && !Withdraw(t, keepRecord: true))
            {
                return; // its round could enable auto-merge before it ended: the next pass reminds it
            }

            var id = JsonRead.Str(t["id"]);
            var finish = P.ResumeFinish.GetValueOrDefault(state, "Report by your instructions.")
                .Replace("{id}", id, StringComparison.Ordinal)
                .Replace("{pr}", JsonRead.Str(t["pr"]), StringComparison.Ordinal);
            var text = $"You ended your turn on task {id} without a final report, so the queue does not know the "
                + "result. If the work is not complete, complete it. If you need a reply or a decision from a human, "
                + $"run aiflow report {id} --role {role} --status blocked --summary \"<what you need>\". " + finish
                + P.GoalRefusedNote(t);
            if (Wake(t, role, text, why: "nudge"))
            {
                t.Remove("goal_refused");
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
    /// The recorded question of a session (<c>waits</c>) goes when the session works again: it got an answer.
    /// Otherwise, after its next turn, the panel would show the old question again. A question of the card also goes
    /// when the session does not wait any more: while it is recorded, a planner holds no concurrency slot.
    /// </summary>
    public void ForgetAnsweredWait(JsonObject t)
    {
        if (JsonRead.Or(t["waits"], null) is JsonObject w)
        {
            var state = JsonRead.AsString(Sessions.GetValueOrDefault(JsonRead.Str(w["sid"]))?["state"]);
            if (state == "working" || (JsonRead.Truthy(w["ask"]) && state != "blocked"))
            {
                t.Remove("waits");
            }
        }
    }

    /// <summary>The question that the session waits an answer to in the card of its chat; null when there is none.</summary>
    public string? QuestionOf(JsonObject? e) =>
        e is not null && SState(e) == "blocked" ? JsonRead.AsString(Sess(e)?["question"]) : null;

    // nobody watches a goal: its sessions and the tasks of its rounds decide themselves
    private static bool InGoal(JsonObject t) => JsonRead.AsString(t["kind"]) == "goal" || JsonRead.Truthy(t["goal"]);

    /// <summary>The session waits for an answer: always tell the human; also check that it is not a limit.</summary>
    public void Blocked(JsonObject t, string role, JsonObject e)
    {
        if (StoppedByLimit(t, role, e))
        {
            return; // the turn ended with a limit error: not a question to a human, the queue resumes the session
        }

        var id = JsonRead.Str(t["id"]);
        var question = QuestionOf(e);
        if (AnswerPathAsk(t, role, e))
        {
            return; // a task of a goal asked for a protected path: aiflow answers, not the user
        }

        if (question is not null && InGoal(t))
        {
            // the message of the queue withdraws the question; a session woken just now can still look blocked
            var text = $"Nobody will answer the question of task {id}: it belongs to a goal, which runs unattended. "
                + "Take the option that you recommend, record the decision and its reason (in the plan or the PR), go "
                + "on and do not ask again.";
            if (Fresh(e) || HeldWake(t, role))
            {
                return;
            }

            if (Wake(t, role, text, why: "goal_questions"))
            {
                Touch(t, role);
                return;
            }
        }

        // a turn or a start that failed asks nothing: its error says why the session stands
        var askedFor = JsonRead.Or(Sess(e)?["waitingFor"], JsonRead.Or(Sess(e)?["error"], null));
        var w = askedFor is null ? Lang.L("ответ", "a reply") : JsonRead.Str(askedFor);
        var who = role switch
        {
            "planner" => Lang.L("планировщик", "the planner"),
            DesignStage.Role => Lang.L("дизайнер", "the designer"),
            _ => role,
        };
        // what exactly it waits for is in its last message: without it the panel shows only "the session waits"
        var said = question ?? Transcripts.LastWords(SessionUuid(e));
        var waits = new JsonObject { ["sid"] = e["id"]?.DeepClone(), ["text"] = said };
        if (question is not null)
        {
            waits["ask"] = true;
        }

        t["waits"] = waits;
        NotePathAsk(t, said);
        var head = question is not null
            ? Lang.L($"{id}: {who} спрашивает вас", $"{id}: {who} has a question for you")
            : Lang.L($"{id}: {who} ждёт вас в своей сессии ({w})", $"{id}: {who} needs you in its session ({w})");
        Emit(t, "needs_input", head + (said.Length > 0 ? $": {HumanCodes.ShortReason(said, 200)}" : string.Empty),
            key: $"blocked:{JsonRead.Str(e["id"])}:{(askedFor is null ? "ответ" : JsonRead.Str(askedFor))}");
        CheckLimit(e, t);
    }

    /// <summary>
    /// Resume the same session of the role. <paramref name="auto"/>: the monitor itself, at most <c>auto_resume</c>
    /// times in a row.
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
        var id = JsonRead.Str(t["id"]);
        var verb = auto ? Lang.L("возобновлена автоматически", "resumed automatically") : Lang.L("возобновлена", "resumed");
        Emit(t, "resumed", Lang.L($"{id}: сессия {role} {verb} ({why})", $"{id}: the {role} session {verb} ({why})"),
            key: $"resumed:{role}:{Iso()}");
        return true;
    }

    /// <summary>The session stopped or is gone: an automatic resume first, a human otherwise.</summary>
    public void Lost(JsonObject t, string role, string state, string why, string reason)
    {
        var e = Cur(t, role);
        if (Fresh(e) && !DiedAgain(e!))
        {
            return; // just resumed: the session map of this pass can still show the old state
        }

        if (StoppedByLimit(t, role, e))
        {
            return;
        }

        // no resume is left: the next step is a new designer, which is a start, or a human, which waits for no permission
        var held = Count(SetDefaultObject(t, "auto_resumed"), role) < Count(Cfg, "auto_resume")
            ? HeldWake(t, role)
            : role == DesignStage.Role && NewDesignerLeft(t) && HeldLaunch(t, role, Models.DesignerChoice(Cfg, t).Model);
        if (held)
        {
            return;
        }

        if (role == "worker" && !Withdraw(t, keepRecord: true))
        {
            return;
        }

        if (!TryResume(t, role, state, why, auto: true) && !(role == DesignStage.Role && DesignerAnew(t, why)))
        {
            ToHuman(t, reason, "session");
        }
    }

    // -- launching

    /// <summary>
    /// Starts a session of the role. <paramref name="agent"/> is the plugin agent instead of the one named as the role:
    /// an interactive session is the role worker with the agent session. The caller asks <see cref="HeldLaunch"/> first.
    /// </summary>
    public bool Launch(JsonObject t, string role, string prompt, JsonNode? model = null, JsonNode? effort = null,
        string? agent = null)
    {
        var id = JsonRead.Str(t["id"]);
        if ((Q["pauses"] as JsonObject)?["integration_red"] is JsonObject red && JsonRead.Truthy(red) && role == "worker"
            && !JsonRead.Truthy(t["base_fix"]))
        {
            // otherwise the worker, seeing the failed tests of the base branch, fixes them in its PR: a second fix
            var note = JsonRead.Str(JsonRead.Or(red["note"], JsonValue.Create(string.Empty)));
            prompt += $"\nThe CI of the base branch {BaseBranch} is red now"
                + (note.StartsWith("http", StringComparison.Ordinal) ? $" ({JsonRead.Str(red["note"])})" : string.Empty)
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
            Model = JsonRead.AsString(model),
            Effort = JsonRead.AsString(effort),
            Worktree = id,
            Mode = JsonRead.AsString(Cfg["permission_mode"]),
            Window = window,
            WindowDefault = window,
            WindowSetting = WindowSetting(t, role),
            CacheSetting = CacheSetting(t, role),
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
            PauseUntrusted(output);
            t.Remove("launching");
            Store.Log(id, new JsonObject { ["launch_failed"] = Tail(output, 800) });
            Emit(t, "error", Lang.L($"{id}: не удалось запустить {role}: {Tail(output, 200)}",
                $"{id}: could not start the {role}: {Tail(output, 200)}"), key: $"launchfail:{role}:{Tail(output, 60)}");
            return false;
        }

        var first = !(t["sessions"] as JsonObject ?? []).Any(x => JsonRead.Truthy(x.Value));
        Adopt(t, role, sid, name, model, effort, window);
        if (first && (Cfg["worktree_setup"] as JsonArray ?? []).Any(c => JsonRead.Str(c).Trim().Length > 0))
        {
            // Only for a new task: in the worktree of a running task the worker can be building the project, and a
            // reinstall of the dependencies under it would break the build.
            t["setup"] = new JsonObject { ["wanted"] = Iso() };
            SetupWorktree(t); // at once: while the session reads the task, the packages are restored
        }

        return true;
    }

    // the project setting the window of the session comes from; empty when the task names its own size
    internal static string WindowSetting(JsonObject t, string role) =>
        JsonRead.Truthy(t[$"{role}_context"]) ? string.Empty : role + "_context";

    // the project option with the prompt cache lifetime of the session. Empty: a goal, a discussion, a question and an
    // interactive session wait for a person or for a round of tasks, one hour suits them; other roles have no option
    internal static string CacheSetting(JsonObject t, string role)
    {
        var kind = JsonRead.AsString(t["kind"]) ?? string.Empty;
        return role switch
        {
            "planner" when kind != "goal" && !TaskStates.TalkKinds.Contains(kind) => "planner_cache_ttl",
            "worker" when !TaskStates.IsInteractive(t) => "worker_cache_ttl",
            _ => string.Empty,
        };
    }

    // Claude Code was not started in an untrusted folder: the queue waits for the user
    private void PauseUntrusted(string output)
    {
        if (output.Contains("not trusted", StringComparison.OrdinalIgnoreCase))
        {
            Pause("trust", null, Lang.L("папка репозитория не помечена как доверенная: "
                + "откройте в ней claude интерактивно и примите доверие, затем aiflow resume",
                "the repository folder is not trusted: open claude in it interactively "
                + "and accept the trust prompt, then run aiflow resume"));
        }
    }

    /// <summary>The command that opens the session of the entry in a terminal, for the texts of the events.</summary>
    public string OpenHint(JsonObject? entry)
    {
        var sid = JsonRead.Str(entry?["id"]);
        if (HostedSessions.ToolOf(sid) is null)
        {
            return $"claude --resume {SessionUuid(entry)}".TrimEnd(); // of an older aiflow: Claude Code opens it itself
        }

        // a session of `aiflow agent-host` (an older one, a CLI the user added) has no channel to type into
        return HostedSessions.Read(sid) is { } record && !HolderEvents.IsFormat(record)
            ? $"aiflow session-view {sid}"
            : $"aiflow session-events {sid} --chat";
    }

    /// <summary>Adds a new session entry of the role.</summary>
    public void Adopt(JsonObject t, string role, string sid, string name, JsonNode? model = null, JsonNode? effort = null,
        long window = 0)
    {
        var cli = Clis.Of(sid);
        var entry = new JsonObject
        {
            ["id"] = sid,
            ["name"] = name,
            ["started_at"] = Iso(),
            ["session_id"] = cli.SessionId(sid),
            ["tool"] = cli.Tool,
        };

        if (window > 0)
        {
            entry["window"] = window; // the context window the session was started with: the console's context share
        }

        if (JsonRead.Truthy(model))
        {
            entry["model"] = model!.DeepClone();
        }

        if (JsonRead.Truthy(effort))
        {
            entry["effort"] = effort!.DeepClone();
        }

        SetDefaultArray(SetDefaultObject(t, "sessions"), role).Add(entry);
        t.Remove("launching");
        Store.Log(JsonRead.Str(t["id"]), new JsonObject { ["launched"] = entry.DeepClone(), ["role"] = role });
    }

    /// <summary>
    /// Stop the earlier sessions of each role that still live and idle (a retry started a new one). Their conversations
    /// stay.
    /// </summary>
    public void RetireForks(JsonObject t)
    {
        foreach (var (role, node) in t["sessions"] as JsonObject ?? [])
        {
            var list = node as JsonArray ?? [];
            foreach (var e in list.Take(Math.Max(0, list.Count - 1)).OfType<JsonObject>())
            {
                var s = Sess(e);
                if (s is not null && JsonRead.Truthy(s["pid"]) && JsonRead.AsString(s["state"]) is "blocked" or "done"
                    && Clis.Of(JsonRead.Str(e["id"])).Stop(JsonRead.Str(e["id"])))
                {
                    s["state"] = "stopped";
                    s.Remove("pid");
                    Store.Log(JsonRead.Str(t["id"]), new JsonObject { ["retired"] = e["id"]?.DeepClone(), ["role"] = role });
                }
            }
        }
    }

    /// <summary>
    /// The last session of each role of the open tasks that an older aiflow started as a background session of Claude
    /// Code: no list has it, so its transcript says its state. A turn that ended with an answer is <c>done</c>; else the
    /// session is <c>stopped</c>, a lost one, and the queue resumes it.
    /// </summary>
    private void AddOldSessions(List<JsonObject> tasks)
    {
        foreach (var t in tasks.Where(t => !TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty)))
        {
            foreach (var (role, _) in t["sessions"] as JsonObject ?? [])
            {
                if (Cur(t, role) is not { } e || !IsOld(e) || Sessions.ContainsKey(JsonRead.Str(e["id"])))
                {
                    continue;
                }

                var uuid = JsonRead.AsString(JsonRead.Or(e["session_id"], null));
                Sessions[JsonRead.Str(e["id"])] = new JsonObject
                {
                    ["id"] = e["id"]!.DeepClone(),
                    ["state"] = Transcripts.TurnFinished(uuid) ? "done" : "stopped",
                    ["sessionId"] = uuid,
                    ["updatedAt"] = Transcripts.WrittenAt(uuid, _clock),
                };
            }
        }
    }

    // a background session of Claude Code that an older aiflow started: its id has no tool prefix
    private static bool IsOld(JsonObject e) => JsonRead.Truthy(e["id"]) && HostedSessions.ToolOf(JsonRead.Str(e["id"])) is null;

    // stops the background sessions of an older aiflow, each once; true: one was stopped now, its process still exits
    private bool StopOldSessions(JsonObject t)
    {
        var old = (t["sessions"] as JsonObject ?? [])
            .SelectMany(kv => (kv.Value as JsonArray ?? []).OfType<JsonObject>())
            .Where(e => IsOld(e) && !JsonRead.Truthy(e["stopped_at"]))
            .ToList();
        foreach (var e in old)
        {
            StopOld(e);
        }

        return old.Count > 0;
    }

    // no error when it fails: the session is most often gone already
    private void StopOld(JsonObject e)
    {
        Clis.Of(JsonRead.Str(e["id"])).Stop(JsonRead.Str(e["id"]));
        e["stopped_at"] = Iso();
    }

    // the plugin agent of a session, as its launch named it: an interactive session is a worker with its own agent, and a
    // planner that did the task itself stays in the list of the worker with its name
    private static string AgentOf(JsonObject t, string role, JsonObject entry)
    {
        var name = JsonRead.AsString(entry["name"]) ?? string.Empty;
        var started = name.Contains(':') ? name[..name.IndexOf(':')] : role;
        return "aiflow:" + (started == "planner" ? started : role == "worker" && TaskStates.IsInteractive(t) ? "session" : role);
    }

    /// <summary>
    /// Continue the conversation of the role's session with a new turn, in the same session. A session of an older
    /// aiflow goes on in a new one with the same conversation. <paramref name="why"/> is why it is woken (<c>nudge</c>,
    /// <c>resume</c>, <c>report</c> …): it goes into the entry of the new session. The caller asks <see cref="HeldWake"/>
    /// first.
    /// </summary>
    public bool Wake(JsonObject t, string role, string prompt, string? why = null)
    {
        var entry = Cur(t, role);
        var sidFull = JsonRead.AsString(JsonRead.Or(entry?["session_id"], null));
        if (entry is not null && string.IsNullOrEmpty(sidFull))
        {
            sidFull = JsonRead.AsString(JsonRead.Or(Sess(entry)?["sessionId"], null));
        }

        if (entry is null || string.IsNullOrEmpty(sidFull))
        {
            return false;
        }

        var id = JsonRead.Str(t["id"]);
        var oldId = JsonRead.Str(entry["id"]);
        var cwd = JsonRead.AsString(JsonRead.Or(entry["cwd"], Sess(entry)?["cwd"]));
        // the CLI of the entry, whatever the settings say now
        var cli = Clis.Of(oldId);
        if (IsOld(entry))
        {
            StopOld(entry); // two processes on one conversation would write one transcript
        }

        var (model, effort) = SessionModel(t, role, entry);
        var defaultName = $"{role}: {id}";
        var window = Models.ContextChoice(Cfg, t, role);
        var dirs = AttachedFolders.ForRole(Cfg, role).Dirs;
        var (newId, output) = cli.Resume(sidFull, prompt, new LaunchSpec
        {
            Agent = AgentOf(t, role, entry),
            Mode = JsonRead.AsString(Cfg["permission_mode"]),
            Cwd = cwd,
            Model = JsonRead.AsString(model),
            Effort = JsonRead.AsString(effort),
            Window = window,
            WindowDefault = window,
            WindowSetting = WindowSetting(t, role),
            CacheSetting = CacheSetting(t, role),
            Name = JsonRead.AsString(JsonRead.Or(entry["name"], null)) ?? defaultName,
            Dirs = dirs.Count > 0 ? dirs : null,
        });
        if (!string.IsNullOrEmpty(newId) && newId != oldId)
        {
            Adopt(t, role, newId, entry.ContainsKey("name") ? JsonRead.Str(entry["name"]) : defaultName, model, effort, window);
            var fresh = Cur(t, role)!;
            if (!string.IsNullOrEmpty(cwd))
            {
                fresh["cwd"] = cwd;
            }

            if (!string.IsNullOrEmpty(why))
            {
                fresh["why"] = why;
            }

            // the new session has the conversation of the earlier one: by this the panel opens it instead of the stopped one
            fresh["continues"] = oldId;
        }
        else if (string.IsNullOrEmpty(newId))
        {
            PauseUntrusted(output);
            Store.Log(id, new JsonObject { ["resume_failed"] = Tail(output, 800) });
            return false;
        }

        Store.Log(id, new JsonObject { ["woke"] = role });
        return true;
    }

    /// <summary>
    /// The model and effort the session was started with. Entries of old versions have none: then by the settings; the
    /// session of a planner that did the task itself was started as a planner.
    /// </summary>
    public (JsonNode? Model, JsonNode? Effort) SessionModel(JsonObject t, string role, JsonObject entry)
    {
        if (JsonRead.Truthy(entry["model"]))
        {
            return (entry["model"], entry["effort"]);
        }

        if (role == DesignStage.Role)
        {
            return Models.DesignerChoice(Cfg, t);
        }

        var asPlanner = role == "planner" || JsonRead.Str(JsonRead.Or(entry["name"], JsonValue.Create(string.Empty)))
            .StartsWith("planner:", StringComparison.Ordinal);
        if (asPlanner)
        {
            var kind = JsonRead.AsString(t["kind"]);
            var ask = kind == "ask";
            var talk = kind is not null && TaskStates.TalkKinds.Contains(kind);
            return Models.PlannerChoice(Cfg, t, talk ? TalkDefault(ask) : null);
        }

        return Models.WorkerChoice(Cfg, t);
    }

    // the model of a talk task (discuss or ask) when the task does not name one
    private (JsonNode? Model, JsonNode? Effort) TalkDefault(bool ask) => (
        JsonRead.Or(Cfg[ask ? "ask_model" : "discuss_model"], JsonValue.Create(ask ? "sonnet" : "opus")),
        JsonRead.Or(Cfg[ask ? "ask_effort" : "discuss_effort"], null));

    /// <summary>A launch whose answer was lost is found among the sessions by its name.</summary>
    public void ResolveLaunching(JsonObject t)
    {
        if (JsonRead.Or(t["launching"], null) is not JsonObject info)
        {
            return;
        }

        foreach (var (sid, s) in Sessions)
        {
            if (JsonNode.DeepEquals(s["name"], info["name"]))
            {
                var role = JsonRead.Str(info["role"]);
                var (model, effort) = SessionModel(t, role, []);
                Adopt(t, role, sid, JsonRead.Str(info["name"]), model, effort, Models.ContextChoice(Cfg, t, role));
                return;
            }
        }

        if (AgeMinutes(info["at"]) > 5)
        {
            t.Remove("launching");
        }
    }

    /// <summary>Fills in the full id and the folder of each session, once.</summary>
    public void FillSessionIds(JsonObject t)
    {
        foreach (var (_, list) in t["sessions"] as JsonObject ?? [])
        {
            foreach (var e in (list as JsonArray ?? []).OfType<JsonObject>())
            {
                var s = Sessions.GetValueOrDefault(JsonRead.Str(e["id"]));
                if (s is not null && !JsonRead.Truthy(e["session_id"]) && JsonRead.Truthy(s["sessionId"]))
                {
                    e["session_id"] = s["sessionId"]!.DeepClone();
                }

                if (s is not null && JsonRead.Truthy(s["cwd"]) && !JsonRead.Truthy(e["cwd"]))
                {
                    e["cwd"] = s["cwd"]!.DeepClone(); // to wake in the same worktree (kept once)
                }
            }
        }
    }

    /// <summary>
    /// The session has an open question or a permission request in its chat, and the user can answer it. Nobody watches
    /// the tasks of a goal: their questions wait for no one.
    /// </summary>
    private static bool AsksUser(JsonObject t, JsonObject? session) =>
        JsonRead.AsString(session?["state"]) == "blocked" && JsonRead.Truthy(session?["waitingFor"]) && !InGoal(t);

    /// <summary>
    /// Close the wait of sessions whose question no longer waits for anyone (the plan is approved, the task is
    /// finished). The conversation stays. Without <paramref name="roles"/> the task is finished: people go on talking in
    /// its sessions, so one that asks the user something in its chat keeps its question.
    /// </summary>
    public void Settle(JsonObject t, params string[] roles)
    {
        foreach (var role in roles.Length > 0 ? roles : TaskStates.SessionRoles)
        {
            foreach (var e in (JsonRead.Or((t["sessions"] as JsonObject)?[role], null) as JsonArray ?? []).OfType<JsonObject>())
            {
                if (roles.Length == 0 && AsksUser(t, Sess(e)))
                {
                    continue;
                }

                if (SState(e) == "blocked" && Clis.Of(JsonRead.Str(e["id"])).Stop(JsonRead.Str(e["id"])))
                {
                    if (Sessions.TryGetValue(JsonRead.Str(e["id"]), out var s))
                    {
                        s["state"] = "stopped";
                    }

                    Store.Log(JsonRead.Str(t["id"]), new JsonObject { ["settled"] = e["id"]?.DeepClone() });
                }
            }
        }
    }
}
