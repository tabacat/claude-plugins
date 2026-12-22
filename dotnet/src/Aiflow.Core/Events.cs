using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// External events → the session of a task (<c>aiflow_events.py</c>). An event is an object: <c>text</c> (what the
/// session gets) and what names the task, by rank: <c>task</c> (+ <c>project</c>), <c>path</c> (a file or folder in
/// the task's worktree), <c>branch</c> (<c>ai/&lt;id&gt;</c>), <c>port</c> (a port of the task's <c>aiflow serve</c>).
/// Nothing matches — the single running interactive task (<c>fallback: false</c> turns this off). <c>source</c> and
/// <c>key</c> name the event in its source: a repeat is not delivered; <c>aliases</c> are other ids of the same event.
/// <c>created</c> (ms, s or ISO): an event older than the task is not given to it. The event becomes an amendment of
/// the task (the <c>amend</c> command).
/// </summary>
public static class Events
{
    /// <summary><c>SEEN_KEEP</c>: how many delivered keys <c>events-seen.json</c> keeps.</summary>
    public const int SeenKeep = 5000;

    // _seen_mx: threads of one process wait here; the file lock holds the other processes
    private static readonly Lock SeenGate = new();

    /// <summary>
    /// <c>created_ts</c>: the time of the event in Unix seconds. A number (not a bool) above 0 is milliseconds when it
    /// is above 1e11, else seconds; a string is ISO; anything else is null.
    /// </summary>
    public static double? CreatedTs(JsonNode? v)
    {
        if (v is not JsonValue value)
        {
            return null;
        }

        switch (value.GetValueKind())
        {
            case JsonValueKind.Number:
                var n = JsonRead.Number(value);
                return n > 0 ? (n > 1e11 ? n / 1000 : n) : null;
            case JsonValueKind.String:
                return Time.ParseIso(value.GetValue<string>()) is { } t ? Seconds(t) : null;
            default:
                return null;
        }
    }

    /// <summary><c>task_dirs</c>: the task's worktree and the working folders of its sessions.</summary>
    public static List<string> TaskDirs(Store store, JsonObject t)
    {
        var dirs = new List<string> { Path.Combine(store.Root, ".claude", "worktrees", JsonRead.Str(t["id"])) };
        if (JsonRead.Or(t["sessions"], null) is JsonObject sessions)
        {
            foreach (var (_, list) in sessions)
            {
                foreach (var e in list as JsonArray ?? [])
                {
                    if (e is JsonObject entry && JsonRead.Truthy(entry["cwd"]))
                    {
                        dirs.Add(RealPath.Pure(JsonRead.Str(entry["cwd"])));
                    }
                }
            }
        }

        return dirs;
    }

    /// <summary>
    /// <c>route</c>: the task the event is for, or null. Matches by task id (or branch), then by path, then by port;
    /// among several matches of one kind the interactive task first. Finished tasks and tasks born after the event
    /// are skipped. With a task named or <c>fallback: false</c> there is no fallback to the single interactive task.
    /// </summary>
    public static (Store Store, JsonObject Task)? Route(IEnumerable<string> roots, JsonObject ev, TimeProvider? clock = null)
    {
        var bornLimit = CreatedTs(ev["created"]);
        var wantProject = Text(ev["project"]);
        var tid = Text(ev["task"]);
        var branch = Text(ev["branch"]);
        if (tid.Length == 0 && branch.StartsWith("ai/", StringComparison.Ordinal))
        {
            tid = branch[3..];
        }

        // a relative path (src/App.tsx) does not say whose worktree it is
        var path = JsonRead.Truthy(ev["path"]) ? JsonRead.Str(ev["path"]) : null;
        if (path is not null && !Path.IsPathFullyQualified(path))
        {
            path = null;
        }

        string? resolvedPath = null;
        if (path is not null)
        {
            try
            {
                resolvedPath = RealPath.Resolve(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException)
            {
                // a path that cannot be resolved is inside no folder
            }
        }

        var portValue = ev["port"];
        var port = portValue is null || JsonRead.AsString(portValue) == string.Empty ? null : JsonRead.Int(portValue);
        var byTask = new List<(Store, JsonObject)>();
        var byPath = new List<(Store, JsonObject)>();
        var byPort = new List<(Store, JsonObject)>();
        var live = new List<(Store, JsonObject)>();
        foreach (var root in roots)
        {
            var store = new Store(RealPath.Pure(root), clock);
            if (!store.Initialized)
            {
                continue;
            }

            if (wantProject.Length > 0 && !RealPath.Same(store.Root, wantProject) && RootName(store.Root) != wantProject)
            {
                continue;
            }

            foreach (var t in store.Tasks())
            {
                if (JsonRead.AsString(t["state"]) is { } state && TaskStates.Terminal.Contains(state))
                {
                    continue;
                }

                var born = Time.ParseIso(JsonRead.Truthy(t["created_at"]) ? JsonRead.Str(t["created_at"]) : null);
                if (bornLimit is { } limit && limit != 0 && born is { } b && limit < Seconds(b))
                {
                    continue;
                }

                var id = JsonRead.Str(t["id"]);
                if (tid.Length > 0 && id == tid)
                {
                    byTask.Add((store, t));
                }

                if (resolvedPath is not null && TaskDirs(store, t).Any(d => InsideDir(resolvedPath, d)))
                {
                    byPath.Add((store, t));
                }

                if (port is { } p && p != 0 && ServeFile.Entries(store, id)
                        .Any(e => PortEquals((e.Value as JsonObject)?["port"], p)))
                {
                    byPort.Add((store, t));
                }

                if (TaskStates.IsInteractive(t))
                {
                    live.Add((store, t));
                }
            }
        }

        foreach (var found in new[] { byTask, byPath, byPort })
        {
            if (found.Count > 0)
            {
                // sorted(key=not interactive)[0]: the first interactive one, else the first
                return found.FirstOrDefault(x => TaskStates.IsInteractive(x.Item2)) is { Item1: not null } first
                    ? first
                    : found[0];
            }
        }

        if (tid.Length > 0 || ev["fallback"] is JsonValue fallback && fallback.GetValueKind() == JsonValueKind.False)
        {
            return null;
        }

        return live.Count == 1 ? live[0] : null;
    }

    /// <summary><c>seen_key</c>: <c>&lt;source or notify&gt;:&lt;key&gt;</c>, or null when the event has no key.</summary>
    public static string? SeenKey(JsonObject ev)
    {
        var key = ev["key"];
        return key is null || JsonRead.AsString(key) == string.Empty ? null : $"{Source(ev)}:{JsonRead.Str(key)}";
    }

    /// <summary><c>was_seen</c>: the key is in <c>&lt;home&gt;/events-seen.json</c>.</summary>
    public static bool WasSeen(string home, string key) =>
        (JsonRead.Or((JsonRead.Or(AiflowJson.Read(SeenFile(home)), null) as JsonObject)?["seen"], null) as JsonObject)?.ContainsKey(key)
        ?? false;

    /// <summary>
    /// <c>submit</c>: delivers the event. Gives <c>{ok, project, task}</c>, <c>{ok: true, duplicate: true}</c> or
    /// <c>{ok: false, error}</c>; <paramref name="wake"/> is called after a delivery.
    /// </summary>
    public static JsonObject Submit(IEnumerable<string> roots, JsonObject ev, string home, Action? wake = null,
        TimeProvider? clock = null)
    {
        var text = Text(ev["text"]).Trim();
        if (text.Length == 0)
        {
            return Error("empty text");
        }

        var key = SeenKey(ev);
        var fileLock = new FileLock(Path.Combine(home, "events-seen.lock"), staleMinutes: 1, clock);
        Store store;
        JsonObject t;
        lock (SeenGate)
        {
            if (!fileLock.Acquire(waitSeconds: 10))
            {
                return Error("events-seen.json is busy");
            }

            try
            {
                var keys = new List<string>();
                if (key is not null)
                {
                    keys.Add(key);
                    keys.AddRange((JsonRead.Or(ev["aliases"], null) as JsonArray ?? []).Select(a => $"{Source(ev)}:{JsonRead.Str(a)}"));
                }

                if (keys.Any(k => WasSeen(home, k)))
                {
                    return new JsonObject { ["ok"] = true, ["duplicate"] = true };
                }

                if (Route(roots, ev, clock) is not { } found)
                {
                    return Error("no task matches the event");
                }

                (store, t) = found;
                store.Command(new JsonObject
                {
                    ["cmd"] = "amend",
                    ["id"] = t["id"]?.DeepClone(),
                    ["text"] = text,
                    ["source"] = Source(ev),
                    ["author"] = JsonRead.Or(ev["author"], ev["source"])?.DeepClone(),
                });
                foreach (var k in keys)
                {
                    Mark(home, k, clock);
                }
            }
            finally
            {
                fileLock.Release();
            }
        }

        wake?.Invoke();
        return new JsonObject { ["ok"] = true, ["project"] = store.Root, ["task"] = t["id"]?.DeepClone() };
    }

    private static string SeenFile(string home) => Path.Combine(home, "events-seen.json");

    // _mark: remembers the key; past SEEN_KEEP the oldest keys by time go
    private static void Mark(string home, string key, TimeProvider? clock)
    {
        var file = SeenFile(home);
        var old = JsonRead.Or((JsonRead.Or(AiflowJson.Read(file), null) as JsonObject)?["seen"], null) as JsonObject ?? [];
        var seen = (JsonObject)old.DeepClone();
        seen[key] = Time.Iso(clock);
        if (seen.Count > SeenKeep)
        {
            var drop = seen.OrderBy(p => JsonRead.Str(p.Value), StringComparer.Ordinal)
                .Take(seen.Count - SeenKeep)
                .Select(p => p.Key)
                .ToList();
            foreach (var k in drop)
            {
                seen.Remove(k);
            }
        }

        AiflowJson.Write(file, new JsonObject { ["seen"] = seen });
    }

    private static JsonObject Error(string error) => new() { ["ok"] = false, ["error"] = error };

    // str(ev.get("source") or "notify")
    private static string Source(JsonObject ev) => JsonRead.Truthy(ev["source"]) ? JsonRead.Str(ev["source"]) : "notify";

    // str(x or "")
    private static string Text(JsonNode? node) => JsonRead.Truthy(node) ? JsonRead.Str(node) : string.Empty;

    private static double Seconds(DateTimeOffset t) => (t - DateTimeOffset.UnixEpoch).TotalSeconds;

    private static string RootName(string root) => Path.GetFileName(Path.TrimEndingDirectorySeparator(root));

    private static bool InsideDir(string resolvedPath, string dir)
    {
        try
        {
            return RealPath.InsideResolved(resolvedPath, RealPath.Resolve(dir));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            return false;
        }
    }

    // `port in {e.get("port") …}`: a number or a bool equal to the port; a string never is
    private static bool PortEquals(JsonNode? node, long port) => node is JsonValue v && v.GetValueKind() switch
    {
        JsonValueKind.Number => JsonRead.Number(v) == port,
        JsonValueKind.True => port == 1,
        JsonValueKind.False => port == 0,
        _ => false,
    };
}
