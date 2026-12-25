using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>What aiflow answered to a request for protected paths: the new permissions and the paths it does not give.</summary>
public sealed record PathGrant(IReadOnlyList<string> Added, IReadOnlyList<string> Refused);

/// <summary>Protected paths a task asks for.</summary>
public static partial class ProtectedPaths
{
    /// <summary>How many paths one permission gives.</summary>
    public const int MaxPaths = 20;

    /// <summary>
    /// The paths a session asks for: named after "protected path" and quoted in <c>`…`</c>, <c>"…"</c>, <c>'…'</c> with
    /// a slash. A whole folder (<c>docs/x/</c>) is not taken: only files and patterns.
    /// </summary>
    public static List<string> RequestedPaths(string? text)
    {
        text ??= string.Empty;
        var found = new List<string>();
        foreach (Match m in PathNamedRegex().Matches(text))
        {
            foreach (var raw in SplitRegex().Split(m.Groups[1].Value))
            {
                var part = raw.Trim('`', '\'', '"', '(', ')').TrimEnd('.', ';'); // not a leading dot: .github/…
                if (part.Length > 0 && (part.Contains('/') || part.Contains('*') || ExtensionRegex().IsMatch(part)))
                {
                    found.Add(part);
                }
            }
        }

        foreach (Match q in QuotedRegex().Matches(text))
        {
            found.Add(q.Groups[1].Value);
        }

        var output = new List<string>();
        foreach (var raw in found)
        {
            var f = LeadingDotSlashRegex().Replace(raw, string.Empty, 1);
            if (f.EndsWith('/') || output.Contains(f))
            {
                continue;
            }

            output.Add(f);
        }

        return output;
    }

    /// <summary>
    /// The paths named right after "protected path", in the form that the prompts ask for (<c>protected path
    /// 'package.json': why</c>). A file in the repository root counts too: a name without a slash. In a free text (without
    /// the colon or the dash after the paths) only a quoted name with a dot, a slash or <c>*</c> is a path.
    /// </summary>
    public static List<string> NamedPaths(string? text)
    {
        var output = new List<string>();
        foreach (Match m in PathListRegex().Matches(text ?? string.Empty))
        {
            foreach (var raw in m.Groups[1].Captures.Select(c => c.Value))
            {
                var path = LeadingDotSlashRegex().Replace(raw.Trim('`', '\'', '"'), string.Empty, 1);
                var isPath = m.Groups[2].Success || (path != raw && path.AsSpan().ContainsAny("./*"));
                if (isPath && path.Length > 0 && !path.EndsWith('/') && !output.Contains(path))
                {
                    output.Add(path);
                }
            }
        }

        return output;
    }

    /// <summary>
    /// Protected paths the task needs and does not have yet: the protected files of the last review's findings and the
    /// session's own request. A finished task needs none.
    /// </summary>
    public static List<string> WantedPaths(JsonObject t, JsonObject? review, JsonObject cfg)
    {
        if (JsonRead.AsString(t["state"]) is { } state && TaskStates.Terminal.Contains(state))
        {
            return [];
        }

        var protectedPaths = Strings(cfg["protected_paths"]);
        var output = new List<string>();
        foreach (var c in (JsonRead.Or(review?["comments"], null) as JsonArray ?? []).OfType<JsonObject>())
        {
            var f = (JsonRead.Truthy(c["file"]) ? JsonRead.Str(c["file"]) : string.Empty).Replace('\\', '/');
            if (f.Length > 0 && Globs.PathMatches(f, protectedPaths) && !Allows(t, cfg, f) && !output.Contains(f))
            {
                output.Add(f);
            }
        }

        foreach (var f in Strings(t["path_request"]))
        {
            if (!Allows(t, cfg, f) && !output.Contains(f))
            {
                output.Add(f);
            }
        }

        return output;
    }

    /// <summary>
    /// The task may change this file although it is protected: a person allowed it, or aiflow allowed it to a task of a
    /// goal and the file is not one that only a person allows (<c>goal_keep_paths</c>). Checked for each file, so a wide
    /// glob that aiflow allowed does not open such a file.
    /// </summary>
    public static bool Allows(JsonObject? t, JsonObject cfg, string file) =>
        t is not null
        && (Globs.PathMatches(file, Strings(t["allowed_protected_paths"]))
            || (Globs.PathMatches(file, Strings(t["goal_allowed_paths"]))
                && !Globs.PathMatches(file, Strings(cfg["goal_keep_paths"]))));

    /// <summary>
    /// The globs of a permission without quotes and "./": relative to the repository root, no "..", not everything at
    /// once, 1 to <see cref="MaxPaths"/> of them. Anything else is an <see cref="AiflowError"/>.
    /// </summary>
    public static List<string> CleanPaths(IEnumerable<string> paths)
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
                throw new AiflowError(Lang.L($"некорректный путь: {raw} (нужен glob относительно корня репозитория)",
                    $"bad path: {raw} (a glob relative to the repository root is needed)"));
            }

            if (g is "**" or "*" or "**/*")
            {
                throw new AiflowError(Lang.L("разрешать все пути разом нельзя — укажите конкретную папку или файлы",
                    "all paths at once cannot be allowed: give a folder or files"));
            }

            clean.Add(g);
        }

        return clean.Count is > 0 and <= MaxPaths
            ? clean
            : throw new AiflowError(Lang.L($"укажите от 1 до {MaxPaths} путей", $"give 1 to {MaxPaths} paths"));
    }

    /// <summary>
    /// aiflow itself allows a task of a goal the paths it asks for (under the queue pass lock), by the limits of
    /// <see cref="CleanPaths"/> and without the paths that only a person allows. The permission is kept apart from the
    /// person's (<c>goal_allowed_paths</c>). The granted paths leave the open request; what is refused stays in it.
    /// </summary>
    public static PathGrant ApplyGoalPaths(Store store, JsonObject t, IReadOnlyList<string> paths, JsonObject cfg,
        TimeProvider? clock = null)
    {
        var kept = Strings(cfg["goal_keep_paths"]);
        var added = new List<string>();
        var refused = new List<string>();
        foreach (var raw in paths)
        {
            string glob;
            try
            {
                glob = CleanPaths([raw])[0];
            }
            catch (AiflowError)
            {
                refused.Add(raw);
                continue;
            }

            if (Allows(t, cfg, glob) || added.Contains(glob))
            {
                continue;
            }

            if (added.Count == MaxPaths || Globs.PathMatches(glob, kept))
            {
                refused.Add(glob);
                continue;
            }

            added.Add(glob);
        }

        if (added.Count == 0)
        {
            return new PathGrant(added, refused);
        }

        if (t["goal_allowed_paths"] is not JsonArray allowed)
        {
            t["goal_allowed_paths"] = allowed = [];
        }

        foreach (var g in added)
        {
            allowed.Add(g);
        }

        var open = Strings(t["path_request"]).Where(f => !Allows(t, cfg, f)).ToList();
        if (open.Count > 0)
        {
            t["path_request"] = new JsonArray([.. open.Select(x => (JsonNode)x)]);
        }
        else if (refused.Count == 0)
        {
            t.Remove("path_asked");
            t.Remove("path_request");
        }

        if (t["history"] is not JsonArray history)
        {
            t["history"] = history = [];
        }

        var joined = string.Join(", ", added);
        history.Add(new JsonObject
        {
            ["at"] = Time.Iso(clock),
            ["from"] = t["state"]?.DeepClone(),
            ["to"] = t["state"]?.DeepClone(),
            ["note"] = Lang.L("aiflow разрешил защищённые пути (задача цели): ", "aiflow allowed protected paths (a task of a goal): ") + joined,
        });
        if (JsonRead.AsString(t["state"]) == "needs_human")
        {
            // for the session: always in Russian, not translated
            t["retry_note"] = "aiflow (не человек) разрешил этой задаче защищённые пути: " + joined
                + (refused.Count > 0 ? ". Не разрешил, это может только человек: " + string.Join(", ", refused) : string.Empty);
        }

        store.SaveTask(t);
        var id = JsonRead.Str(t["id"]);
        store.Event("config", id, Lang.L($"{id}: aiflow разрешил защищённые пути задаче цели — ",
            $"{id}: aiflow allowed protected paths to a task of the goal: ") + joined);
        return new PathGrant(added, refused);
    }

    /// <summary>
    /// Records the allowed protected paths of the task (under the queue pass lock). True when the task waits for a
    /// person and must be retried after the permission. The same paths again (a repeated command) with no open request
    /// add nothing to the history and the journal.
    /// </summary>
    public static bool ApplyAllowedPaths(Store store, JsonObject t, IReadOnlyList<string> paths, TimeProvider? clock = null)
    {
        if (t["allowed_protected_paths"] is not JsonArray allowed)
        {
            t["allowed_protected_paths"] = allowed = [];
        }

        var changed = JsonRead.Truthy(t["path_asked"]) || JsonRead.Truthy(t["path_request"]);
        foreach (var g in paths)
        {
            if (!allowed.Any(a => JsonRead.AsString(a) == g))
            {
                allowed.Add(g);
                changed = true;
            }
        }

        t.Remove("path_asked");
        t.Remove("path_request");
        var joined = string.Join(", ", paths);
        if (changed)
        {
            if (t["history"] is not JsonArray history)
            {
                t["history"] = history = [];
            }

            history.Add(new JsonObject
            {
                ["at"] = Time.Iso(clock),
                ["from"] = t["state"]?.DeepClone(),
                ["to"] = t["state"]?.DeepClone(),
                ["note"] = Lang.L("разрешены защищённые пути: ", "protected paths allowed: ") + joined,
            });
        }

        var waits = JsonRead.AsString(t["state"]) == "needs_human";
        if (waits)
        {
            // for the session: always in Russian, not translated
            t["retry_note"] = "человек разрешил защищённые пути: " + string.Join(", ", allowed.Select(JsonRead.Str));
        }

        store.SaveTask(t);
        if (changed)
        {
            var id = JsonRead.Str(t["id"]);
            store.Event("config", id, Lang.L($"{id}: разрешены защищённые пути — ", $"{id}: protected paths allowed: ") + joined);
        }

        return waits;
    }

    /// <summary>The text asks for a protected path.</summary>
    [GeneratedRegex("защищ|protected|allow-path", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex PathAskRegex();

    /// <summary>Claude Code itself refused (the auto mode classifier, a permission rule): no path helps.</summary>
    [GeneratedRegex(@"classifier (?:denied|blocked)|auto[- ]mode classifier|permission (?:rule )?denied|"
        + @"denied (?:the|this) (?:write|edit|bash|command)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex DeniedRegex();

    /// <summary>"Protected path &lt;glob&gt;: &lt;why&gt;", as a session asks for a path.</summary>
    [GeneratedRegex(@"(?:protected paths?|защищённы[йе] пут(?:ь|и))\s*[:\-—]?\s*(.+?)(?::\s|\s[—-]\s|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex PathNamedRegex();

    // group 1: each path (quoted, or a name with a dot, a slash or *); group 2: the end of the list before the reason
    [GeneratedRegex("""(?:protected paths?|защищённы[йе] пут(?:ь|и))\s*:?\s*(?:(?:,\s*|\s+(?:and|и)\s+)?([`"'][^`"'\s]+[`"']|[^\s`"',:]*[./*][^\s`"',:]*))+(\s*:(?=\s|$)|\s+[—–-]\s)?""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PathListRegex();

    private static List<string> Strings(JsonNode? node) =>
        (JsonRead.Or(node, null) as JsonArray ?? []).Select(JsonRead.Str).ToList();

    [GeneratedRegex("^[A-Za-z]:", RegexOptions.CultureInvariant)]
    private static partial Regex DriveRegex();

    [GeneratedRegex(@"[,\s]+(?:and\s+|и\s+)?", RegexOptions.CultureInvariant)]
    private static partial Regex SplitRegex();

    [GeneratedRegex(@"\.\w+$", RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionRegex();

    [GeneratedRegex("""[`"']([^`"'\s]+/[^`"'\s]*)[`"']""", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedRegex();

    [GeneratedRegex(@"^(\./)+", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingDotSlashRegex();
}
