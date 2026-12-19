using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>One group of projects of the left column of the panel (<c>project_groups</c> of <c>&lt;home&gt;/config.json</c>).</summary>
/// <param name="Id"><c>g</c> and 8 lowercase hex characters, made by the server.</param>
/// <param name="Name">One line, 1 to <see cref="ProjectGroups.MaxName"/> characters.</param>
/// <param name="Keys">The project keys (<see cref="PanelLinks.ProjectKey"/>), at least two, in the order they joined.</param>
/// <param name="Collapsed">The group shows only its summary row.</param>
public sealed record ProjectGroup(string Id, string Name, IReadOnlyList<string> Keys, bool Collapsed);

/// <summary>
/// The groups of projects: normalization of what the file holds and the operations of the panel action
/// <c>project_groups</c> (<c>join</c>, <c>leave</c>, <c>rename</c>, <c>collapse</c>). Pure: no file is read or written here
/// (<see cref="GlobalSettings.ReadGroups"/> and <see cref="GlobalSettings.ChangeGroups"/> do that), so the service and the
/// demo panel share the rules.
/// </summary>
public static partial class ProjectGroups
{
    /// <summary>The longest name of a group.</summary>
    public const int MaxName = 60;

    /// <summary>The result of <see cref="Apply"/>: the new list, or the localized error and no list.</summary>
    public sealed record Result(IReadOnlyList<ProjectGroup>? Groups, string? Error);

    [GeneratedRegex("^g[0-9a-f]{8}$")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"^(?:Группа|Group) (\d+)$")]
    private static partial Regex DefaultNameRegex();

    /// <summary>
    /// The groups of the value of <c>project_groups</c>; never fails. Order: (1) invalid entries and invalid or duplicate
    /// keys go; (2) a key already taken by an earlier group goes; (3) a group with fewer than two keys goes. Keys of unknown
    /// projects stay: a project that is offline for a moment keeps its group.
    /// </summary>
    public static IReadOnlyList<ProjectGroup> Normalize(JsonNode? value)
    {
        var raw = new List<(string Id, string Name, List<string> Keys, bool Collapsed)>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in (value as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            if (Text(item["id"]) is not { } id || !IdRegex().IsMatch(id) || !ids.Add(id))
            {
                continue;
            }

            var keys = new List<string>();
            foreach (var k in (item["keys"] as JsonArray) ?? [])
            {
                if (Text(k) is { Length: > 0 } key && !keys.Contains(key))
                {
                    keys.Add(key);
                }
            }

            var collapsed = item["collapsed"] is JsonValue c && c.GetValueKind() == JsonValueKind.True;
            raw.Add((id, Text(item["name"]) is { } n ? Clean(n) : string.Empty, keys, collapsed));
        }

        var taken = new HashSet<string>(StringComparer.Ordinal);
        var groups = new List<ProjectGroup>();
        foreach (var (id, name, keys, collapsed) in raw)
        {
            // an earlier group keeps the key, even when that group is dropped for its size afterwards
            var mine = keys.Where(k => !taken.Contains(k)).ToList();
            taken.UnionWith(keys);
            groups.Add(new ProjectGroup(id, name, mine, collapsed));
        }

        return Named(groups.Where(g => g.Keys.Count >= 2).ToList());
    }

    /// <summary>The list as the JSON of the file and of the state.</summary>
    public static JsonArray ToJson(IEnumerable<ProjectGroup> groups) => new([.. groups.Select(g => (JsonNode?)new JsonObject
    {
        ["id"] = g.Id,
        ["name"] = g.Name,
        ["keys"] = new JsonArray([.. g.Keys.Select(k => (JsonNode?)k)]),
        ["collapsed"] = g.Collapsed,
    })]);

    /// <summary>
    /// The groups as the panel sees them: only the keys <paramref name="known"/> serves, and a group left with fewer than
    /// two of them is not sent. The file is not changed.
    /// </summary>
    public static List<ProjectGroup> Visible(IEnumerable<ProjectGroup> groups, Func<string, bool> known) =>
        [.. groups.Select(g => g with { Keys = g.Keys.Where(known).ToList() }).Where(g => g.Keys.Count >= 2)];

    /// <summary>
    /// One operation of the action: <c>join {key, target}</c>, <c>leave {key}</c>, <c>rename {id, value}</c>,
    /// <c>collapse {id, value}</c>. <paramref name="known"/> tells whether the panel serves a project key.
    /// </summary>
    public static Result Apply(IReadOnlyList<ProjectGroup> groups, JsonObject body, Func<string, bool> known)
    {
        var list = groups.ToList();
        return Text(body["op"]) switch
        {
            "join" => Join(list, Text(body["key"]), Text(body["target"]), known),
            "leave" => Leave(list, Text(body["key"]), known),
            "rename" => Rename(list, Text(body["id"]), body["value"]),
            "collapse" => Collapse(list, Text(body["id"]), body["value"]),
            _ => Fail(Lang.L("неизвестная операция с группами", "unknown group operation")),
        };
    }

    private static Result Join(List<ProjectGroup> list, string? key, string? target, Func<string, bool> known)
    {
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(target))
        {
            return Fail(Lang.L("нужны key и target", "key and target are needed"));
        }

        if (key == target)
        {
            return Fail(Lang.L("проект нельзя объединить с самим собой", "a project cannot join itself"));
        }

        if (!known(key))
        {
            return Fail(Lang.L("такого проекта нет в панели", "the panel has no such project"));
        }

        var targetGroup = list.FirstOrDefault(g => g.Id == target);
        if (targetGroup is null && !known(target))
        {
            return Fail(Lang.L("нет такой группы или проекта", "no such group or project"));
        }

        var own = list.FirstOrDefault(g => g.Keys.Contains(key));
        if (own is not null && (own.Id == target || own.Keys.Contains(target)))
        {
            return new Result(list, null); // already together: nothing changes
        }

        if (own is not null)
        {
            Replace(list, own, own with { Keys = own.Keys.Where(k => k != key).ToList() });
        }

        list.RemoveAll(g => g.Keys.Count < 2);
        var into = targetGroup is not null
            ? list.FirstOrDefault(g => g.Id == targetGroup.Id)
            : list.FirstOrDefault(g => g.Keys.Contains(target));
        if (into is not null)
        {
            Replace(list, into, into with { Keys = [.. into.Keys, key] });
        }
        else
        {
            list.Add(new ProjectGroup(NewId(list), DefaultName(list), [target, key], Collapsed: false));
        }

        return new Result(list, null);
    }

    private static Result Leave(List<ProjectGroup> list, string? key, Func<string, bool> known)
    {
        if (string.IsNullOrEmpty(key) || !known(key))
        {
            return Fail(Lang.L("такого проекта нет в панели", "the panel has no such project"));
        }

        if (list.FirstOrDefault(g => g.Keys.Contains(key)) is { } own)
        {
            Replace(list, own, own with { Keys = own.Keys.Where(k => k != key).ToList() });
            list.RemoveAll(g => g.Keys.Count < 2);
        }

        return new Result(list, null);
    }

    private static Result Rename(List<ProjectGroup> list, string? id, JsonNode? value)
    {
        if (list.FirstOrDefault(g => g.Id == id) is not { } group)
        {
            return Fail(Lang.L("нет такой группы", "no such group"));
        }

        var name = Text(value) is { } text ? Clean(text, cut: false) : string.Empty;
        if (name.Length is 0 or > MaxName)
        {
            return Fail(Lang.L($"название группы — от 1 до {MaxName} символов", $"the group name is 1 to {MaxName} characters"));
        }

        Replace(list, group, group with { Name = name });
        return new Result(list, null);
    }

    private static Result Collapse(List<ProjectGroup> list, string? id, JsonNode? value)
    {
        if (list.FirstOrDefault(g => g.Id == id) is not { } group)
        {
            return Fail(Lang.L("нет такой группы", "no such group"));
        }

        if (value is not JsonValue v || v.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
        {
            return Fail(Lang.L("нужно true или false", "true or false is needed"));
        }

        Replace(list, group, group with { Collapsed = v.GetValueKind() == JsonValueKind.True });
        return new Result(list, null);
    }

    private static Result Fail(string error) => new(null, error);

    private static void Replace(List<ProjectGroup> list, ProjectGroup old, ProjectGroup with) => list[list.IndexOf(old)] = with;

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    // one line: whitespace runs become one space, the ends are trimmed
    private static string Clean(string text, bool cut = true)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return cut && line.Length > MaxName ? line[..MaxName].TrimEnd() : line;
    }

    // a group without a name gets the default one
    private static IReadOnlyList<ProjectGroup> Named(List<ProjectGroup> groups)
    {
        for (var i = 0; i < groups.Count; i++)
        {
            if (groups[i].Name.Length == 0)
            {
                groups[i] = groups[i] with { Name = DefaultName(groups) };
            }
        }

        return groups;
    }

    /// <summary>«Группа N» / «Group N» with the smallest N that no group name uses in either language.</summary>
    private static string DefaultName(List<ProjectGroup> groups)
    {
        var used = new HashSet<int>();
        foreach (var g in groups)
        {
            if (DefaultNameRegex().Match(g.Name) is { Success: true } m
                && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                used.Add(n);
            }
        }

        var next = 1;
        while (used.Contains(next))
        {
            next++;
        }

        return Lang.L($"Группа {next}", $"Group {next}");
    }

    private static string NewId(List<ProjectGroup> groups)
    {
        while (true)
        {
            var id = "g" + Random.Shared.Next().ToString("x8", CultureInfo.InvariantCulture)[^8..];
            if (!groups.Any(g => g.Id == id))
            {
                return id;
            }
        }
    }
}
