using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The stage "interface design" (state <c>designing</c>) before the planner: whether the project has it
/// (<c>ui_preview</c> of <c>.aiflow/config.json</c>), whether a task still has it ahead, and what may be asked for.
/// </summary>
public static class DesignStage
{
    /// <summary>The state of the task while the designer works.</summary>
    public const string State = "designing";

    /// <summary>The session role.</summary>
    public const string Role = "designer";

    /// <summary>The only process name of <c>aiflow serve</c> during the stage.</summary>
    public const string PreviewName = "preview";

    /// <summary>The command of the UI preview; empty when the project has none.</summary>
    public static string Command(JsonObject cfg) => Field(cfg, "command");

    /// <summary>The folder of the command, relative to the repository; empty is its root.</summary>
    public static string Dir(JsonObject cfg) => Field(cfg, "dir");

    /// <summary>The project's note for the designer.</summary>
    public static string Notes(JsonObject cfg) => Field(cfg, "notes");

    /// <summary>The project has the stage: its preview command is set.</summary>
    public static bool Available(JsonObject cfg) => Command(cfg).Length > 0;

    /// <summary>
    /// The task still has the stage ahead or is in it: the user asked for it and the designer has not finished. Only an
    /// ordinary task outside a goal has it.
    /// </summary>
    public static bool Pending(JsonObject t) =>
        JsonRead.Truthy(t["design"]) && !JsonRead.Truthy(t["design_done_at"]) && Fits(t);

    /// <summary>The designer finished: the branch has design commits.</summary>
    public static bool Done(JsonObject t) => JsonRead.Truthy(t["design_done_at"]);

    /// <summary>
    /// The roles in the order in which their last session is the current one of the task: in the stage (also when it
    /// stopped there for a human) the designer's, else the worker's, the planner's, the designer's.
    /// </summary>
    public static IReadOnlyList<string> CurrentRoles(JsonObject t) =>
        InStage(t) ? [Role, "worker", "planner"] : ["worker", "planner", Role];

    /// <summary>Why the project has no stage, for a refusal.</summary>
    public static string NoPreviewText() => Lang.L(
        "у проекта не задан предпросмотр интерфейса (ui_preview.command в .aiflow/config.json, «Настройки → Сессии задач»): этапа «дизайн интерфейса» нет",
        "the project has no UI preview (ui_preview.command in .aiflow/config.json, Settings → Task sessions): there is no stage \"interface design\"");

    /// <summary>
    /// Why a planner's report <c>design</c> is refused for this task now, or null when it is accepted: while the planner
    /// plans, discusses or answered, and in the plan review before the approval.
    /// </summary>
    public static string? Refusal(JsonObject cfg, JsonObject t)
    {
        if (!Available(cfg))
        {
            return NoPreviewText();
        }

        if (JsonRead.Truthy(t["goal"]) || JsonRead.AsString(t["kind"]) == "goal")
        {
            return Lang.L("у задач цели нет этапа «дизайн интерфейса»: решать там некому",
                "tasks of a goal have no stage \"interface design\": nobody is there to decide");
        }

        var state = JsonRead.Str(t["state"]);
        var approval = TaskApproval.Of(t);
        if (approval.Plan || approval.PlanHeldSince is not null || state == "approved")
        {
            return Lang.L("план уже одобрен: дизайн меняют правкой к задаче (aiflow amend)",
                "the plan is already approved: change the design with an amendment (aiflow amend)");
        }

        if (state == "plan_check")
        {
            return Lang.L("план сейчас проверяет другая модель: дождитесь конца проверки и отправьте отчёт снова",
                "another model checks the plan now: wait for the end of the check and send the report again");
        }

        if (state == "planning" && JsonRead.AsString(t["route"]) == "self")
        {
            return Lang.L("планировщик уже делает задачу сам: этап «дизайн интерфейса» идёт до работы над кодом",
                "the planner already does the task itself: the stage \"interface design\" comes before the work on the code");
        }

        return state is "planning" or "discussing" or "answered" or "plan_review"
            ? null
            : Lang.L($"задача в стадии «{Label(state)}»: в дизайн её отправляет только планировщик до одобрения плана",
                $"the task is at the stage \"{Label(state)}\": only the planner sends it to the design, before the plan is approved");
    }

    /// <summary>A folder inside the repository: a relative path without <c>..</c>; empty is the root.</summary>
    public static bool IsInnerDir(string dir)
    {
        // a drive or a leading separator of either system: the setting may come from another machine
        if (dir.StartsWith('/') || dir.StartsWith('\\') || dir.StartsWith('~') || dir.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        return !dir.Split('/', '\\').Contains("..", StringComparer.Ordinal);
    }

    private static bool InStage(JsonObject t)
    {
        var state = JsonRead.AsString(t["state"]);
        return state == State || (state == "needs_human" && (t["history"] as JsonArray ?? []).OfType<JsonObject>()
            .LastOrDefault(h => JsonRead.AsString(h["to"]) == "needs_human") is { } h && JsonRead.AsString(h["from"]) == State);
    }

    private static bool Fits(JsonObject t) =>
        JsonRead.AsString(t["kind"]) is null or "task" && !JsonRead.Truthy(t["goal"]);

    private static string Label(string state) => TaskStates.StageLabel.TryGetValue(state, out var label) ? label : state;

    private static string Field(JsonObject cfg, string key) =>
        (JsonRead.AsString((cfg["ui_preview"] as JsonObject)?[key]) ?? string.Empty).Trim();
}
