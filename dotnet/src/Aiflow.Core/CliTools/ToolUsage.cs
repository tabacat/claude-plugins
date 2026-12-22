using System.Text.Json.Nodes;

namespace Aiflow.Core.CliTools;

/// <summary>One role that chose a CLI: in a project (its name) or in the defaults for all projects (null).</summary>
public sealed record ToolUse(string? Project, string Role, string Tool);

/// <summary>
/// Which CLI each role runs, read from the effective <c>*_tool</c> keys of a config (<c>planner_tool.complex</c>,
/// <c>reviewer_tool</c>, …): the basis of <c>used_by</c> of the «Tools» card and of the refusal to disable a CLI.
/// </summary>
public static class ToolUsage
{
    /// <summary>The tool options of the settings window and their role (<c>worker_tool.simple</c> → <c>worker</c>).</summary>
    public static readonly IReadOnlyList<(string Key, string Role)> ToolKeys =
    [
        .. ProjectOptions.All.Where(o => o.Kind == OptionKind.Tool)
            .Select(o => (o.Key, o.Key[..o.Key.IndexOf("_tool", StringComparison.Ordinal)])),
    ];

    /// <summary>The CLI of each role key of <paramref name="cfg"/> (an effective config: built-in values under it).</summary>
    public static IEnumerable<(string Role, string Tool)> Of(JsonObject cfg)
    {
        foreach (var (key, role) in ToolKeys)
        {
            if (JsonRead.AsString(ProjectOptions.Get(cfg, key)) is { Length: > 0 } tool)
            {
                yield return (role, tool.Trim());
            }
        }
    }

    /// <summary>Every role of the given configs that chose a CLI, once per project and role and CLI.</summary>
    public static List<ToolUse> Scan(IEnumerable<(string? Project, JsonObject Config)> configs) =>
    [
        .. configs.SelectMany(c => Of(c.Config).Select(x => new ToolUse(c.Project, x.Role, x.Tool))).Distinct(),
    ];

    /// <summary>
    /// The refusal to disable <paramref name="name"/>: «… нельзя отключить: его выбрали — shop: ревьюер; умолчания: ревьюер».
    /// </summary>
    public static string Refusal(string name, IReadOnlyCollection<ToolUse> uses)
    {
        var parts = uses.GroupBy(u => u.Project).OrderBy(g => g.Key is null ? 1 : 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key ?? Lang.L("умолчания", "defaults")) + ": "
                + string.Join(", ", g.Select(u => u.Role).Distinct().Select(CliCatalog.RoleName)));
        var list = string.Join("; ", parts);
        return Lang.L($"{name} нельзя отключить: его выбрали — {list}", $"{name} cannot be disabled: it is chosen by — {list}");
    }

    /// <summary>The <c>used_by</c> list of a row of <c>get_tools</c>: <c>[{project | null, role}]</c>.</summary>
    public static JsonArray Json(IEnumerable<ToolUse> uses) =>
        new([.. uses.Select(u => (u.Project, u.Role)).Distinct()
            .Select(u => (JsonNode?)new JsonObject { ["project"] = u.Project, ["role"] = u.Role })]);
}
