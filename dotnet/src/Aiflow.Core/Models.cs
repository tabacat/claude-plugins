using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>Which model, effort and context window a session gets.</summary>
public static partial class Models
{
    /// <summary>The effort levels a setting may have.</summary>
    public static readonly IReadOnlyList<string> Efforts = ["low", "medium", "high", "xhigh", "max"];

    /// <summary>The model settings a task may have.</summary>
    public static readonly IReadOnlyList<string> ModelFields =
    [
        "planner_model", "planner_effort", "planner_context", "designer_model", "designer_effort", "designer_context",
        "worker_model", "worker_effort", "worker_context",
    ];

    private const long MinContext = 100_000;
    private const long MaxContext = 1_000_000;

    /// <summary>
    /// A model or effort setting is a dictionary <c>{"simple": …, "complex": …}</c> or one value for every task. Empty
    /// is null.
    /// </summary>
    public static JsonNode? ByComplexity(JsonNode? value, string cx)
    {
        if (value is JsonObject o)
        {
            return JsonRead.Or(JsonRead.Or(o[cx], o["simple"]), null);
        }

        return JsonRead.Or(value, null);
    }

    /// <summary>
    /// Checks a model setting of a task. Empty and "default" mean "as the project settings say" (null). A context
    /// window is a number of tokens, also with <c>k</c> or <c>m</c> (<c>200k</c>, <c>1M</c>), within 100 000..
    /// 1 000 000; it is returned as digits. Throws <see cref="AiflowError"/> for an unknown effort, a size that is not
    /// in that form or range, or a string that is not a model name.
    /// </summary>
    public static string? CheckModelField(string field, JsonNode? value)
    {
        var isContext = field.EndsWith("_context", StringComparison.Ordinal);
        // a context size of 0, false or [] is a wrong value, not "as the project settings say"
        var given = isContext && value is not null ? value : JsonRead.Or(value, JsonValue.Create(string.Empty));
        var v = JsonRead.Str(given).Trim();
        if (v.Length == 0 || v.ToLowerInvariant() is "default" or "по умолчанию" or "none")
        {
            return null;
        }

        if (field.EndsWith("_effort", StringComparison.Ordinal))
        {
            if (!Efforts.Contains(v.ToLowerInvariant()))
            {
                var all = string.Join(", ", Efforts);
                throw new AiflowError(Lang.L($"{field}: effort должен быть одним из {all}", $"{field}: effort must be one of {all}"));
            }

            return v.ToLowerInvariant();
        }

        if (isContext)
        {
            return ContextSize(v) ?? throw new AiflowError(Lang.L(
                $"{field}: размер окна контекста — число токенов от 100000 до 1000000, можно с k или m (200k, 1M), а не {TextTools.Quoted(v)}",
                $"{field}: the context window size is a number of tokens from 100000 to 1000000, also with k or m (200k, 1M), not {TextTools.Quoted(v)}"));
        }

        if (!ModelName().IsMatch(v))
        {
            var r = TextTools.Quoted(v);
            throw new AiflowError(Lang.L(
                $"{field}: {r} не похоже на имя модели (fable, opus, sonnet, haiku или полный id)",
                $"{field}: {r} does not look like a model name (fable, opus, sonnet, haiku or a full id)"));
        }

        return v;
    }

    /// <summary><see cref="CheckModelField(string, JsonNode?)"/> for a string.</summary>
    public static string? CheckModelField(string field, string? value) =>
        CheckModelField(field, value is null ? null : JsonValue.Create(value));

    // the number of tokens as digits, null when the text is not a size within the limits
    private static string? ContextSize(string v)
    {
        var m = ContextText().Match(v);
        if (!m.Success || !long.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var n) || n > MaxContext)
        {
            return null;
        }

        n *= m.Groups[2].Value.ToLowerInvariant() switch { "k" => 1_000, "m" => 1_000_000, _ => 1 };
        return n is >= MinContext and <= MaxContext ? n.ToString(CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// The planner's model and effort: the task's, then the project's. The complexity is not known before the planner's
    /// first turn, so that turn gets the <c>complex</c> value; a later turn of a task the planner assessed as trivial
    /// or simple gets the <c>simple</c> value. <paramref name="kindDefault"/> are the settings of a question or a
    /// discussion (<c>ask_*</c>, <c>discuss_*</c>).
    /// </summary>
    public static (JsonNode? Model, JsonNode? Effort) PlannerChoice(JsonObject cfg, JsonObject t,
        (JsonNode? Model, JsonNode? Effort)? kindDefault = null)
    {
        var cx = PlannerLevel(t);
        var (model, effort) = kindDefault ?? (ByComplexity(cfg["planner_model"], cx),
            ByComplexity(cfg["planner_effort"], cx));
        return (JsonRead.Or(t["planner_model"], model), JsonRead.Or(t["planner_effort"], effort));
    }

    /// <summary>
    /// The planner setting level of a task: <c>simple</c> once the planner assessed it as trivial or simple,
    /// else <c>complex</c> (not assessed yet, or complex).
    /// </summary>
    public static string PlannerLevel(JsonObject t) =>
        JsonRead.Str(JsonRead.Or(t["complexity"], JsonValue.Create(string.Empty))) is "trivial" or "simple" ? "simple" : "complex";

    /// <summary>The designer's model and effort: the task's, then the project's; the complexity does not matter.</summary>
    public static (JsonNode? Model, JsonNode? Effort) DesignerChoice(JsonObject cfg, JsonObject t) =>
        (JsonRead.Or(t["designer_model"], JsonRead.Or(cfg["designer_model"], null)),
            JsonRead.Or(t["designer_effort"], JsonRead.Or(cfg["designer_effort"], null)));

    /// <summary>The worker's model and effort: the task's, then the Opus effort, then by complexity.</summary>
    public static (JsonNode? Model, JsonNode? Effort) WorkerChoice(JsonObject cfg, JsonObject t)
    {
        var cx = JsonRead.Str(JsonRead.Or(t["complexity"], JsonValue.Create("simple")));
        var model = JsonRead.Or(t["worker_model"], ByComplexity(cfg["worker_model"], cx));
        var effort = t["worker_effort"];
        var tool = JsonRead.Str(JsonRead.Or(ByComplexity(cfg["worker_tool"], cx), JsonValue.Create(CliTools.CliCatalog.Claude)));
        if (!JsonRead.Truthy(effort) && tool == CliTools.CliCatalog.Claude && JsonRead.Str(JsonRead.Or(model, JsonValue.Create(string.Empty))).ToLowerInvariant().Contains("opus", StringComparison.Ordinal))
        {
            effort = JsonRead.Or(cfg["worker_opus_effort"], null);
        }

        return (model, JsonRead.Or(effort, ByComplexity(cfg["worker_effort"], cx)));
    }

    /// <summary>
    /// The CLI a new session of the role runs on: the worker by complexity (<c>worker_tool</c>), the designer by
    /// <c>designer_tool</c>, a goal, a question and a discussion by their own row (<c>goal_tool</c>, <c>ask_tool</c>,
    /// <c>discuss_tool</c>), the planner by its level (<c>planner_tool</c>); absent: Claude Code.
    /// </summary>
    public static string ToolChoice(JsonObject cfg, JsonObject t, string role)
    {
        var value = (role, JsonRead.AsString(t["kind"])) switch
        {
            ("worker", _) => ByComplexity(cfg["worker_tool"], JsonRead.Str(JsonRead.Or(t["complexity"], JsonValue.Create("simple")))),
            ("designer", _) => cfg["designer_tool"],
            (_, "goal") => cfg["goal_tool"],
            (_, "ask") => cfg["ask_tool"],
            (_, "discuss") => cfg["discuss_tool"],
            _ => ByComplexity(cfg["planner_tool"], PlannerLevel(t)),
        };
        return JsonRead.AsString(value) is { Length: > 0 } tool ? tool : CliTools.CliCatalog.Claude;
    }

    /// <summary>
    /// The context window of the role's session in tokens (<c>planner_context</c>, <c>designer_context</c>,
    /// <c>worker_context</c>): the task's, then the project's, within 100 000..1 000 000; 0 is "do not set".
    /// </summary>
    public static long ContextChoice(JsonObject cfg, JsonObject t, string role)
    {
        var project = role is "planner" or "designer"
            ? cfg[$"{role}_context"]
            : ByComplexity(cfg["worker_context"], JsonRead.Str(JsonRead.Or(t["complexity"], JsonValue.Create("simple"))));
        var value = JsonRead.Or(t[$"{role}_context"], project);
        var n = JsonRead.Int(JsonRead.Or(value, JsonValue.Create(0)));
        if (n is not { } size)
        {
            return 0;
        }

        return size > 0 ? Math.Max(MinContext, Math.Min(size, MaxContext)) : 0;
    }

    /// <summary>
    /// The explanation when the reviewer model is not in the <c>opencode models</c> list; most often a typo, so the two
    /// nearest names are offered. Empty when the model is known or the list is empty.
    /// </summary>
    public static string UnknownModelNote(string? model, IReadOnlyCollection<string>? known)
    {
        if (string.IsNullOrEmpty(model) || known is null || known.Count == 0 || known.Contains(model))
        {
            return string.Empty;
        }

        var near = TextTools.CloseMatches(model, known, n: 2, cutoff: 0.6);
        return Lang.L(
            $"модели «{model}» нет в списке opencode models"
            + (near.Count > 0 ? $" — возможно, вы имели в виду {string.Join(" или ", near)}" : string.Empty)
            + ". Поправьте модель ревьюера в панели («Настройки») или reviewer_model в .aiflow/config.json",
            $"model \"{model}\" is not in the opencode models list"
            + (near.Count > 0 ? $" — did you mean {string.Join(" or ", near)}?" : string.Empty)
            + " Fix the reviewer model in the panel (Settings) or reviewer_model in .aiflow/config.json");
    }

    /// <summary>
    /// A model of Claude Code: an alias (<c>fable</c>, <c>opus</c>, <c>sonnet</c>, <c>haiku</c>, …, also with
    /// <c>[1m]</c>) or a <c>claude-…</c> id. Another CLI does not know it: a role row whose tool changed keeps the model
    /// of Claude Code until the person picks another, and the session then runs on the default model of its CLI.
    /// </summary>
    public static bool IsClaudeModel(string? model) => model is { Length: > 0 } m && ClaudeModel().IsMatch(m);

    [GeneratedRegex(@"^(?:claude-.+|fable|mythos|opus|opusplan|sonnet|haiku|best|default)(?:\[1m\])?$", RegexOptions.IgnoreCase)]
    private static partial Regex ClaudeModel();

    [GeneratedRegex(@"^([0-9]+)([kKmM]?)$")]
    private static partial Regex ContextText();

    /// <summary>An alias (fable, opus, sonnet, haiku) or a full id.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-\[\]]{0,63}$")]
    private static partial Regex ModelName();
}
