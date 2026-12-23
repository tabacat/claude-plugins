using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// A folder attached to the project (<c>folders</c> of <c>.aiflow/config.json</c>): material outside the repository
/// that the sessions of <see cref="Roles"/> are told about and may read.
/// </summary>
public sealed record AttachedFolder(string Path, string Label, string Description, string Access, IReadOnlyList<string> Roles)
{
    /// <summary><c>access: "write"</c>: the sessions may also write into it.</summary>
    public bool Write => Access == "write";
}

/// <summary>What the disk says about an attached folder.</summary>
public sealed record FolderStatus(bool Exists, long Files, bool Capped, DateTime? ModifiedUtc)
{
    /// <summary>The last modification as ISO UTC (<c>2026-01-02T03:04:05+00:00</c>); null when the folder is missing.</summary>
    public string? Modified => ModifiedUtc is { } m ? AttachedFolders.Iso(m) : null;
}

/// <summary>What a launch of a role gets: the prompt block, the folders for <c>--add-dir</c>, the folders not on disk.</summary>
public sealed record FolderLaunch(string Block, IReadOnlyList<string> Dirs, IReadOnlyList<AttachedFolder> Missing);

/// <summary>
/// The attached folders of a project: the check of the config key, the typed reader, the status from disk (with a
/// cache) and the text the sessions get. The content of a folder is never copied: only its path, label, access and
/// description.
/// </summary>
public static class AttachedFolders
{
    /// <summary>The config key.</summary>
    public const string Key = "folders";

    /// <summary>The walk of a folder stops after so many files.</summary>
    public const int FileCap = 10_000;

    /// <summary>The roles a folder can be given to, in this order.</summary>
    public static readonly IReadOnlyList<string> Roles = ["planner", "designer", "worker", "reviewer"];

    /// <summary>The accesses: <c>read</c> (the default) and <c>write</c>.</summary>
    public static readonly IReadOnlyList<string> Accesses = ["read", "write"];

    private static readonly ConcurrentDictionary<string, (DateTimeOffset At, FolderStatus Status)> Cache = new(StringComparer.Ordinal);

    /// <summary>How long a status from disk is reused.</summary>
    public static TimeSpan CacheTtl { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// A path for comparison: full, without the final separator, lower case on Windows. Two folders with the same
    /// normalised path are the same folder.
    /// </summary>
    public static string Norm(string path)
    {
        var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
        return OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
    }

    /// <summary>ISO UTC with seconds: <c>2026-01-02T03:04:05+00:00</c>.</summary>
    public static string Iso(DateTime utc) =>
        utc.ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'", CultureInfo.InvariantCulture);

    /// <summary>
    /// Checks a new value of <c>folders</c>: the error text, or null and the value to write (texts trimmed, the final
    /// separator of a path dropped, <c>access</c> filled in, <c>roles</c> without repeats in the order of
    /// <see cref="Roles"/>). Null is "no folders".
    /// </summary>
    public static string? Check(JsonNode? value, out JsonNode? normalized)
    {
        normalized = null;
        if (value is null)
        {
            normalized = new JsonArray();
            return null;
        }

        if (value is not JsonArray items)
        {
            return Lang.L("нужен список папок", "a list of folders is needed");
        }

        var output = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            var n = i + 1;
            if (Parse(items[i], out var folder) is { } error)
            {
                return Lang.L($"папка {n}: ", $"folder {n}: ") + error;
            }

            if (!seen.Add(Norm(folder!.Path)))
            {
                return Lang.L($"папка {n}: папка с таким путём уже подключена", $"folder {n}: a folder with this path is already attached");
            }

            output.Add(ToJson(folder));
        }

        normalized = output;
        return null;
    }

    /// <summary>The folders of a config; entries that do not pass the check are left out.</summary>
    public static List<AttachedFolder> Read(JsonObject cfg)
    {
        var output = new List<AttachedFolder>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in cfg[Key] as JsonArray ?? [])
        {
            if (Parse(item, out var folder) is null && seen.Add(Norm(folder!.Path)))
            {
                output.Add(folder);
            }
        }

        return output;
    }

    /// <summary>The configured folder whose path is <paramref name="path"/> (compared by <see cref="Norm"/>); null when none.</summary>
    public static AttachedFolder? Find(JsonObject cfg, string path)
    {
        string want;
        try
        {
            if (!System.IO.Path.IsPathFullyQualified(path.Trim()))
            {
                return null;
            }

            want = Norm(path.Trim());
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        return Read(cfg).FirstOrDefault(f => Norm(f.Path) == want);
    }

    /// <summary>
    /// What a launch of <paramref name="role"/> (<c>planner</c>, <c>worker</c>, <c>reviewer</c>) gets: the folders of
    /// the role that exist now; the missing ones apart, for the task log.
    /// </summary>
    public static FolderLaunch ForRole(JsonObject cfg, string role, IReadOnlyDictionary<string, string>? planTimes = null)
    {
        var present = new List<AttachedFolder>();
        var missing = new List<AttachedFolder>();
        foreach (var f in Read(cfg).Where(f => f.Roles.Contains(role)))
        {
            (Directory.Exists(f.Path) ? present : missing).Add(f);
        }

        var lines = present.Select(f => (f, planTimes is not null && ChangedAfter(f, planTimes)));
        return new FolderLaunch(PromptBlock(lines), [.. present.Select(f => f.Path)], missing);
    }

    /// <summary>The folders of <paramref name="role"/> with <c>access: "write"</c> that exist now: extra write roots.</summary>
    public static List<string> WriteRoots(JsonObject cfg, string role) =>
        [.. Read(cfg).Where(f => f.Write && f.Roles.Contains(role) && Directory.Exists(f.Path)).Select(f => f.Path)];

    /// <summary>
    /// The prompt block: one line per folder, with its access and description; <c>Changed</c> adds "changed after the
    /// plan". Empty when there are no folders.
    /// </summary>
    public static string PromptBlock(IEnumerable<(AttachedFolder Folder, bool Changed)> folders)
    {
        var lines = folders.Select(x =>
        {
            var f = x.Folder;
            var line = $"- {f.Label} — {f.Path} ({(f.Write ? "read and write" : "read-only")})";
            if (f.Description.Length > 0)
            {
                line += $": {f.Description}";
            }

            return x.Changed ? line + " — changed after the plan" : line;
        }).ToList();
        return lines.Count == 0
            ? string.Empty
            : "\n\nFolders attached to the project, outside the working copy — read them when relevant:\n" + string.Join("\n", lines);
    }

    /// <summary>
    /// <c>folder_times</c> of a task: the normalised path → the last modification, for every configured folder that
    /// exists, whatever its roles. Read from disk now, without the cache.
    /// </summary>
    public static JsonObject Times(JsonObject cfg)
    {
        var output = new JsonObject();
        foreach (var f in Read(cfg))
        {
            if (Scan(f.Path).Modified is { } modified)
            {
                output[Norm(f.Path)] = modified;
            }
        }

        return output;
    }

    /// <summary>The recorded <c>folder_times</c> of a task as a dictionary (empty when none).</summary>
    public static Dictionary<string, string> TimesOf(JsonObject task) =>
        (task[TaskKeys.FolderTimes] as JsonObject ?? [])
            .Where(kv => JsonRead.AsString(kv.Value) is not null)
            .ToDictionary(kv => kv.Key, kv => JsonRead.Str(kv.Value), StringComparer.Ordinal);

    /// <summary>
    /// The folder changed after the plan: its modification now is later than the one recorded at the planner launch.
    /// A folder with no recorded time is not marked.
    /// </summary>
    public static bool ChangedAfter(AttachedFolder folder, IReadOnlyDictionary<string, string> planTimes)
    {
        if (!planTimes.TryGetValue(Norm(folder.Path), out var recorded)
            || !DateTimeOffset.TryParse(recorded, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var then))
        {
            return false;
        }

        return Scan(folder.Path).ModifiedUtc is { } now && Truncate(now) > then.UtcDateTime;
    }

    /// <summary>
    /// <c>folders</c> of a project in <c>/api/state</c>: each folder with its status from disk (cached for
    /// <see cref="CacheTtl"/>); null when none is configured.
    /// </summary>
    public static JsonArray? StateEntries(JsonObject cfg, TimeProvider? clock = null)
    {
        var folders = Read(cfg);
        if (folders.Count == 0)
        {
            return null;
        }

        var output = new JsonArray();
        foreach (var f in folders)
        {
            var s = Status(f.Path, clock);
            var entry = ToJson(f);
            entry["status"] = s.Exists ? "ok" : "missing";
            entry["files"] = s.Files;
            entry["files_capped"] = s.Capped;
            entry["modified"] = s.Modified;
            output.Add(entry);
        }

        return output;
    }

    /// <summary>The status of a folder, from the cache while it is younger than <see cref="CacheTtl"/>.</summary>
    public static FolderStatus Status(string path, TimeProvider? clock = null)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var key = Norm(path);
        if (Cache.TryGetValue(key, out var hit) && now - hit.At < CacheTtl && now >= hit.At)
        {
            return hit.Status;
        }

        var status = Scan(path);
        Cache[key] = (now, status);
        return status;
    }

    /// <summary>
    /// The status of a folder read from disk now: the files counted recursively (<c>.git</c> skipped, at most
    /// <see cref="FileCap"/>) and the latest modification of the folder, its files and subfolders.
    /// </summary>
    public static FolderStatus Scan(string path)
    {
        if (!Directory.Exists(path))
        {
            return new FolderStatus(false, 0, false, null);
        }

        var latest = Directory.GetLastWriteTimeUtc(path);
        long files = 0;
        var capped = false;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.Count > 0 && !capped)
        {
            var dir = pending.Pop();
            try
            {
                foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options))
                {
                    if (e is DirectoryInfo sub)
                    {
                        if (sub.Name == ".git")
                        {
                            continue;
                        }

                        pending.Push(sub.FullName);
                    }
                    else
                    {
                        if (files >= FileCap)
                        {
                            capped = true;
                            break;
                        }

                        files++;
                    }

                    if (e.LastWriteTimeUtc > latest)
                    {
                        latest = e.LastWriteTimeUtc;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a folder that vanished or cannot be read is skipped
            }
        }

        return new FolderStatus(true, files, capped, Truncate(latest));
    }

    private static DateTime Truncate(DateTime utc) =>
        new(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);

    private static JsonObject ToJson(AttachedFolder f) => new()
    {
        ["path"] = f.Path,
        ["label"] = f.Label,
        ["description"] = f.Description,
        ["access"] = f.Access,
        ["roles"] = new JsonArray([.. f.Roles.Select(r => (JsonNode?)r)]),
    };

    private static string? Parse(JsonNode? item, out AttachedFolder? folder)
    {
        folder = null;
        if (item is not JsonObject o)
        {
            return Lang.L("нужен объект с path, label, access, roles", "an object with path, label, access, roles is needed");
        }

        if (Text(o["path"], 1000, out var path) is { } pathError)
        {
            return "path: " + pathError;
        }

        bool qualified;
        try
        {
            qualified = path.Length > 0 && System.IO.Path.IsPathFullyQualified(path);
        }
        catch (ArgumentException)
        {
            qualified = false;
        }

        if (!qualified)
        {
            return Lang.L("path: нужен полный путь к папке", "path: a full path to the folder is needed");
        }

        path = System.IO.Path.TrimEndingDirectorySeparator(path);
        try
        {
            _ = Norm(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Lang.L("path: неверный путь", "path: an invalid path");
        }

        if (Text(o["label"], 60, out var label) is { } labelError)
        {
            return "label: " + labelError;
        }

        if (label.Length == 0)
        {
            return Lang.L("label: метка не может быть пустой", "label: the label cannot be empty");
        }

        var description = string.Empty;
        if (o["description"] is not null && Text(o["description"], 1000, out description) is { } descriptionError)
        {
            return "description: " + descriptionError;
        }

        var access = "read";
        if (o["access"] is not null)
        {
            access = JsonRead.AsString(o["access"])?.Trim() ?? string.Empty;
            if (!Accesses.Contains(access))
            {
                return Lang.L("access: read или write", "access: read or write");
            }
        }

        if (o["roles"] is not JsonArray roles)
        {
            return Lang.L("roles: нужен список ролей", "roles: a list of roles is needed");
        }

        var given = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in roles)
        {
            var role = JsonRead.AsString(r);
            if (role is null || !Roles.Contains(role))
            {
                return Lang.L("roles: только planner, designer, worker, reviewer", "roles: only planner, designer, worker, reviewer");
            }

            given.Add(role);
        }

        if (given.Count == 0)
        {
            return Lang.L("roles: нужна хотя бы одна роль", "roles: at least one role is needed");
        }

        folder = new AttachedFolder(path, label, description, access, [.. Roles.Where(given.Contains)]);
        return null;
    }

    private static string? Text(JsonNode? value, int max, out string text)
    {
        text = string.Empty;
        if (value is not JsonValue v || v.GetValueKind() != JsonValueKind.String)
        {
            return Lang.L("нужна строка", "a string is needed");
        }

        text = v.GetValue<string>().Trim();
        if (text.Contains('\n', StringComparison.Ordinal) || text.Contains('\r', StringComparison.Ordinal))
        {
            return Lang.L("только одна строка", "one line only");
        }

        return text.Length > max ? Lang.L($"не длиннее {max} символов", $"at most {max} characters") : null;
    }
}
