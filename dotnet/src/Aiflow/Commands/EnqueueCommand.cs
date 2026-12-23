using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Queue.Prompts;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary><c>aiflow enqueue</c>: checks the tasks of the call and puts them into the queue.</summary>
public static partial class EnqueueCommand
{
    /// <summary>Messages older than this many hours are not attached to a new task.</summary>
    public const int UserPromptsHours = 6;

    /// <summary>How many seconds the command waits for the planner sessions.</summary>
    public const double WaitSeconds = 60.0;

    public static int Run(CliContext c)
    {
        var a = c.Args;
        var homeRoot = c.Root;
        var root = c.Root;
        var project = a.Str("project");
        var then = a.Str("then");
        var splitOf = a.Str("split_of");
        var goalId = a.Str("goal");
        var homeName = CliContext.Name(homeRoot);
        if (!string.IsNullOrEmpty(goalId) && (!string.IsNullOrEmpty(project) && project != homeName || !string.IsNullOrEmpty(splitOf)))
        {
            throw new AiflowError("--goal: the tasks of a goal are queued in its own project, without --project and --split-of");
        }

        if (!string.IsNullOrEmpty(splitOf) && !string.IsNullOrEmpty(project) && project != homeName)
        {
            throw new AiflowError("--split-of: the parts stay in the project of the task that is split, do not give --project");
        }

        if (!string.IsNullOrEmpty(project) && project != homeName)
        {
            var others = Deps.Neighbours(root);
            if (!others.TryGetValue(project, out var otherRoot))
            {
                var names = string.Join(", ", others.Keys.Order(StringComparer.Ordinal));
                throw new AiflowError($"no project {project} in the aiflow service. Projects: " + (names.Length > 0 ? names : "none besides this one"));
            }

            root = otherRoot;
        }
        else
        {
            project = null;
        }

        if (!string.IsNullOrEmpty(then) && !JsonRead.Truthy(c.Store(homeRoot).Task(then)))
        {
            throw new AiflowError(L($"--then: нет задачи {then}", $"--then: no task {then}"));
        }

        var store = c.Store(root);
        if (!store.Initialized)
        {
            throw new AiflowError(L("репозиторий не инициализирован: aiflow init", "the repository is not set up: aiflow init"));
        }

        // bytes and an explicit UTF-8: on Windows the console input is in the ANSI code page, and Cyrillic from a
        // heredoc turns into garbage
        var tasks = ReadTasks(c, a.Str("file"), out var designAsked);
        var ids = tasks.Select(t => JsonRead.Str(t["id"])).ToList();
        if (ids.Count != ids.Distinct(StringComparer.Ordinal).Count())
        {
            throw new AiflowError(L("в пачке повторяются id задач", "task ids repeat in the batch"));
        }

        var single = string.IsNullOrEmpty(splitOf) && string.IsNullOrEmpty(goalId);
        if (tasks.Count > 1 && !a.Flag("separate") && single)
        {
            // The coordinator session lives for days and queues tasks by its memory of old rules: the command itself
            // keeps the rule "one message is one task", not only the text of the instructions.
            throw new AiflowError(
                $"{tasks.Count} tasks in one call, nothing is queued. One user message is one task: put small unrelated "
                + "things into ONE task and write its text as a numbered list (one PR, one planner session). "
                + "The current rules: /aiflow:intake (step 3), or `aiflow intake-rules` - read them again, "
                + "they change with updates. Repeat with --separate only if the user asked for separate tasks, "
                + "or each task is a feature of its own, or the tasks depend on each other (depends_on).");
        }

        if (tasks.Count == 1 && single)
        {
            // The coordinator retells the message in text and can drop the main point: the words of the user go
            // with the task whole. Not for several tasks: each would get a part that is not its own.
            if (UserMessage(homeRoot, JsonRead.Str(tasks[0]["text"]), c.Clock) is { } said)
            {
                tasks[0]["user_message"] = said;
            }
        }

        // the lock of the queue pass: the checks and the writes go in one piece
        var tickLock = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, c.Clock);
        if (!tickLock.Acquire(120))
        {
            throw new AiflowError(L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"));
        }

        var noDesign = new List<string>(); // why a task that asked for the interface design does not get it
        var resolved = new List<string>(); // dependencies named by an id alone and found in a neighbour project
        try
        {
            var existing = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var t in store.Tasks())
            {
                existing[JsonRead.Str(t["id"])] = t;
            }

            var parent = !string.IsNullOrEmpty(splitOf) ? existing.GetValueOrDefault(splitOf) : null;
            if (!string.IsNullOrEmpty(goalId))
            {
                var goal = existing.GetValueOrDefault(goalId);
                if (goal is null || JsonRead.Str(goal["kind"]) != "goal" || IsTerminal(goal))
                {
                    throw new AiflowError($"--goal: no goal {goalId} in work, nothing is queued");
                }

                // tasks queued while the goal session decides the round belong to the next round; tasks queued later
                // (after an amendment of the user) to the current one
                var n = (JsonRead.Int(JsonRead.Or(goal["goal_round"], 0)) ?? 0) + (JsonRead.Str(goal["state"]) == "goal_waiting" ? 0 : 1);
                foreach (var t in tasks)
                {
                    if (JsonRead.Str(t["kind"]) != "task")
                    {
                        throw new AiflowError($"--goal: {JsonRead.Str(t["id"])} is kind {JsonRead.Str(t["kind"])}; the tasks of a goal are ordinary tasks");
                    }

                    t["goal"] = goalId;
                    t["goal_round"] = n;
                }
            }

            if (!string.IsNullOrEmpty(splitOf))
            {
                if (parent is null || IsTerminal(parent))
                {
                    throw new AiflowError($"--split-of: no task {splitOf} in work, nothing is queued");
                }

                foreach (var t in tasks)
                {
                    // a part is the same task of the user: the design and the models go with it
                    t["split_of"] = splitOf;
                    foreach (var f in new[] { "ui", "goal", "goal_round" }.Concat(Models.ModelFields))
                    {
                        if (!JsonRead.Truthy(t[f]) && JsonRead.Truthy(parent[f]))
                        {
                            t[f] = parent[f]!.DeepClone();
                        }
                    }
                }
            }

            var fixer = existing.Values.FirstOrDefault(x => JsonRead.Truthy(x["base_fix"]) && !IsTerminal(x)) is { } fx ? JsonRead.Str(fx["id"]) : null;
            foreach (var t in tasks)
            {
                var tid = JsonRead.Str(t["id"]);
                if (existing.TryGetValue(tid, out var old) && !IsTerminal(old))
                {
                    throw new AiflowError(L($"задача {tid} уже есть в очереди", $"task {tid} is already in the queue"));
                }

                if (JsonRead.Truthy(t["base_fix"]) && fixer is not null)
                {
                    throw new AiflowError($"{fixer} already fixes the red base branch, nothing is queued. Add the user's "
                                          + $"words to it: aiflow amend {fixer} --file <file>");
                }

                var depends = t["depends_on"] as JsonArray ?? [];
                for (var i = 0; i < depends.Count; i++)
                {
                    var d = JsonRead.Str(depends[i]);
                    if (Deps.SplitDep(d).Project is null && !ids.Contains(d) && !existing.ContainsKey(d))
                    {
                        try
                        {
                            d = ForeignDep(store, homeRoot, d);
                        }
                        catch (AiflowError e)
                        {
                            throw new AiflowError($"{tid}: {e.Message}");
                        }

                        depends[i] = d;
                        resolved.Add(d);
                    }

                    if (Deps.SplitDep(d).Project is not null)
                    {
                        var other = Deps.DepTask(store, d).Task;
                        if (other is null || other.Count == 0 || JsonRead.Str(other["state"]) == "cancelled")
                        {
                            throw new AiflowError(L($"{tid}: зависимости {d} нет или она снята", $"{tid}: dependency {d} does not exist or is cancelled"));
                        }

                        if (!string.IsNullOrEmpty(then) && project is not null && d == $"{homeName}/{then}")
                        {
                            throw new AiflowError(L($"{tid} ждёт {d}, а --then {then} ставит {then} ждать {tid}: получится круг. Оставьте что-то одно",
                                $"{tid} waits for {d}, and --then {then} makes {then} wait for {tid}: that is a cycle. Keep only one"));
                        }

                        continue;
                    }

                    if (!ids.Contains(d) && JsonRead.Str(existing[d]["state"]) == "cancelled")
                    {
                        throw new AiflowError(L($"{tid}: зависимость {d} снята — она не выполнится", $"{tid}: dependency {d} is cancelled, it will not be done"));
                    }
                }
            }

            foreach (var t in tasks.Where(t => designAsked.Contains(JsonRead.Str(t["id"]))))
            {
                if (WhyNoDesign(store, t) is { } why)
                {
                    t.Remove(TaskKeys.Design);
                    noDesign.Add($"{JsonRead.Str(t["id"])}: {why}");
                }
            }

            var cycle = DependencyCycle(tasks);
            if (cycle.Count > 0)
            {
                throw new AiflowError(L("зависимости замкнуты в цикл: ", "the dependencies form a cycle: ") + string.Join(" → ", cycle));
            }

            foreach (var t in tasks)
            {
                var tid = JsonRead.Str(t["id"]);
                var old = Path.Combine(store.Runs, tid);
                if (Directory.Exists(old) || File.Exists(old))
                {
                    // a finished task with the same id goes to the archive with its reports
                    var arch = Path.Combine(store.Runs, ".archive", $"{tid}-{Time.Now(c.Clock):yyyyMMdd-HHmmss}");
                    Directory.CreateDirectory(Path.GetDirectoryName(arch)!);
                    if (Directory.Exists(old))
                    {
                        Directory.Move(old, arch);
                    }
                    else
                    {
                        File.Move(old, arch); // a file with the name of the task goes there too
                    }
                }

                store.SaveTask(t);
                store.Event("enqueued", tid, L($"{tid}: поставлена в очередь", $"{tid}: queued")
                                             + (JsonRead.Truthy(t["complexity"]) ? $" ({JsonRead.Str(t["complexity"])})" : string.Empty));
            }

            if (parent is not null)
            {
                var into = new List<string>();
                foreach (var x in (parent["split_into"] as JsonArray ?? []).Select(JsonRead.Str).Concat(ids))
                {
                    if (!into.Contains(x))
                    {
                        into.Add(x);
                    }
                }

                parent["split_into"] = new JsonArray([.. into.Select(x => (JsonNode?)x)]);
                var firstTitle = (a.Str("title") ?? string.Empty).Trim();
                if (firstTitle.Length > 0)
                {
                    // the task became the first part: its old title describes the whole work
                    parent["title"] = firstTitle;
                }

                if (parent["history"] is not JsonArray history)
                {
                    parent["history"] = history = [];
                }

                history.Add(new JsonObject
                {
                    ["at"] = Time.Iso(c.Clock),
                    ["event"] = "split",
                    ["into"] = new JsonArray([.. ids.Select(x => (JsonNode?)x)]),
                });
                store.SaveTask(parent);
                store.Event("split", splitOf!, L($"{splitOf}: задача разбита — она остаётся первой частью, остальные части: ",
                    $"{splitOf}: the task is split, it stays the first part; the other parts: ") + string.Join(", ", ids));
            }
        }
        finally
        {
            tickLock.Release();
        }

        if (single)
        {
            ForgetUserPrompts(homeRoot);
        }

        var where = project is not null ? L(" проекта ", " in the project ") + project : string.Empty;
        c.Print(L($"В очереди{where}: {tasks.Count} — ", $"Queued{where}: {tasks.Count}: ") + string.Join(", ", ids));
        foreach (var line in noDesign)
        {
            c.Print(L("Без этапа «дизайн интерфейса» — ", "Without the stage \"interface design\": ") + line);
        }

        foreach (var d in resolved.Distinct())
        {
            var (p, i) = Deps.SplitDep(d);
            c.Print(L($"Зависимость {i} — задача проекта {p}: записана как {d}. Планирование начнётся, когда она пойдёт "
                    + "на ревью, работа — после её мержа и публикации",
                $"Dependency {i} is a task of the project {p}: written as {d}. Planning starts when it goes to review, "
                    + "the work after it is merged and published"));
        }

        if (!string.IsNullOrEmpty(then))
        {
            var deps = ids.Select(i => project is not null ? $"{project}/{i}" : i).ToList();
            foreach (var d in deps)
            {
                Prompts.SetAfter(c.Store(homeRoot), then, d, false, c.Clock);
            }

            c.Print(L($"{then} ждёт: ", $"{then} waits for: ") + string.Join(", ", deps));
        }

        var monitorRuns = CliContext.MonitorRuns(store);
        if (!monitorRuns)
        {
            c.Print(L("Монитор не запущен: в сессии оркестратора выполните /aiflow:resume.",
                "The monitor is not running: run /aiflow:resume in the orchestrator session."));
        }
        else
        {
            // pass the queue of the project now, not in its turn: one wake for a single task and for a batch
            c.Seams.Service.Poke(store.Root);
        }

        // the links for the answer of the orchestrator: the session is named in the answer, and it should run by then
        if (single)
        {
            PrintOpenLinks(c, root, ids, wait: !a.Flag("no_wait"), limit: c.Seams.EnqueueWait);
        }

        return 0;
    }

    /// <summary>
    /// A cycle in <c>depends_on</c> inside the batch (existing tasks cannot close one: they do not name new tasks).
    /// Returns the path of the cycle, or an empty list.
    /// </summary>
    public static List<string> DependencyCycle(IReadOnlyList<JsonObject> tasks)
    {
        var deps = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var t in tasks)
        {
            deps[JsonRead.Str(t["id"])] = [.. (t["depends_on"] as JsonArray ?? []).Select(JsonRead.Str)];
        }

        var done = new HashSet<string>(StringComparer.Ordinal);

        List<string> Walk(string node, List<string> path)
        {
            var at = path.IndexOf(node);
            if (at >= 0)
            {
                return [.. path[at..], node];
            }

            if (done.Contains(node) || !deps.TryGetValue(node, out var next))
            {
                return [];
            }

            foreach (var d in next)
            {
                var found = Walk(d, [.. path, node]);
                if (found.Count > 0)
                {
                    return found;
                }
            }

            done.Add(node);
            return [];
        }

        foreach (var tid in deps.Keys)
        {
            var found = Walk(tid, []);
            if (found.Count > 0)
            {
                return found;
            }
        }

        return [];
    }

    /// <summary>
    /// A dependency named by an id alone that the project of the task does not have is a task of a neighbour project:
    /// returns <c>"project/id"</c>. The project the command was called from goes first; then the others, when exactly
    /// one of them has a task with this id.
    /// </summary>
    public static string ForeignDep(Store store, string homeRoot, string dep)
    {
        var others = Deps.Neighbours(store.Root);
        var found = others.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Where(kv => new Store(kv.Value).Task(dep) is { } t && t["state"] is { } st && JsonRead.Str(st) != "cancelled")
            .Select(kv => kv.Key)
            .ToList();
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var home = !string.Equals(RealPath.Resolve(homeRoot), RealPath.Resolve(store.Root), cmp) ? CliContext.Name(homeRoot) : null;
        if (home is not null && found.Contains(home))
        {
            return $"{home}/{dep}";
        }

        if (found.Count == 1)
        {
            return $"{found[0]}/{dep}";
        }

        if (found.Count > 0)
        {
            var list = string.Join(", ", found);
            throw new AiflowError(L($"зависимость {dep}: задача с таким id есть в проектах {list} — напишите <проект>/{dep}",
                $"dependency {dep}: a task with this id is in the projects {list}: write <project>/{dep}"));
        }

        var name = CliContext.Name(store.Root);
        throw new AiflowError(L($"неизвестная зависимость {dep}: такой задачи нет ни в проекте {name}, ни в соседних",
                                  $"unknown dependency {dep}: there is no such task in the project {name} or in the others")
                              + (others.Count > 0 ? $" ({string.Join(", ", others.Keys.Order(StringComparer.Ordinal))})" : string.Empty)
                              + L(". Задача другого проекта пишется как <проект>/<id>", ". A task of another project is written as <project>/<id>"));
    }

    /// <summary>The file with the messages of the user in this session (the prompt hook writes them).</summary>
    public static string? UserPromptsPath(string root)
    {
        var sid = Environment.GetEnvironmentVariable("CLAUDE_CODE_SESSION_ID") ?? string.Empty;
        if (sid.Length == 0 || sid.Contains('/') || sid.Contains('\\'))
        {
            return null;
        }

        return Path.Combine(Store.StateDir(root), "user_prompts", $"{sid}.json");
    }

    /// <summary>
    /// The words of the user the coordinator queues a task from: the messages of this session since the last task. Null
    /// when there are none or <paramref name="text"/> already has them whole.
    /// </summary>
    public static string? UserMessage(string root, string text, TimeProvider? clock = null)
    {
        var path = UserPromptsPath(root);
        var items = path is not null && JsonRead.Or(AiflowJson.Read(path), null) is JsonObject data ? data["items"] as JsonArray ?? [] : [];
        var since = Time.Now(clock) - TimeSpan.FromHours(UserPromptsHours);
        var said = items.OfType<JsonObject>()
            .Where(x => (Time.ParseIso(JsonRead.AsString(x["at"])) ?? since) >= since)
            .Select(x => JsonRead.Str(JsonRead.Or(x["text"], string.Empty)).Trim())
            .Where(s => s.Length > 0)
            .ToList();
        if (said.Count == 0)
        {
            return null;
        }

        static string Norm(string s) => Spaces().Replace(s, " ").Trim().ToLowerInvariant();
        return said.All(s => Norm(text).Contains(Norm(s), StringComparison.Ordinal)) ? null : string.Join("\n\n", said);
    }

    /// <summary>The messages went into a task or an amendment: drops them, they are not for the next task.</summary>
    public static void ForgetUserPrompts(string root)
    {
        if (UserPromptsPath(root) is { } path && File.Exists(path))
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Waits until the tasks get their first session (the planner records it when it starts). Does not wait for a task
    /// the queue does not start now: cancelled, paused, waiting for a dependency, on hold, or without a free slot. Does
    /// not hold the queue lock: the service needs it to start the session. Returns the tasks that have a session.
    /// <paramref name="clock"/> gives seconds that never go back, from any start.
    /// </summary>
    public static HashSet<string> WaitPlannerSessions(string root, IReadOnlyList<string> ids, double limit = WaitSeconds, double poll = 1.0,
        Action<TimeSpan>? sleep = null, Func<double>? clock = null)
    {
        sleep ??= Thread.Sleep;
        clock ??= () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        var store = new Store(root);
        var pending = new SortedSet<string>(ids, StringComparer.Ordinal);
        var started = new HashSet<string>(StringComparer.Ordinal);
        var deadline = clock() + limit;
        var conc = JsonRead.Int(JsonRead.Or(store.Config()["concurrency"], 0)) ?? 0;
        while (pending.Count > 0)
        {
            var tasks = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var t in store.Tasks())
            {
                tasks[JsonRead.Str(t["id"])] = t;
            }

            var paused = JsonRead.Truthy(store.Queue()["paused"]);
            // the tasks that take a slot, as Dispatcher.Schedule counts them: with all slots taken, a task that needs
            // one does not start in this pass
            var busy = tasks.Where(kv => (TaskStates.Implementing.Contains(JsonRead.Str(kv.Value["state"])) || JsonRead.Truthy(kv.Value["launching"]))
                                         && !TaskStates.HoldsNoSlot(kv.Value) && !JsonRead.Truthy(kv.Value["hold"]))
                .Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var i in pending.ToList())
            {
                var t = tasks.GetValueOrDefault(i);
                var sessions = t?["sessions"] as JsonObject;
                if (t is not null && TaskStates.SessionRoles.Any(r => JsonRead.Truthy(sessions?[r])))
                {
                    started.Add(i);
                    pending.Remove(i);
                }
                else if (t is not null && JsonRead.Truthy(t["launching"]))
                {
                    // the session starts right now (also in the slot the task took itself)
                }
                else if (t is null || IsTerminal(t) || JsonRead.Truthy(t["hold"]) || paused
                         || Deps.WaitingDeps(store, t, tasks).Count > 0
                         || (conc > 0 && busy.Count(b => b != i) >= conc
                             && !TaskStates.TalkKinds.Append("goal").Contains(JsonRead.Str(t["kind"]))
                             && !TaskStates.HoldsNoSlot(t) && !DesignStage.Pending(t)))
                {
                    pending.Remove(i);
                }
            }

            if (pending.Count == 0 || clock() >= deadline)
            {
                break;
            }

            sleep(TimeSpan.FromSeconds(poll));
        }

        return started;
    }

    /// <summary>
    /// Prints a line with the link to the session of each queued task. Without a service with a panel there are no
    /// links. The wait never breaks the queuing: any error leaves "the session starts later".
    /// </summary>
    public static void PrintOpenLinks(CliContext c, string root, IReadOnlyList<string> ids, bool wait = true, double? limit = null,
        double poll = 1.0)
    {
        var service = c.Seams.Service;
        var baseUrl = service.PanelUrl();
        if (baseUrl.Length == 0)
        {
            return;
        }

        var key = PanelLinks.ProjectKey(root);
        var started = new HashSet<string>();
        if (wait)
        {
            try
            {
                // the service was woken by the caller (through its pipe); here only the wait for the sessions
                var time = c.Seams.Time;
                started = WaitPlannerSessions(root, ids, limit ?? WaitSeconds, poll, c.Seams.Sleep,
                    () => time.GetTimestamp() / (double)time.TimestampFrequency);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // the session starts later
            }
        }

        foreach (var i in ids)
        {
            var state = started.Contains(i) ? L("сессия запущена", "session started") : L("сессия запустится позже", "the session starts later");
            c.Print($"  {Hyperlink(PanelLinks.TaskOpenUrl(key, i, baseUrl, app: false), i)} ({state})");
        }
    }

    /// <summary>An OSC 8 hyperlink: the terminal shows only <paramref name="label"/>, a click opens <paramref name="url"/>.</summary>
    public static string Hyperlink(string url, string label) => $"\u001b]8;;{url}\u001b\\{label}\u001b]8;;\u001b\\";

    private static bool IsTerminal(JsonObject t) => TaskStates.Terminal.Contains(JsonRead.Str(t["state"]));

    // the task goes the usual way then: the stage needs the preview of the project and a user who decides
    private static string? WhyNoDesign(Store store, JsonObject t) =>
        JsonRead.Str(t["kind"]) != "task" ? L("он есть только у обычных задач (kind: task)", "only ordinary tasks (kind: task) have it")
        : JsonRead.Truthy(t["goal"]) ? L("у задач цели его нет: решать там некому", "tasks of a goal do not have it: nobody is there to decide")
        : !DesignStage.Available(store.Config()) ? DesignStage.NoPreviewText()
        : null;

    // the tasks of the call: one object or a list, from a file or stdin, in UTF-8 with or without a BOM; designAsked:
    // the ids that asked for the interface design, also where the normalization drops the request
    private static List<JsonObject> ReadTasks(CliContext c, string? file, out HashSet<string> designAsked)
    {
        designAsked = new HashSet<string>(StringComparer.Ordinal);
        byte[] blob;
        if (file is null or "-")
        {
            using var buffer = new MemoryStream();
            c.Stdin.CopyTo(buffer);
            blob = buffer.ToArray();
        }
        else
        {
            blob = File.ReadAllBytes(c.FilePath(file));
        }

        var bytes = blob.AsSpan();
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            bytes = bytes[3..];
        }

        string raw;
        try
        {
            raw = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException e)
        {
            throw new AiflowError(L($"задачи должны быть в UTF-8: {e.Message}", $"tasks must be in UTF-8: {e.Message}"));
        }

        JsonNode? data;
        try
        {
            data = AiflowJson.Parse(raw);
        }
        catch (System.Text.Json.JsonException e)
        {
            // the input is wrong, not the program: one line, not a stack trace
            throw new AiflowError(L($"задачи — не JSON: {e.Message}", $"the tasks are not JSON: {e.Message}"));
        }

        var items = data is JsonArray list ? [.. list] : new List<JsonNode?> { data };
        var tasks = new List<JsonObject>();
        foreach (var x in items)
        {
            var given = x as JsonObject ?? throw new AiflowError(L("задача должна быть JSON-объектом", "a task must be a JSON object"));
            var t = TaskIntake.NormalizeTask(given, c.Clock);
            tasks.Add(t);
            if (JsonRead.Truthy(given["design"]))
            {
                designAsked.Add(JsonRead.Str(t["id"]));
            }
        }

        return tasks;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
