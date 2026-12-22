using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;
using Aiflow.Queue.Review;
using Aiflow.Tools;
using static Aiflow.Core.Lang;

namespace Aiflow.Queue;

/// <summary>
/// The result of <see cref="TaskControl.CancelTasks"/>: the cancelled tasks (<c>id</c> here, <c>project/id</c> in a
/// neighbour), the warnings (what could not be done) and whether a cancelled task had a live session or a review lock
/// (then the queue can start another task).
/// </summary>
public sealed record CancelResult(List<string> Cancelled, List<string> Warnings, bool FreedSlot);

/// <summary>An open task that depends on a cancelled one; <see cref="Project"/> is empty in the same project.</summary>
public sealed record DependentTask(string Project, string Id, string Title, string State, string Label);

/// <summary>
/// What a person does to the tasks of a queue (<c>cancel_tasks</c>, <c>allow_paths</c>, <c>task_files_dir</c>,
/// <c>safe_file_name</c>, <c>save_task_files</c>, <c>files_amendment</c>, <c>attach_files</c> of <c>aiflow.py</c>).
/// No command context: the CLI and the service give the store, the clock, claude and gh, and the way a command goes
/// into the queue.
/// </summary>
public static partial class TaskControl
{
    /// <summary><c>FILE_MAX</c>: bytes of one attached file.</summary>
    public const long FileMax = 50L << 20;

    /// <summary><c>FILES_MAX</c>: bytes of one call.</summary>
    public const long FilesMax = 200L << 20;

    /// <summary>
    /// <c>cancel_tasks</c>: cancels the tasks at any stage: stops their serve processes and sessions, closes the PR (the
    /// branch stays) and frees the review queue. Every id is checked first: an error changes nothing.
    /// <paramref name="hosted"/>: the hosted CLIs (default: every one of the registry).
    /// <para>
    /// Open tasks that depend on the cancelled ones (<see cref="Dependents(Store, string)"/>, also in the neighbour
    /// projects) refuse the cancel, unless <paramref name="withDependents"/>: then they are cancelled too.
    /// <paramref name="confirmed"/> (null: all) lists the dependents the person saw (<c>id</c>, or <c>project/id</c>
    /// of a neighbour); a dependent outside it makes the call throw before any change. The neighbours are cancelled
    /// after this project's lock is released, each with a short wait; their failures are warnings.
    /// </para>
    /// <para>
    /// The pass lock is awaited up to <paramref name="lockWaitSeconds"/>; then <see cref="QueueBusyError"/>.
    /// <paramref name="claudeAt"/>, <paramref name="ghAt"/>: claude and gh of a neighbour's root (default: the real ones).
    /// </para>
    /// </summary>
    public static CancelResult CancelTasks(Store store, IEnumerable<string> ids, Func<IClaude> claude, Func<IGh> gh,
        bool closePr = true, string note = "aiflow cancel", TimeProvider? clock = null,
        IEnumerable<Aiflow.Tools.Sessions.IAgentCli>? hosted = null, bool withDependents = false,
        IReadOnlyCollection<string>? confirmed = null, int lockWaitSeconds = 120,
        Func<string, IClaude>? claudeAt = null, Func<string, IGh>? ghAt = null)
    {
        if (!store.Initialized)
        {
            throw new AiflowError(L("репозиторий не инициализирован: aiflow init", "the repository is not set up: aiflow init"));
        }

        var list = ids.Distinct(StringComparer.Ordinal).ToList();
        if (list.Count == 0)
        {
            throw new AiflowError(L("не указаны задачи", "no tasks given"));
        }

        var tickLock = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, clock);
        if (!tickLock.Acquire(lockWaitSeconds))
        {
            throw new QueueBusyError(lockWaitSeconds >= 120
                ? L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later")
                : L("очередь занята проходом, повторите позже", "the queue is busy with a pass, try again later"));
        }

        CancelResult result;
        List<Found> neighbours;
        try
        {
            var tasks = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var t in store.Tasks())
            {
                tasks[Py.Str(t["id"])] = t;
            }

            (result, neighbours) = CancelCore(store, tasks, null, list, ClisOf(store, claude, hosted), gh, closePr, note, clock,
                withDependents, confirmed);
        }
        finally
        {
            tickLock.Release();
        }

        CancelNeighbours(store, neighbours, result, claudeAt, ghAt, closePr, note, clock);
        return result;
    }

    /// <summary>
    /// The cancel of a queued <c>cancel</c> command, applied by the queue pass that already holds this project's lock:
    /// on the pass's own task objects <paramref name="tasks"/> and queue <paramref name="queue"/> (the pass saves the
    /// queue itself), so that the rest of the pass keeps the cancelled state. Same checks as
    /// <see cref="CancelTasks"/>; the neighbours are cancelled with a short wait for their own lock.
    /// </summary>
    public static CancelResult CancelHeld(Store store, IReadOnlyDictionary<string, JsonObject> tasks, JsonObject queue,
        IReadOnlyList<string> ids, Func<Aiflow.Tools.Sessions.SessionClis> clis, Func<IGh> gh, string note,
        TimeProvider? clock = null, bool withDependents = false, IReadOnlyCollection<string>? confirmed = null)
    {
        var (result, neighbours) = CancelCore(store, tasks, queue, [.. ids.Distinct(StringComparer.Ordinal)], clis, gh,
            closePr: true, note, clock, withDependents, confirmed);
        CancelNeighbours(store, neighbours, result, null, null, closePr: true, note, clock);
        return result;
    }

    /// <summary>
    /// The open tasks that depend on <paramref name="tid"/>, directly or through each other: in this store by the bare
    /// <c>id</c>, in a neighbour store (<see cref="Deps.Neighbours"/>) by <c>&lt;owner project&gt;/&lt;id&gt;</c>, the
    /// owner being the project of the task found at each step. No duplicates, safe against cycles.
    /// </summary>
    public static List<DependentTask> Dependents(Store store, string tid) =>
        [.. FindDependents(store, [tid], null).Select(f => f.Public)];

    // the core of the cancel; the caller holds this project's pass lock
    private static (CancelResult Result, List<Found> Neighbours) CancelCore(Store store, IReadOnlyDictionary<string, JsonObject> tasks,
        JsonObject? queue, List<string> list, Func<Aiflow.Tools.Sessions.SessionClis> clis, Func<IGh> gh, bool closePr, string note,
        TimeProvider? clock, bool withDependents, IReadOnlyCollection<string>? confirmed)
    {
        foreach (var tid in list)
        {
            if (!tasks.TryGetValue(tid, out var t))
            {
                throw new AiflowError(L($"нет задачи {tid}", $"no task {tid}"));
            }

            if (TaskStates.Terminal.Contains(Py.Str(t["state"])))
            {
                var merged = Py.Str(t["state"]) == "merged";
                throw new AiflowError(L($"{tid} уже {(merged ? "смержена" : "снята")}", $"{tid} is already {(merged ? "merged" : "cancelled")}"));
            }

            if (Py.Truthy(t["launching"]))
            {
                throw Launching(tid);
            }
        }

        var found = FindDependents(store, list, tasks);
        if (found.Count > 0 && !withDependents)
        {
            var first = found[0];
            throw new AiflowError(L($"от {first.Via} зависит {first.Ref}: снимите её тоже или поставьте заново без зависимости",
                $"{first.Ref} depends on {first.Via}: cancel it too or queue it again without the dependency"));
        }

        if (confirmed is not null)
        {
            var unseen = found.Where(f => !confirmed.Contains(f.Ref)).Select(f => f.Ref).ToList();
            if (unseen.Count > 0)
            {
                throw new AiflowError(L($"от снимаемой задачи зависят ещё: {string.Join(", ", unseen)} — откройте снятие заново",
                    $"more tasks depend on the cancelled one: {string.Join(", ", unseen)}; open the cancel again"));
            }
        }

        if (found.FirstOrDefault(f => Py.Truthy(f.Task["launching"])) is { } busy)
        {
            throw Launching(busy.Ref);
        }

        var local = found.Where(f => f.Project.Length == 0).ToList();
        var targets = list.Concat(local.Select(f => f.Id)).ToList();
        var together = local.ToDictionary(f => f.Id, f => f.Origin, StringComparer.Ordinal);
        var warnings = new List<string>();
        var freed = Apply(store, tasks, queue, targets, together, clis, gh, closePr, note, clock, warnings);
        return (new CancelResult([.. targets], warnings, freed), [.. found.Where(f => f.Project.Length > 0)]);
    }

    // the dependents in the neighbour projects, after this project's lock: each project with a short wait for its own
    private static void CancelNeighbours(Store store, List<Found> found, CancelResult result, Func<string, IClaude>? claudeAt,
        Func<string, IGh>? ghAt, bool closePr, string note, TimeProvider? clock)
    {
        var me = ProjectName(store.Root);
        foreach (var group in found.GroupBy(f => f.Project, StringComparer.Ordinal))
        {
            var root = group.First().Root;
            var other = new Store(root, clock);
            var tickLock = new FileLock(Path.Combine(other.Runs, "tick.lock"), staleMinutes: 15, clock);
            try
            {
                if (!tickLock.Acquire(3))
                {
                    result.Warnings.Add(L($"{group.Key}: очередь проекта занята, не сняты: ", $"{group.Key}: the project's queue is busy, not cancelled: ")
                        + string.Join(", ", group.Select(f => f.Id)));
                    continue;
                }

                try
                {
                    var tasks = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
                    foreach (var t in other.Tasks())
                    {
                        tasks[Py.Str(t["id"])] = t;
                    }

                    var targets = new List<string>();
                    foreach (var f in group)
                    {
                        if (!tasks.TryGetValue(f.Id, out var t) || TaskStates.Terminal.Contains(Py.Str(t["state"])))
                        {
                            continue;
                        }

                        if (Py.Truthy(t["launching"]))
                        {
                            result.Warnings.Add(Launching(f.Ref).Message);
                            continue;
                        }

                        targets.Add(f.Id);
                    }

                    // the origin is a task of this project: the neighbour names it with the project
                    var together = group.ToDictionary(f => f.Id, f => $"{me}/{f.Origin}", StringComparer.Ordinal);
                    var claude = claudeAt is null ? (Func<IClaude>)(() => Claude.Create(root)) : () => claudeAt(root);
                    var gh = ghAt is null ? (Func<IGh>)(() => GH.Create(root)) : () => ghAt(root);
                    var warnings = new List<string>();
                    Apply(other, tasks, null, targets, together, ClisOf(other, claude, null), gh, closePr, note, clock, warnings);
                    result.Cancelled.AddRange(targets.Select(id => $"{group.Key}/{id}"));
                    result.Warnings.AddRange(warnings.Select(w => $"{group.Key}/{w}"));
                }
                finally
                {
                    tickLock.Release();
                }
            }
            catch (Exception e) when (e is AiflowError or IOException or UnauthorizedAccessException)
            {
                result.Warnings.Add($"{group.Key}: {e.Message}");
            }
        }
    }

    private static Func<Aiflow.Tools.Sessions.SessionClis> ClisOf(Store store, Func<IClaude> claude,
        IEnumerable<Aiflow.Tools.Sessions.IAgentCli>? hosted) =>
        // the sessions of every CLI: a task may hold sessions of Claude Code and of a hosted CLI
        () => new Aiflow.Tools.Sessions.SessionClis(claude(), hosted ?? Aiflow.Tools.Sessions.SessionClis.HostedOf(store.Root));

    private static AiflowError Launching(string tid) =>
        new(L($"{tid}: сессия как раз запускается, повторите через минуту", $"{tid}: its session is starting right now, try again in a minute"));

    // stops, closes and marks the targets cancelled; true when one of them had a live session or a review lock
    private static bool Apply(Store store, IReadOnlyDictionary<string, JsonObject> tasks, JsonObject? queue, List<string> list,
        IReadOnlyDictionary<string, string> together, Func<Aiflow.Tools.Sessions.SessionClis> clis, Func<IGh> gh, bool closePr,
        string note, TimeProvider? clock, List<string> warnings)
    {
        var freed = false;
        Aiflow.Tools.Sessions.SessionClis? cl = null;
        IReadOnlyDictionary<string, JsonObject> live = new Dictionary<string, JsonObject>();
        if (list.Any(tid => SessionIds(tasks[tid]).Any()))
        {
            cl = clis();
            live = cl.Sessions();
        }

        IGh? g = null;
        foreach (var tid in list)
        {
            var t = tasks[tid];
            try
            {
                ServeProcesses.Stop(store, tid); // nobody needs the dev servers of a cancelled task
            }
            catch (Exception e) when (e is AiflowError or IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{tid}: serve: {e.Message}");
            }

            foreach (var sid in SessionIds(t))
            {
                if (!live.TryGetValue(sid, out var s))
                {
                    continue;
                }

                // an idle session with its process alive is stopped too: it would outlive the removed worktree
                var busy = Py.Str(s["state"]) is "working" or "blocked";
                if (!busy && !Py.Truthy(s["pid"]))
                {
                    continue;
                }

                freed |= busy;
                if (!cl!.Of(sid).Stop(sid))
                {
                    warnings.Add(L($"{tid}: не удалось остановить сессию {sid}", $"{tid}: could not stop the session {sid}"));
                }
            }

            if (closePr && Py.Truthy(t["pr"]))
            {
                var pr = (int)Py.Int(t["pr"])!.Value;
                g ??= gh();
                string? state;
                try
                {
                    state = Py.AsString(g.Pr(pr, "state")["state"]);
                }
                catch (AiflowError ex)
                {
                    state = null;
                    warnings.Add(L($"{tid}: не удалось прочитать PR #{pr}: {ex.Message}", $"{tid}: could not read PR #{pr}: {ex.Message}"));
                }

                if (state == "OPEN")
                {
                    var p = g.Call(["pr", "close", pr.ToString(System.Globalization.CultureInfo.InvariantCulture), "--comment",
                            "The task is cancelled in aiflow. The branch is kept."]);
                    if (p.ExitCode != 0)
                    {
                        var why = (p.Stderr.Length > 0 ? p.Stderr : p.Stdout).Trim();
                        warnings.Add(L($"{tid}: PR #{pr} не закрыт: ", $"{tid}: PR #{pr} is not closed: ") + why[..Math.Min(200, why.Length)]);
                    }
                }
            }

            var prev = t["state"]?.DeepClone();
            if (t["history"] is not JsonArray history)
            {
                t["history"] = history = [];
            }

            var origin = together.GetValueOrDefault(tid);
            history.Add(new JsonObject
            {
                ["at"] = Time.Iso(clock),
                ["from"] = prev,
                ["to"] = "cancelled",
                ["note"] = origin is null ? note : note + L($" · вместе с {origin}", $" · together with {origin}"),
            });
            t["state"] = "cancelled";
            t["state_at"] = Time.Iso(clock);
            t["cleaned"] = true;
            t.Remove("retry_requested");
            store.SaveTask(t);
            var was = Py.Str(prev);
            var label = TaskStates.StageLabel.TryGetValue(was, out var l) ? l : was;
            store.Event("cancelled", tid, (origin is null
                    ? L($"{tid}: снята", $"{tid}: cancelled")
                    : L($"{tid}: снята вместе с {origin}", $"{tid}: cancelled together with {origin}"))
                + (Py.AsString(prev) != "new" ? L($" (была в стадии «{label}»)", $" (was in the stage \"{label}\")") : string.Empty));
        }

        var q = queue ?? store.Queue();
        var locks = (Py.Or(q["review_locks"], null) as JsonArray ?? []).Select(Py.Str).ToList();
        if (locks.Any(list.Contains))
        {
            freed = true;
            q["review_locks"] = new JsonArray([.. locks.Where(i => !list.Contains(i)).Select(i => (JsonNode)i)]);
            if (queue is null)
            {
                store.SaveQueue(q);
            }
        }

        return freed;
    }

    // the transitive search of the open dependents of the roots; local tasks from tasks when given
    private static List<Found> FindDependents(Store store, IReadOnlyList<string> roots, IReadOnlyDictionary<string, JsonObject>? tasks)
    {
        var me = ProjectName(store.Root);
        // the projects: "" is this one, the others by their name in the service
        var roots2 = new Dictionary<string, string>(StringComparer.Ordinal) { [string.Empty] = store.Root };
        foreach (var (name, root) in Deps.Neighbours(store.Root))
        {
            if (name.Length > 0 && name != me)
            {
                roots2.TryAdd(name, root);
            }
        }

        var lists = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        List<JsonObject> TasksOf(string project)
        {
            if (!lists.TryGetValue(project, out var l))
            {
                try
                {
                    l = project.Length == 0 && tasks is not null ? [.. tasks.Values] : new Store(roots2[project]).Tasks();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or AiflowError)
                {
                    l = []; // a neighbour that cannot be read has no dependents
                }

                lists[project] = l;
            }

            return l;
        }

        var output = new List<Found>();
        var seen = new HashSet<string>(roots, StringComparer.Ordinal);
        var todo = new Queue<(string Project, string Id, string Origin)>(roots.Select(r => (string.Empty, r, r)));
        while (todo.Count > 0)
        {
            var (project, id, origin) = todo.Dequeue();
            var owner = project.Length == 0 ? me : project;
            foreach (var other in roots2.Keys)
            {
                var name = other == project ? id : $"{owner}/{id}";
                foreach (var t in TasksOf(other))
                {
                    var tid = Py.Str(t["id"]);
                    var key = other.Length == 0 ? tid : $"{other}/{tid}";
                    if (seen.Contains(key) || TaskStates.Terminal.Contains(Py.Str(t["state"]))
                        || !(Py.Or(t["depends_on"], null) as JsonArray ?? []).Any(d => Py.Str(d) == name))
                    {
                        continue;
                    }

                    seen.Add(key);
                    var via = project.Length == 0 ? id : $"{project}/{id}";
                    output.Add(new Found(other, roots2[other], tid, t, via, origin));
                    todo.Enqueue((other, tid, origin));
                }
            }
        }

        return output;
    }

    // the name of a project in the dependencies of its neighbours: the name of its folder
    private static string ProjectName(string root) => Path.GetFileName(Path.TrimEndingDirectorySeparator(PyPath.Pure(root)));

    // a dependent found by the search: Project "" is this store; Via is what it depends on, Origin the cancelled root
    private sealed record Found(string Project, string Root, string Id, JsonObject Task, string Via, string Origin)
    {
        public string Ref => Project.Length == 0 ? Id : $"{Project}/{Id}";

        public DependentTask Public
        {
            get
            {
                var state = Py.Str(Task["state"]);
                return new DependentTask(Project, Id, Py.Str(Py.Or(Task["title"], string.Empty)), state,
                    TaskStates.StageLabel.TryGetValue(state, out var l) ? l : state);
            }
        }
    }

    /// <summary>
    /// <c>allow_paths</c>: allows the task to change protected paths (a person only). A task that waits for a person
    /// is retried. <paramref name="queueOrApply"/> puts a command into the queue (<c>queue_or_apply</c>: writes it, then
    /// runs a pass or asks the service for one). Returns the paths that were not allowed before.
    /// </summary>
    public static List<string> AllowPaths(Store store, string tid, IEnumerable<string> paths, Action<JsonObject> queueOrApply,
        TimeProvider? clock = null)
    {
        var clean = new List<string>();
        foreach (var raw in paths)
        {
            var g = raw.Trim().Trim('`', '\'', '"').Replace('\\', '/');
            while (g.StartsWith("./", StringComparison.Ordinal))
            {
                g = g[2..];
            }

            if (g.Length == 0)
            {
                continue;
            }

            if (g.Length > 200 || g.StartsWith('/') || DriveRegex().IsMatch(g) || g.Split('/').Contains(".."))
            {
                throw new AiflowError(L($"некорректный путь: {raw} (нужен glob относительно корня репозитория)",
                    $"bad path: {raw} (a glob relative to the repository root is needed)"));
            }

            if (g is "**" or "*" or "**/*")
            {
                throw new AiflowError(L("разрешать все пути разом нельзя — укажите конкретную папку или файлы",
                    "all paths at once cannot be allowed: give a folder or files"));
            }

            clean.Add(g);
        }

        if (clean.Count is 0 or > 20)
        {
            throw new AiflowError(L("укажите от 1 до 20 путей", "give 1 to 20 paths"));
        }

        var t = store.Task(tid) ?? throw new AiflowError(L($"нет задачи {tid}", $"no task {tid}"));
        if (TaskStates.Terminal.Contains(Py.Str(t["state"])))
        {
            throw new AiflowError(L($"задача {tid} уже завершена", $"task {tid} is already finished"));
        }

        var service = new FileLock(Path.Combine(store.Runs, "monitor.lock")).Owner() != 0;
        var tickLock = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, clock);
        // The panel used to wait up to 2 minutes for the pass lock while the service passed the project: the button
        // "did nothing". With the service running the permission does not wait: it goes as a command, and the service
        // applies it right after its pass.
        if (!tickLock.Acquire(service ? 3 : 120))
        {
            if (!service)
            {
                throw new AiflowError(L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"));
            }

            var before = Allowed(t);
            queueOrApply(new JsonObject { ["cmd"] = "allow_paths", ["id"] = tid, ["paths"] = Strings(clean) });
            return [.. clean.Where(x => !before.Contains(x))];
        }

        List<string> added;
        bool needsRetry;
        try
        {
            t = store.Task(tid) ?? t;
            var allowed = Allowed(t);
            added = [.. clean.Where(x => !allowed.Contains(x))];
            needsRetry = ProtectedPaths.ApplyAllowedPaths(store, t, clean, clock);
        }
        finally
        {
            tickLock.Release();
        }

        queueOrApply(needsRetry
            ? new JsonObject { ["cmd"] = "retry", ["id"] = tid }
            : new JsonObject { ["cmd"] = "paths_allowed", ["id"] = tid, ["paths"] = Strings(clean) });
        return added;
    }

    /// <summary><c>task_files_dir</c>: the folder of the files attached to a task.</summary>
    public static string TaskFilesDir(Store store, string tid) => Path.Combine(store.Runs, tid, "files");

    /// <summary><c>safe_file_name</c>: the name of an attached file without folders and characters Windows does not take.</summary>
    public static string SafeFileName(string name)
    {
        var last = name.Replace('\\', '/');
        last = last[(last.LastIndexOf('/') + 1)..];
        var b = BadNameRegex().Replace(last, "_").Trim(' ', '.');
        if (b.Length > 120)
        {
            var dot = b.LastIndexOf('.');
            b = dot >= 0 && b.Length - dot - 1 <= 9
                ? b[..Math.Min(dot, 110)] + b[dot..]
                : b[..120];
        }

        return b.Length > 0 ? b : "file";
    }

    /// <summary>
    /// <c>save_task_files</c>: puts the files into <c>.aiflow/&lt;id&gt;/files</c>: names without folders, a name that is
    /// taken gets " (2)", " (3)"… The files are outside the working copy: the sessions of the task read them by the full
    /// path, and they do not get into the PR. Returns the paths of the saved files.
    /// </summary>
    public static List<string> SaveTaskFiles(Store store, string tid, IReadOnlyList<(string Name, byte[] Data)> files) =>
        SaveFiles(TaskFilesDir(store, tid), files);

    /// <summary>
    /// The files into <paramref name="folder"/> by the rules of <see cref="SaveTaskFiles"/>: the same size limits, safe
    /// names, a taken name gets " (2)", " (3)"…; returns the paths of the saved files.
    /// </summary>
    public static List<string> SaveFiles(string folder, IReadOnlyList<(string Name, byte[] Data)> files)
    {
        if (files.Count == 0)
        {
            throw new AiflowError(L("нет файлов", "no files"));
        }

        var big = files.Where(f => f.Data.LongLength > FileMax).Select(f => f.Name).ToList();
        if (big.Count > 0)
        {
            throw new AiflowError(L($"файл больше {FileMax >> 20} МБ: ", $"a file is larger than {FileMax >> 20} MB: ") + string.Join(", ", big));
        }

        if (files.Sum(f => f.Data.LongLength) > FilesMax)
        {
            throw new AiflowError(L($"больше {FilesMax >> 20} МБ за раз", $"more than {FilesMax >> 20} MB at once"));
        }

        Directory.CreateDirectory(folder);
        var saved = new List<string>();
        foreach (var (name, data) in files)
        {
            var clean = SafeFileName(name);
            var dot = clean.LastIndexOf('.');
            var (stem, ext) = dot > 0 ? (clean[..dot], clean[dot..]) : (clean, string.Empty);
            var path = Path.Combine(folder, clean);
            for (var n = 2; File.Exists(path) || Directory.Exists(path); n++)
            {
                path = Path.Combine(folder, $"{stem} ({n}){ext}");
            }

            File.WriteAllBytes(path, data);
            saved.Add(path);
        }

        return saved;
    }

    /// <summary><c>files_amendment</c>: the amendment about attached files: what is attached, where it is and what to do with it.</summary>
    public static string FilesAmendment(IReadOnlyList<string> paths, string note, double keepDays)
    {
        var lines = new List<string>
        {
            L("Пользователь приложил файлы к задаче. Они лежат вне рабочей копии: читай их по этим путям, в PR их не "
                + "клади (нужен файл в репозитории — скопируй его туда сам).",
                "The user attached files to the task. They are outside the working copy: read them at these paths, do not "
                + "put them into the PR (if the repository needs a file, copy it there yourself)."),
        };
        lines.AddRange(paths.Select(p => $"- {p}"));
        if (keepDays > 0)
        {
            var days = ReviewRound.FormatG(keepDays);
            lines.Add(L($"Файлы удалятся через {days} дн. после конца задачи.", $"The files are deleted {days} days after the task ends."));
        }

        if (note.Trim().Length > 0)
        {
            lines.Add(string.Empty);
            lines.Add(note.Trim());
        }

        return string.Join("\n", lines);
    }

    /// <summary>
    /// <c>attach_files</c>: attaches files to a running task: saves them and amends the task with their paths (its
    /// session gets the amendment). The <c>amend</c> command is written here; the caller runs the pass or pokes the service.
    /// </summary>
    public static List<string> AttachFiles(Store store, string tid, IReadOnlyList<(string Name, byte[] Data)> files, string note = "",
        string source = "cli", JsonObject? extra = null)
    {
        var t = store.Task(tid) ?? throw new AiflowError(L($"задача {tid} не найдена", $"task {tid} is not found"));
        if (TaskStates.Terminal.Contains(Py.Str(t["state"])))
        {
            throw new AiflowError(L($"задача {tid} уже завершена — поставьте новую", $"task {tid} is already finished: queue a new one"));
        }

        var paths = SaveTaskFiles(store, tid, files);
        var keep = store.Config()["files_keep_days"];
        var text = FilesAmendment(paths, note, Py.Truthy(keep) ? Py.Float(keep) ?? 0 : 0);
        var cmd = new JsonObject { ["cmd"] = "amend", ["id"] = tid, ["text"] = text, ["source"] = source };
        foreach (var (key, value) in extra ?? [])
        {
            cmd[key] = value?.DeepClone();
        }

        store.Command(cmd);
        return paths;
    }

    // the ids of the task's sessions, of every role
    private static IEnumerable<string> SessionIds(JsonObject t) =>
        (Py.Or(t["sessions"], null) as JsonObject ?? [])
            .SelectMany(role => Py.Or(role.Value, null) as JsonArray ?? [])
            .Select(e => e?["id"])
            .Where(Py.Truthy)
            .Select(Py.Str);

    private static HashSet<string> Allowed(JsonObject t) =>
        [.. (Py.Or(t["allowed_protected_paths"], null) as JsonArray ?? []).Select(Py.Str)];

    private static JsonArray Strings(IEnumerable<string> items) => new([.. items.Select(x => (JsonNode)x)]);

    [GeneratedRegex("^[A-Za-z]:", RegexOptions.CultureInvariant)]
    private static partial Regex DriveRegex();

    [GeneratedRegex("[<>:\"/\\\\|?*\\x00-\\x1f]", RegexOptions.CultureInvariant)]
    private static partial Regex BadNameRegex();
}
