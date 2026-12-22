using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>
/// Protected paths a task asks for (<c>PATH_ASK_RE</c>, <c>DENIED_RE</c>, <c>PATH_NAMED_RE</c>, <c>requested_paths</c>,
/// <c>wanted_paths</c>, <c>apply_allowed_paths</c> of <c>aiflow_core.py</c>).
/// </summary>
public static partial class ProtectedPaths
{
    /// <summary>
    /// <c>requested_paths</c>: the paths a session asks for: named after "protected path" and quoted in <c>`…`</c>,
    /// <c>"…"</c>, <c>'…'</c> with a slash. A whole folder (<c>docs/x/</c>) is not taken: only files and patterns.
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
    /// <c>wanted_paths</c>: protected paths the task needs and does not have yet: the protected files of the last
    /// review's findings and the session's own request. A finished task needs none.
    /// </summary>
    public static List<string> WantedPaths(JsonObject t, JsonObject? review, JsonObject cfg)
    {
        if (JsonRead.AsString(t["state"]) is { } state && TaskStates.Terminal.Contains(state))
        {
            return [];
        }

        var allowed = Strings(t["allowed_protected_paths"]);
        var protectedPaths = Strings(cfg["protected_paths"]);
        var output = new List<string>();
        foreach (var c in (JsonRead.Or(review?["comments"], null) as JsonArray ?? []).OfType<JsonObject>())
        {
            var f = (JsonRead.Truthy(c["file"]) ? JsonRead.Str(c["file"]) : string.Empty).Replace('\\', '/');
            if (f.Length > 0 && Globs.PathMatches(f, protectedPaths) && !Globs.PathMatches(f, allowed) && !output.Contains(f))
            {
                output.Add(f);
            }
        }

        foreach (var f in Strings(t["path_request"]))
        {
            if (!Globs.PathMatches(f, allowed) && !output.Contains(f))
            {
                output.Add(f);
            }
        }

        return output;
    }

    /// <summary>
    /// <c>apply_allowed_paths</c>: records the allowed protected paths of the task (under the queue pass lock). True
    /// when the task waits for a person and must be retried after the permission. The same paths again (a repeated
    /// command) with no open request add nothing to the history and the journal.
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
            // for the session, in Russian as the Python engine writes it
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

    /// <summary><c>PATH_ASK_RE</c>: the text asks for a protected path.</summary>
    [GeneratedRegex("защищ|protected|allow-path", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex PathAskRegex();

    /// <summary><c>DENIED_RE</c>: Claude Code itself refused (the auto mode classifier, a permission rule): no path helps.</summary>
    [GeneratedRegex(@"classifier (?:denied|blocked)|auto[- ]mode classifier|permission (?:rule )?denied|"
        + @"denied (?:the|this) (?:write|edit|bash|command)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex DeniedRegex();

    /// <summary><c>PATH_NAMED_RE</c>: "protected path &lt;glob&gt;: &lt;why&gt;", as a session asks for a path.</summary>
    [GeneratedRegex(@"(?:protected paths?|защищённы[йе] пут(?:ь|и))\s*[:\-—]?\s*(.+?)(?::\s|\s[—-]\s|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex PathNamedRegex();

    private static List<string> Strings(JsonNode? node) =>
        (JsonRead.Or(node, null) as JsonArray ?? []).Select(JsonRead.Str).ToList();

    [GeneratedRegex(@"[,\s]+(?:and\s+|и\s+)?", RegexOptions.CultureInvariant)]
    private static partial Regex SplitRegex();

    [GeneratedRegex(@"\.\w+$", RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionRegex();

    [GeneratedRegex("""[`"']([^`"'\s]+/[^`"'\s]*)[`"']""", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedRegex();

    [GeneratedRegex(@"^(\./)+", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingDotSlashRegex();
}
