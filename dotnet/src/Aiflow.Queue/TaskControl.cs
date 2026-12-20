using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;
using Aiflow.Queue.Review;
using Aiflow.Tools;
using static Aiflow.Core.Lang;

namespace Aiflow.Queue;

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
    /// branch stays) and frees the review queue. Every id is checked first: an error changes nothing. Returns the
    /// warnings (what could not be done). <paramref name="hosted"/>: the hosted CLIs (default: every one of the registry).
    /// </summary>
    public static List<string> CancelTasks(Store store, IEnumerable<string> ids, Func<IClaude> claude, Func<IGh> gh,
        bool closePr = true, string note = "aiflow cancel", TimeProvider? clock = null,
        IEnumerable<Aiflow.Tools.Sessions.IAgentCli>? hosted = null)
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
        if (!tickLock.Acquire(120))
        {
            throw new AiflowError(L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"));
        }

        var warnings = new List<string>();
        try
        {
            var tasks = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var t in store.Tasks())
            {
                tasks[Py.Str(t["id"])] = t;
            }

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
                    throw new AiflowError(L($"{tid}: сессия как раз запускается, повторите через минуту",
                        $"{tid}: its session is starting right now, try again in a minute"));
                }
            }

            foreach (var (id, t) in tasks)
            {
                if (list.Contains(id) || TaskStates.Terminal.Contains(Py.Str(t["state"])))
                {
                    continue;
                }

                var blocked = (Py.Or(t["depends_on"], null) as JsonArray ?? []).Select(Py.Str).Where(list.Contains).ToList();
                if (blocked.Count > 0)
                {
                    var names = string.Join(", ", blocked);
                    throw new AiflowError(L($"от {names} зависит {id}: снимите её тоже или поставьте заново без зависимости",
                        $"{id} depends on {names}: cancel it too or queue it again without the dependency"));
                }
            }

            Aiflow.Tools.Sessions.SessionClis? cl = null;
            IReadOnlyDictionary<string, JsonObject> live = new Dictionary<string, JsonObject>();
            if (list.Any(tid => SessionIds(tasks[tid]).Any()))
            {
                // the sessions of every CLI: a task may hold sessions of Claude Code and of a hosted CLI
                cl = new Aiflow.Tools.Sessions.SessionClis(claude(), hosted ?? Aiflow.Tools.Sessions.SessionClis.HostedOf(store.Root));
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
                    if (live.TryGetValue(sid, out var s) && Py.Str(s["state"]) is "working" or "blocked" && !cl!.Of(sid).Stop(sid))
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
                            L("Задача снята в aiflow. Ветка оставлена.", "The task is cancelled in aiflow. The branch is kept.")]);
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

                history.Add(new JsonObject { ["at"] = Time.Iso(clock), ["from"] = prev, ["to"] = "cancelled", ["note"] = note });
                t["state"] = "cancelled";
                t["state_at"] = Time.Iso(clock);
                t["cleaned"] = true;
                t.Remove("retry_requested");
                store.SaveTask(t);
                var was = Py.Str(prev);
                var label = TaskStates.StageLabel.TryGetValue(was, out var l) ? l : was;
                store.Event("cancelled", tid, L($"{tid}: снята", $"{tid}: cancelled")
                    + (Py.AsString(prev) != "new" ? L($" (была в стадии «{label}»)", $" (was in the stage \"{label}\")") : string.Empty));
            }

            var q = store.Queue();
            var locks = (Py.Or(q["review_locks"], null) as JsonArray ?? []).Select(Py.Str).ToList();
            if (locks.Any(list.Contains))
            {
                q["review_locks"] = new JsonArray([.. locks.Where(i => !list.Contains(i)).Select(i => (JsonNode)i)]);
                store.SaveQueue(q);
            }
        }
        finally
        {
            tickLock.Release();
        }

        return warnings;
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
    public static List<string> SaveTaskFiles(Store store, string tid, IReadOnlyList<(string Name, byte[] Data)> files)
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

        var folder = TaskFilesDir(store, tid);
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
