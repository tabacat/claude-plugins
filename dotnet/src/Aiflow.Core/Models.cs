using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>Which model and effort a session gets (<c>by_complexity</c>, <c>check_model_field</c>, <c>*_choice</c> of <c>aiflow_core.py</c>).</summary>
public static partial class Models
{
    /// <summary><c>EFFORTS</c>.</summary>
    public static readonly IReadOnlyList<string> Efforts = ["low", "medium", "high", "xhigh", "max"];

    /// <summary><c>MODEL_FIELDS</c>: the model settings a task may have.</summary>
    public static readonly IReadOnlyList<string> ModelFields = ["planner_model", "planner_effort", "worker_model", "worker_effort"];

    /// <summary>
    /// <c>by_complexity</c>: a model or effort setting is a dictionary <c>{"simple": …, "complex": …}</c> or one value for
    /// every task. Empty is null.
    /// </summary>
    public static JsonNode? ByComplexity(JsonNode? value, string cx)
    {
        if (value is JsonObject o)
        {
            return Py.Or(Py.Or(o[cx], o["simple"]), null);
        }

        return Py.Or(value, null);
    }

    /// <summary>
    /// <c>check_model_field</c>: checks a model setting of a task. Empty and "default" mean "as the project settings
    /// say" (null). Throws <see cref="AiflowError"/> for an unknown effort or a string that is not a model name.
    /// </summary>
    public static string? CheckModelField(string field, JsonNode? value)
    {
        var v = Py.Str(Py.Or(value, JsonValue.Create(string.Empty))).Trim();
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

        if (!ModelName().IsMatch(v))
        {
            var r = Py.Repr(v);
            throw new AiflowError(Lang.L(
                $"{field}: {r} не похоже на имя модели (fable, opus, sonnet, haiku или полный id)",
                $"{field}: {r} does not look like a model name (fable, opus, sonnet, haiku or a full id)"));
        }

        return v;
    }

    /// <summary><see cref="CheckModelField(string, JsonNode?)"/> for a string.</summary>
    public static string? CheckModelField(string field, string? value) =>
        CheckModelField(field, value is null ? null : JsonValue.Create(value));

    /// <summary>
    /// <c>planner_choice</c>: the planner's model and effort: the task's, then the project's. The complexity is not
    /// known before the planner's first turn, so that turn gets the <c>complex</c> value; a later turn of a task the
    /// planner assessed as trivial or simple gets the <c>simple</c> value. <paramref name="kindDefault"/> are the
    /// settings of a question or a discussion (<c>ask_*</c>, <c>discuss_*</c>).
    /// </summary>
    public static (JsonNode? Model, JsonNode? Effort) PlannerChoice(JsonObject cfg, JsonObject t,
        (JsonNode? Model, JsonNode? Effort)? kindDefault = null)
    {
        var cx = PlannerLevel(t);
        var (model, effort) = kindDefault ?? (ByComplexity(cfg["planner_model"], cx),
            ByComplexity(cfg["planner_effort"], cx));
        return (Py.Or(t["planner_model"], model), Py.Or(t["planner_effort"], effort));
    }

    /// <summary>
    /// The planner setting level of a task: <c>simple</c> once the planner assessed it as trivial or simple,
    /// else <c>complex</c> (not assessed yet, or complex).
    /// </summary>
    public static string PlannerLevel(JsonObject t) =>
        Py.Str(Py.Or(t["complexity"], JsonValue.Create(string.Empty))) is "trivial" or "simple" ? "simple" : "complex";

    /// <summary><c>worker_choice</c>: the worker's model and effort: the task's, then the Opus effort, then by complexity.</summary>
    public static (JsonNode? Model, JsonNode? Effort) WorkerChoice(JsonObject cfg, JsonObject t)
    {
        var cx = Py.Str(Py.Or(t["complexity"], JsonValue.Create("simple")));
        var model = Py.Or(t["worker_model"], ByComplexity(cfg["worker_model"], cx));
        var effort = t["worker_effort"];
        var tool = Py.Str(Py.Or(ByComplexity(cfg["worker_tool"], cx), JsonValue.Create(CliTools.CliCatalog.Claude)));
        if (!Py.Truthy(effort) && tool == CliTools.CliCatalog.Claude && Py.Str(Py.Or(model, JsonValue.Create(string.Empty))).ToLowerInvariant().Contains("opus", StringComparison.Ordinal))
        {
            effort = Py.Or(cfg["worker_opus_effort"], null);
        }

        return (model, Py.Or(effort, ByComplexity(cfg["worker_effort"], cx)));
    }

    /// <summary>
    /// The CLI a new session of the role runs on: the worker by complexity (<c>worker_tool</c>), a goal, a question and
    /// a discussion by their own row (<c>goal_tool</c>, <c>ask_tool</c>, <c>discuss_tool</c>), the planner by its level
    /// (<c>planner_tool</c>); absent: Claude Code.
    /// </summary>
    public static string ToolChoice(JsonObject cfg, JsonObject t, string role)
    {
        var value = role == "worker"
            ? ByComplexity(cfg["worker_tool"], Py.Str(Py.Or(t["complexity"], JsonValue.Create("simple"))))
            : Py.AsString(t["kind"]) switch
            {
                "goal" => cfg["goal_tool"],
                "ask" => cfg["ask_tool"],
                "discuss" => cfg["discuss_tool"],
                _ => ByComplexity(cfg["planner_tool"], PlannerLevel(t)),
            };
        return Py.AsString(value) is { Length: > 0 } tool ? tool : CliTools.CliCatalog.Claude;
    }

    /// <summary>
    /// <c>context_choice</c>: the context window of the role's session in tokens (<c>planner_context</c>,
    /// <c>worker_context</c>), within 100 000..1 000 000; 0 is "do not set".
    /// </summary>
    public static long ContextChoice(JsonObject cfg, JsonObject t, string role)
    {
        var value = role == "planner"
            ? cfg["planner_context"]
            : ByComplexity(cfg["worker_context"], Py.Str(Py.Or(t["complexity"], JsonValue.Create("simple"))));
        var n = Py.Int(Py.Or(value, JsonValue.Create(0)));
        if (n is not { } size)
        {
            return 0;
        }

        return size > 0 ? Math.Max(100000, Math.Min(size, 1000000)) : 0;
    }

    /// <summary>
    /// <c>unknown_model_note</c>: the explanation when the reviewer model is not in the <c>opencode models</c> list;
    /// most often a typo, so the two nearest names are offered. Empty when the model is known or the list is empty.
    /// </summary>
    public static string UnknownModelNote(string? model, IReadOnlyCollection<string>? known)
    {
        if (string.IsNullOrEmpty(model) || known is null || known.Count == 0 || known.Contains(model))
        {
            return string.Empty;
        }

        var near = Py.CloseMatches(model, known, n: 2, cutoff: 0.6);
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

    /// <summary><c>MODEL_NAME_RE</c>: an alias (fable, opus, sonnet, haiku) or a full id.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-\[\]]{0,63}$")]
    private static partial Regex ModelName();
}
