using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Service.Actions;

/// <summary>
/// The cleaned snapshot of the projects for the server (<c>DROP_KEYS</c>, <c>SECRET_CONFIG_RE</c>, <c>sanitize</c>,
/// <c>remote_projects</c>, <c>remote_state</c>, <c>zulu</c> of <c>aiflow_actions.py</c>): what leaves the machine has no
/// paths, no tokens and no commands of the project.
/// </summary>
public static partial class RemoteState
{
    /// <summary><c>DROP_KEYS</c>: keys removed at any depth.</summary>
    public static readonly IReadOnlySet<string> DropKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "root", "env", "test_command", "worktree_setup", "after_merge", "step_scripts", "scripts_pending", "panel_token",
        "token", "open_url",
    };

    /// <summary>
    /// <c>SECRET_CONFIG_RE</c>: a <c>config</c> event whose text carries the test command or the worktree setup; only its
    /// name stays.
    /// </summary>
    [GeneratedRegex(@"^(команда тестов|test command|подготовка рабочей копии|worktree setup)\s*:", RegexOptions.IgnoreCase)]
    public static partial Regex SecretConfigRegex();

    /// <summary>
    /// <c>sanitize</c>: <paramref name="value"/> without what does not leave the machine: the paths (the project root →
    /// <c>&lt;project&gt;</c>, the home folder → <c>~</c>), the keys of <see cref="DropKeys"/> at any depth and the values in
    /// the <c>config</c> events of the test command and the worktree setup. <paramref name="home"/>: the home folder
    /// (null: this user's).
    /// </summary>
    public static JsonNode? Sanitize(JsonNode? value, string? root = null, string? home = null) =>
        Sanitize(value, root is null ? [] : new[] { root }, home);

    /// <summary>
    /// The same for a value that can name several projects (the result of a command): each of <paramref name="roots"/> →
    /// <c>&lt;project&gt;</c>, the longest path first, so that a project inside the folder of another one is replaced whole.
    /// </summary>
    public static JsonNode? Sanitize(JsonNode? value, IEnumerable<string> roots, string? home = null) =>
        Clean(value, PathRules(roots, home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

    /// <summary>
    /// <c>remote_projects</c>: the projects the server sees, cleaned: all but the initialized ones with
    /// <c>"remote": false</c> in <c>.aiflow/config.json</c>.
    /// </summary>
    public static JsonArray RemoteProjects(IEnumerable<KeyValuePair<string, Store>> stores, Func<string, Store, JsonObject> projectState,
        string? home = null)
    {
        var output = new JsonArray();
        foreach (var (key, store) in stores)
        {
            if (store.Initialized && Hidden(store))
            {
                continue;
            }

            output.Add(Sanitize(projectState(key, store), store.Root, home));
        }

        return output;
    }

    /// <summary>The project is closed to the server: <c>"remote": false</c> in its config.</summary>
    public static bool Hidden(Store store) => store.Config()["remote"] is JsonValue v && v.GetValueKind() == JsonValueKind.False;

    /// <summary><c>remote_state</c>: the snapshot of the node for <c>PUT /node/v1/state</c>.</summary>
    public static JsonObject State(IEnumerable<KeyValuePair<string, Store>> stores, Func<string, Store, JsonObject> projectState,
        long seq, TimeProvider? clock = null, string? home = null) => new()
        {
            ["plugin_version"] = BuildInfo.Version,
            ["lang"] = Lang.Current,
            ["now"] = Zulu((clock ?? TimeProvider.System).GetUtcNow()),
            ["seq"] = seq,
            ["projects"] = RemoteProjects(stores, projectState, home),
        };

    /// <summary><c>zulu</c>: <c>%Y-%m-%dT%H:%M:%SZ</c> in UTC.</summary>
    public static string Zulu(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary><c>_path_re</c>: the replacements of the paths, the longest first; case-insensitive on Windows.</summary>
    private static List<(Regex Rx, string Replacement)> PathRules(IEnumerable<string> roots, string home)
    {
        var pairs = new List<(string Text, string Replacement)>();
        foreach (var root in roots)
        {
            pairs.Add((root, "<project>"));
            pairs.Add((root.Replace('\\', '/'), "<project>"));
        }

        if (home.Length > 1)
        {
            pairs.Add((home, "~"));
            pairs.Add((home.Replace('\\', '/'), "~"));
        }

        var options = OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<(Regex, string)>();
        foreach (var (text, replacement) in pairs.OrderByDescending(p => p.Text.Length))
        {
            if (text.Length > 0 && seen.Add(text))
            {
                output.Add((new Regex(Regex.Escape(text), options), replacement));
            }
        }

        return output;
    }

    private static JsonNode? Clean(JsonNode? value, List<(Regex Rx, string Replacement)> rules, bool folder = false)
    {
        switch (value)
        {
            case JsonObject obj:
                var output = new JsonObject();
                foreach (var (key, item) in obj)
                {
                    // an attached folder leaves the machine without its path
                    if (DropKeys.Contains(key) || (folder && key == "path"))
                    {
                        continue;
                    }

                    output[key] = key == AttachedFolders.Key && item is JsonArray list
                        ? new JsonArray([.. list.Select(x => Clean(x, rules, folder: true))])
                        : Clean(item, rules);
                }

                if (JsonRead.AsString(output["kind"]) == "config" && output["text"] is JsonValue tv && tv.TryGetValue<string>(out var text))
                {
                    var m = SecretConfigRegex().Match(text);
                    if (m.Success)
                    {
                        output["text"] = m.Groups[1].Value;
                    }
                }

                return output;
            case JsonArray arr:
                return new JsonArray([.. arr.Select(x => Clean(x, rules))]);
            case JsonValue v when v.TryGetValue<string>(out var s):
                foreach (var (rx, replacement) in rules)
                {
                    s = rx.Replace(s, replacement.Replace("$", "$$", StringComparison.Ordinal));
                }

                return s;
            default:
                return value?.DeepClone();
        }
    }
}
