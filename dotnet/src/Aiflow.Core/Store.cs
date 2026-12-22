using System.Text;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The queue state on disk: the project's <c>.aiflow</c> folder (<c>Store</c> of <c>aiflow_store.py</c>). Same files,
/// same bytes as the Python engine: either engine reads what the other wrote.
/// </summary>
public sealed class Store
{
    /// <summary><c>STATE_DIR</c>.</summary>
    public const string StateDirName = ".aiflow";

    /// <summary><c>LEGACY_STATE_DIR</c>: the folder name before 0.2.85.</summary>
    public const string LegacyStateDirName = "runs";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly TimeProvider? _clock;

    private readonly string? _home;

    /// <param name="root">The repository.</param>
    /// <param name="clock">The clock of the journal lines; null: the system clock.</param>
    /// <param name="home">The aiflow home with the service file of the defaults; null: <see cref="AiflowPaths.Home"/>.</param>
    public Store(string root, TimeProvider? clock = null, string? home = null)
    {
        Root = root;
        Runs = StateDir(root);
        _clock = clock;
        _home = home;
    }

    public string Root { get; }

    /// <summary>The aiflow home whose <c>config.json</c> holds the defaults for all projects.</summary>
    public string Home => _home ?? AiflowPaths.Home();

    /// <summary>The state folder: <c>.aiflow</c>, or the old <c>runs</c> until the project moves.</summary>
    public string Runs { get; }

    public bool Initialized => File.Exists(ConfigPath);

    private string ConfigPath => Path.Combine(Runs, "config.json");

    private string CommandsPath => Path.Combine(Runs, "commands.jsonl");

    /// <summary><c>state_dir</c>: the state folder of the repository. The old <c>runs/</c> works until the project moves.</summary>
    public static string StateDir(string root)
    {
        var fresh = Path.Combine(root, StateDirName);
        var old = Path.Combine(root, LegacyStateDirName);
        return !Exists(fresh) && File.Exists(Path.Combine(old, "config.json")) ? old : fresh;
    }

    /// <summary>
    /// <c>migrate_state_dir</c>: moves <c>runs/</c> to <c>.aiflow/</c>, only when no task is running: live sessions
    /// already have the old paths in their prompts. Returns a line for the journal, or null when there is nothing to
    /// move or it cannot move yet.
    /// </summary>
    public static string? MigrateStateDir(string root, TimeProvider? clock = null)
    {
        var fresh = Path.Combine(root, StateDirName);
        var old = Path.Combine(root, LegacyStateDirName);
        if (Exists(fresh) || !File.Exists(Path.Combine(old, "config.json")))
        {
            return null;
        }

        if (new Store(root, clock).Tasks().Any(t => JsonRead.AsString(t["state"]) is not { } s || !TaskStates.Terminal.Contains(s)))
        {
            return null;
        }

        Directory.Move(old, fresh);
        var store = new Store(root, clock);
        var configPath = Path.Combine(fresh, "config.json");
        if (AiflowJson.Read(configPath) is JsonObject cfg && cfg["protected_paths"] is JsonArray paths
            && paths.Any(p => JsonRead.AsString(p) == "runs/**"))
        {
            var renamed = new JsonArray();
            foreach (var p in paths)
            {
                renamed.Add(JsonRead.AsString(p) == "runs/**" ? JsonValue.Create(".aiflow/**") : p?.DeepClone());
            }

            cfg["protected_paths"] = renamed;
            AiflowJson.Write(configPath, cfg);
        }

        var gitignore = Path.Combine(root, ".gitignore");
        if (Exists(gitignore))
        {
            var raw = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(File.ReadAllBytes(gitignore));
            var eol = raw.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lines = TextTools.SplitLines(raw);
            if (!lines.Contains(".aiflow/"))
            {
                lines = lines.Select(x => x.Trim() is "runs/" or "runs" or "/runs/" or "/runs" ? ".aiflow/" : x).ToList();
                if (!lines.Contains(".aiflow/"))
                {
                    lines.Add(".aiflow/");
                }

                File.WriteAllBytes(gitignore, Utf8.GetBytes(string.Join(eol, lines) + eol));
            }
        }

        store.Event("config", null, Lang.L("папка состояния переименована: runs/ → .aiflow/",
            "state folder renamed: runs/ → .aiflow/"));
        return "runs/ → .aiflow/";
    }

    /// <summary>
    /// <c>sync_queue</c>: recomputes the derived fields of the queue: <c>paused</c> is the main reason that stops the
    /// whole queue (reasons without an end first), <c>review_hold</c> the reasons that hold only review and merge,
    /// <c>review_lock</c> the first PR in review.
    /// </summary>
    public static JsonObject SyncQueue(JsonObject q)
    {
        var every = JsonRead.Or(q["pauses"], null) as JsonObject ?? [];
        var pauses = every.Where(p => !TaskStates.ReviewPauses.Contains(p.Key)).ToList();
        if (pauses.Count > 0)
        {
            var reason = pauses
                .OrderBy(p => JsonRead.Truthy((p.Value as JsonObject)?["until"]))
                .ThenBy(p => JsonRead.Str(JsonRead.Or((p.Value as JsonObject)?["at"], JsonValue.Create(string.Empty))), StringComparer.Ordinal)
                .First();
            var paused = Copy(reason.Value);
            paused["reason"] = reason.Key;
            paused["reasons"] = Strings(TextTools.Sorted(pauses.Select(p => p.Key)));
            q["paused"] = paused;
        }
        else
        {
            q["paused"] = null;
        }

        var hold = TextTools.Sorted(every.Select(p => p.Key).Where(TaskStates.ReviewPauses.Contains));
        if (hold.Count > 0)
        {
            var reviewHold = Copy(every[hold[0]]);
            reviewHold["reasons"] = Strings(hold);
            q["review_hold"] = reviewHold;
        }
        else
        {
            q["review_hold"] = null;
        }

        var locks = JsonRead.Or(q["review_locks"], null);
        q["review_lock"] = locks is JsonArray { Count: > 0 } list ? list[0]?.DeepClone() : null;
        return q;
    }

    /// <summary>
    /// <c>config</c>: the built-in defaults, the defaults for all projects of the service file over them
    /// (<see cref="DefaultsConfig()"/>), the project's values over both; a dictionary over a dictionary is merged one level.
    /// </summary>
    public JsonObject Config()
    {
        var cfg = DefaultsConfig();
        Merge(cfg, AiflowJson.Read(ConfigPath) as JsonObject ?? []);
        return cfg;
    }

    /// <summary>The defaults of a project: built-in ← the service file of <see cref="Home"/> (<see cref="Defaults(string)"/>).</summary>
    public JsonObject DefaultsConfig() => Defaults(Home);

    /// <summary>
    /// The defaults for all projects: <see cref="Settings.DefaultConfig"/> with the option keys of
    /// <c>&lt;home&gt;/config.json</c> over it (<see cref="ServiceDefaults"/>). A missing or damaged file gives the built-in values.
    /// </summary>
    public static JsonObject Defaults(string home)
    {
        var cfg = Settings.DefaultConfig();
        Merge(cfg, ServiceDefaults(home));
        return cfg;
    }

    /// <summary>
    /// The keys of <c>&lt;home&gt;/config.json</c> that are defaults of project options: a key of
    /// <see cref="Settings.DefaultConfig"/> that is not only a project's own (<see cref="ProjectOptions.ProjectOnlyKeys"/>).
    /// The settings of the machine (<c>lang</c>, <c>session_open</c>, <c>project_groups</c>, …) never enter a project.
    /// </summary>
    public static JsonObject ServiceDefaults(string home)
    {
        var output = new JsonObject();
        if (AiflowJson.Read(Path.Combine(home, "config.json")) is not JsonObject file)
        {
            return output;
        }

        var builtIn = Settings.DefaultConfig();
        foreach (var (key, value) in file)
        {
            if (builtIn.ContainsKey(key) && !ProjectOptions.ProjectOnlyKeys.Contains(key))
            {
                output[key] = value?.DeepClone();
            }
        }

        return output;
    }

    /// <summary>
    /// Puts <paramref name="over"/> over <paramref name="cfg"/>: a dictionary over a dictionary is merged one level; a
    /// dictionary over the string form of a built-in dictionary first gives that string to every built-in sub-key.
    /// </summary>
    private static void Merge(JsonObject cfg, JsonObject over)
    {
        foreach (var (key, value) in over)
        {
            if (value is JsonObject && cfg[key] is JsonValue scalar && Settings.DefaultConfig()[key] is JsonObject builtIn)
            {
                var expanded = new JsonObject();
                foreach (var (sub, _) in builtIn)
                {
                    expanded[sub] = scalar.DeepClone();
                }

                cfg[key] = expanded;
            }

            if (value is JsonObject changes && cfg[key] is JsonObject current)
            {
                foreach (var (sub, subValue) in changes)
                {
                    current[sub] = subValue?.DeepClone();
                }
            }
            else
            {
                cfg[key] = value?.DeepClone();
            }
        }
    }

    /// <summary>
    /// <c>migrate_config</c>: adds to <c>.aiflow/config.json</c> the keys a new version brought, with the values of
    /// <see cref="DefaultsConfig()"/> (built-in ← the service file). Set values never change: a string in place of a
    /// dictionary stays, lists are not extended. Returns the added keys.
    /// </summary>
    public List<string> MigrateConfig()
    {
        if (AiflowJson.Read(ConfigPath) is not JsonObject user)
        {
            return [];
        }

        var added = new List<string>();
        var builtIn = Settings.DefaultConfig();
        foreach (var (key, value) in DefaultsConfig())
        {
            if (!user.ContainsKey(key))
            {
                user[key] = value?.DeepClone();
                added.Add(key);
            }
            else if (user[key] is JsonObject current && builtIn[key] is JsonObject subKeys)
            {
                foreach (var (sub, _) in subKeys)
                {
                    if (!current.ContainsKey(sub))
                    {
                        // the string form of the default applies to every sub-key
                        current[sub] = (value is JsonObject defaults ? defaults[sub] : value)?.DeepClone();
                        added.Add($"{key}.{sub}");
                    }
                }
            }
        }

        if (added.Count > 0)
        {
            AiflowJson.Write(ConfigPath, user);
        }

        return added;
    }

    /// <summary><c>advice</c>: advice about project settings left from the defaults of earlier versions: key → text.</summary>
    public Dictionary<string, string> Advice() =>
        AiflowJson.Read(ConfigPath) is JsonObject user ? Settings.StaleSettings(user) : [];

    /// <summary><c>new_advice</c>: advice the project has not heard yet. Each is given once: <c>advice.json</c> remembers.</summary>
    public Dictionary<string, string> NewAdvice()
    {
        var path = Path.Combine(Runs, "advice.json");
        var seen = (JsonRead.Or((AiflowJson.Read(path) as JsonObject)?["seen"], null) as JsonArray ?? [])
            .Select(JsonRead.AsString).OfType<string>().ToList();
        var fresh = Advice().Where(a => !seen.Contains(a.Key)).ToDictionary(a => a.Key, a => a.Value);
        if (fresh.Count > 0)
        {
            AiflowJson.Write(path, new JsonObject { ["seen"] = Strings(TextTools.Sorted(seen.Concat(fresh.Keys).Distinct())) });
        }

        return fresh;
    }

    /// <summary><c>set_config</c>: changes one key of <c>.aiflow/config.json</c> and keeps the rest of the file as it is.</summary>
    public void SetConfig(string key, JsonNode? value)
    {
        if (AiflowJson.Read(ConfigPath) is not JsonObject user)
        {
            throw new AiflowError(Lang.L(".aiflow/config.json не найден или повреждён — выполните aiflow init",
                ".aiflow/config.json is missing or damaged — run aiflow init"));
        }

        user[key] = value?.DeepClone();
        AiflowJson.Write(ConfigPath, user);
    }

    /// <summary>The project's own <c>.aiflow/config.json</c> as it is on disk, without the defaults; null when missing or damaged.</summary>
    public JsonObject? UserConfig() => AiflowJson.Read(ConfigPath) as JsonObject;

    /// <summary>
    /// Changes several keys of <c>.aiflow/config.json</c> in one write and keeps the rest of the file as it is. A dotted
    /// key (<c>worker_model.trivial</c>) is a key of the nested dictionary; a string in place of that dictionary first
    /// becomes a dictionary with the string for every sub-key of the default. <paramref name="reset"/> removes keys,
    /// so the default applies again; a dictionary left empty is removed too.
    /// </summary>
    public void UpdateConfig(IReadOnlyDictionary<string, JsonNode?> set, IEnumerable<string> reset)
    {
        if (AiflowJson.Read(ConfigPath) is not JsonObject user)
        {
            throw new AiflowError(Lang.L(".aiflow/config.json не найден или повреждён — выполните aiflow init",
                ".aiflow/config.json is missing or damaged — run aiflow init"));
        }

        ApplyUpdate(user, set, reset);
        AiflowJson.Write(ConfigPath, user);
    }

    /// <summary>
    /// The changes of <see cref="UpdateConfig"/> on a config in memory (a project file or the service file of the
    /// defaults): dotted keys, the string form of a dictionary, reset keys and empty dictionaries.
    /// </summary>
    public static void ApplyUpdate(JsonObject user, IReadOnlyDictionary<string, JsonNode?> set, IEnumerable<string> reset)
    {
        // the dictionary of a dotted key; the old string form becomes a dictionary with the string for every sub-key
        JsonObject Nested(string top)
        {
            if (user[top] is JsonObject sub)
            {
                return sub;
            }

            sub = [];
            if (user[top] is JsonValue scalar && Settings.DefaultConfig()[top] is JsonObject defaults)
            {
                foreach (var (name, _) in defaults)
                {
                    sub[name] = scalar.DeepClone();
                }
            }

            user[top] = sub;
            return sub;
        }

        foreach (var (key, value) in set)
        {
            var dot = key.IndexOf('.', StringComparison.Ordinal);
            if (dot < 0)
            {
                user[key] = value?.DeepClone();
                continue;
            }

            Nested(key[..dot])[key[(dot + 1)..]] = value?.DeepClone();
        }

        foreach (var key in reset)
        {
            var dot = key.IndexOf('.', StringComparison.Ordinal);
            if (dot < 0)
            {
                user.Remove(key);
                continue;
            }

            var top = key[..dot];
            if (user[top] is null)
            {
                continue;
            }

            var sub = Nested(top);
            sub.Remove(key[(dot + 1)..]);
            if (sub.Count == 0)
            {
                user.Remove(top);
            }
        }
    }

    /// <summary>
    /// <c>queue</c>: <c>pauses</c> are the pause reasons <c>{reason: {at, until, note}}</c>, <c>review_locks</c> the tasks
    /// whose PRs are in review. A file of an old version (one pause, one lock) is converted.
    /// </summary>
    public JsonObject Queue()
    {
        var q = JsonRead.Or(AiflowJson.Read(Path.Combine(Runs, "queue.json")), null) as JsonObject ?? [];
        if (q["pauses"] is not JsonObject)
        {
            var old = q["paused"];
            q["pauses"] = old is JsonObject o
                ? new JsonObject { [JsonRead.Str(JsonRead.Or(o["reason"], JsonValue.Create("manual")))] = o.DeepClone() }
                : new JsonObject();
        }

        if (q["review_locks"] is not JsonArray)
        {
            q["review_locks"] = JsonRead.Truthy(q["review_lock"]) ? new JsonArray(q["review_lock"]!.DeepClone()) : new JsonArray();
        }

        return SyncQueue(q);
    }

    /// <summary><c>save_queue</c>.</summary>
    public void SaveQueue(JsonObject q) => AiflowJson.Write(Path.Combine(Runs, "queue.json"), SyncQueue(q));

    /// <summary>The folder of a task; an id that is not one name (<see cref="TaskStates.IsTaskFolder"/>) has none.</summary>
    private string TaskFolder(string tid) => TaskStates.IsTaskFolder(tid)
        ? Path.Combine(Runs, tid)
        : throw new AiflowError(Lang.L($"недопустимый id задачи: {AiflowJson.Line(tid)}", $"not a task id: {AiflowJson.Line(tid)}"));

    // a file of the task folder; an id that is not one name has no task
    private JsonNode? ReadOf(string tid, string file) =>
        TaskStates.IsTaskFolder(tid) ? AiflowJson.Read(Path.Combine(TaskFolder(tid), file)) : null;

    /// <summary>The fingerprint of the diff the reviewer approved.</summary>
    public string ApprovedPath(string tid) => Path.Combine(TaskFolder(tid), "approved.json");

    public string TaskPath(string tid) => Path.Combine(TaskFolder(tid), "task.json");

    /// <summary>The result of the plan review (<c>aiflow review-plan</c>).</summary>
    public string PlanReviewPath(string tid) => Path.Combine(TaskFolder(tid), "plan-review.json");

    /// <summary>The planner's notes about the code for the worker.</summary>
    public string NotesPath(string tid) => Path.Combine(TaskFolder(tid), "notes.md");

    public JsonObject? Task(string tid) => ReadOf(tid, "task.json") as JsonObject;

    /// <summary><c>tasks</c>: every task with an id, by <c>(created_at, id)</c>.</summary>
    public List<JsonObject> Tasks()
    {
        if (!Directory.Exists(Runs))
        {
            return [];
        }

        var output = new List<JsonObject>();
        foreach (var dir in Directory.GetDirectories(Runs).Order(StringComparer.Ordinal))
        {
            if (AiflowJson.Read(Path.Combine(dir, "task.json")) is JsonObject t && JsonRead.Truthy(t["id"]))
            {
                output.Add(t);
            }
        }

        return output
            .OrderBy(t => JsonRead.Truthy(t["created_at"]) ? JsonRead.Str(t["created_at"]) : string.Empty, StringComparer.Ordinal)
            .ThenBy(t => JsonRead.Str(t["id"]), StringComparer.Ordinal)
            .ToList();
    }

    public void SaveTask(JsonObject t) => AiflowJson.Write(TaskPath(JsonRead.Str(t["id"])), t);

    public JsonNode? Report(string tid) => ReadOf(tid, "report.json");

    public JsonNode? Review(string tid) => ReadOf(tid, "review.json");

    /// <summary><c>log</c>: a line <c>{"at", …entry}</c> in <c>&lt;id&gt;/log.jsonl</c>.</summary>
    public void Log(string tid, JsonObject entry)
    {
        var dir = TaskFolder(tid);
        Directory.CreateDirectory(dir);
        var line = new JsonObject { ["at"] = Time.Iso(_clock) };
        foreach (var (key, value) in entry)
        {
            line[key] = value?.DeepClone();
        }

        AiflowJson.AppendLine(Path.Combine(dir, "log.jsonl"), AiflowJson.Line(line));
    }

    /// <summary><c>event</c>: a line of the project journal <c>events.jsonl</c>.</summary>
    public JsonObject Event(string kind, string? tid, string text)
    {
        var ev = new JsonObject { ["at"] = Time.Iso(_clock), ["kind"] = kind, ["task"] = tid, ["text"] = text };
        Directory.CreateDirectory(Runs);
        AiflowJson.AppendLine(Path.Combine(Runs, "events.jsonl"), AiflowJson.Line(ev));
        return ev;
    }

    /// <summary><c>events</c>: the last <paramref name="limit"/> lines of the journal; lines that do not parse are skipped.</summary>
    public List<JsonNode?> Events(int limit = 50) =>
        ParseLines(TextTools.Last(ReadLines(Path.Combine(Runs, "events.jsonl")), limit));

    /// <summary><c>command</c>: queues a command for the next queue pass. Returns its id: it can be dropped until then.</summary>
    public string Command(JsonObject cmd)
    {
        var cid = Guid.NewGuid().ToString("N")[..12];
        var lockFile = CommandsLock();
        try
        {
            var line = new JsonObject { ["at"] = Time.Iso(_clock), ["cid"] = cid };
            foreach (var (key, value) in cmd)
            {
                line[key] = value?.DeepClone();
            }

            AiflowJson.AppendLine(CommandsPath, AiflowJson.Line(line));
        }
        finally
        {
            lockFile.Release();
        }

        return cid;
    }

    /// <summary><c>pending_commands</c>: the commands not taken yet, without the lock.</summary>
    public List<JsonNode?> PendingCommands() => ParseLines(ReadLines(CommandsPath));

    /// <summary>
    /// <c>take_commands</c>: takes the queued commands, in their order: <c>commands.jsonl</c> becomes
    /// <c>commands.taken.jsonl</c>, and each command stays there until <see cref="ConfirmCommand"/>. Commands left there by
    /// a pass that stopped come first, alone; the new ones come with the next call. On Windows the file cannot be renamed
    /// while another thread reads it: 20 tries; if it is still busy, the commands stay for the next pass. Only the queue
    /// pass calls this (under its lock).
    /// </summary>
    public List<JsonNode?> TakeCommands()
    {
        if (!File.Exists(CommandsPath) && !File.Exists(TakenPath))
        {
            return [];
        }

        var lockFile = CommandsLock();
        if (!lockFile.Held)
        {
            return []; // a drop or a write holds the lock: the next pass takes the commands
        }

        try
        {
            if (File.Exists(TakenPath))
            {
                if (Taken() is { Count: > 0 } left)
                {
                    return [.. left];
                }

                File.Delete(TakenPath); // no command in it
            }

            if (!File.Exists(CommandsPath) || !WhenFree(() => File.Move(CommandsPath, TakenPath)))
            {
                return [];
            }

            var cmds = Taken();
            if (cmds.Count == 0)
            {
                File.Delete(TakenPath);
            }

            return [.. cmds];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return []; // the taken file is busy: its commands stay in it for the next pass
        }
        finally
        {
            lockFile.Release();
        }
    }

    /// <summary>
    /// Removes a command of <see cref="TakeCommands"/> whose result is saved; the last one removes the file. False: the
    /// file stays busy and the command is still in it, so the pass must not go on to the next one.
    /// </summary>
    public bool ConfirmCommand(JsonObject cmd)
    {
        try
        {
            var left = Taken();
            var cid = JsonRead.AsString(cmd["cid"]);
            var i = left.FindIndex(c => string.IsNullOrEmpty(cid) ? JsonNode.DeepEquals(c, cmd) : JsonRead.AsString(c["cid"]) == cid);
            if (i >= 0)
            {
                left.RemoveAt(i);
            }

            if (left.Count == 0)
            {
                return WhenFree(() => File.Delete(TakenPath));
            }

            var tmp = Path.Combine(Runs, $".commands.taken.{Environment.ProcessId}.tmp");
            File.WriteAllBytes(tmp, AiflowJson.TextModeBytes(string.Concat(left.Select(c => AiflowJson.Line(c) + "\n"))));
            return WhenFree(() => File.Move(tmp, TakenPath, overwrite: true));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// <c>drop_command</c>: drops a command the queue has not applied yet. Returns the dropped command; null when it is
    /// gone (a queue pass took it) or never was.
    /// </summary>
    public JsonObject? DropCommand(string? cid)
    {
        if (string.IsNullOrEmpty(cid))
        {
            return null;
        }

        var lockFile = CommandsLock();
        if (!lockFile.Held)
        {
            return null;
        }

        try
        {
            var cmds = PendingCommands();
            var gone = cmds.OfType<JsonObject>().FirstOrDefault(c => JsonRead.AsString(c["cid"]) == cid);
            if (gone is null)
            {
                return null;
            }

            var rest = cmds.Where(c => !ReferenceEquals(c, gone));
            var tmp = Path.Combine(Runs, $".commands.{Environment.ProcessId}.tmp");
            File.WriteAllBytes(tmp, AiflowJson.TextModeBytes(string.Concat(rest.Select(c => AiflowJson.Line(c) + "\n"))));
            File.Move(tmp, CommandsPath, overwrite: true);
            return gone;
        }
        finally
        {
            lockFile.Release();
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static JsonObject Copy(JsonNode? node) => node is JsonObject o ? (JsonObject)o.DeepClone() : [];

    private static JsonArray Strings(IEnumerable<string> items) => new([.. items.Select(s => (JsonNode)JsonValue.Create(s))]);

    // read_text(encoding="utf-8", errors="replace").splitlines(); a missing file has no lines. The file is shared for
    // writing as in Python, so an append of the other engine goes on; a file being replaced (drop_command) is read
    // again. After 40 tries the error goes up: an empty answer would let take_commands delete unread commands.
    private static List<string> ReadLines(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var text = Utf8.GetString(AiflowJson.ReadShared(path));
                return TextTools.SplitLines(text.Replace("\r\n", "\n", StringComparison.Ordinal));
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return [];
            }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && attempt < 39)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static List<JsonNode?> ParseLines(IEnumerable<string> lines)
    {
        var output = new List<JsonNode?>();
        foreach (var line in lines)
        {
            if (AiflowJson.TryParse(line, out var node))
            {
                output.Add(node);
            }
        }

        return output;
    }

    // the commands a pass took and has not confirmed yet
    private string TakenPath => Path.Combine(Runs, "commands.taken.jsonl");

    private List<JsonObject> Taken() => [.. ParseLines(ReadLines(TakenPath)).OfType<JsonObject>()];

    // On Windows a file cannot be renamed or deleted while another handle reads it: 20 tries, 50 ms apart.
    private static bool WhenFree(Action change)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                change();
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }

        return false;
    }

    // Writing, taking and dropping commands go under one lock: otherwise a drop that rewrites the file could bring back
    // a command a pass already took.
    private FileLock CommandsLock()
    {
        Directory.CreateDirectory(Runs);
        var lockFile = new FileLock(Path.Combine(Runs, "commands.lock"), staleMinutes: 1, _clock);
        lockFile.Acquire(waitSeconds: 10);
        return lockFile;
    }
}
