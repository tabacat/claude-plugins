using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>What the goal session decided about one stopped task: <see cref="GoalActions.Kinds"/>.</summary>
public sealed record GoalAction(string Task, string Action, string Note, IReadOnlyList<string> Paths);

/// <summary>The file of the report <c>resolve</c>: the decisions of a goal session about the stopped tasks of its goal.</summary>
public static class GoalActions
{
    /// <summary>
    /// <c>retry</c>: the task goes on, its session gets the note; <c>allow_paths</c>: it goes on with these protected
    /// paths; <c>leave</c>: the task waits for the user.
    /// </summary>
    public static readonly IReadOnlyList<string> Kinds = ["retry", "allow_paths", "leave"];

    /// <summary>
    /// The JSON list <c>[{"task", "action", "note", "paths"}]</c>. Anything else is an <see cref="AiflowError"/> that says
    /// what to correct: the command shows it to the session. The rights are checked by the queue.
    /// </summary>
    public static List<GoalAction> Parse(string text)
    {
        JsonNode? node;
        try
        {
            node = AiflowJson.Parse(text.Trim().TrimStart('\uFEFF'));
        }
        catch (JsonException)
        {
            throw Bad("это не JSON", "it is not JSON");
        }

        if (node is not JsonArray { Count: > 0 } list)
        {
            throw Bad("нужен непустой список", "a list with at least one object is needed");
        }

        var output = new List<GoalAction>();
        foreach (var item in list)
        {
            if (item is not JsonObject o || JsonRead.AsString(o["task"]) is not { Length: > 0 } task)
            {
                throw Bad("в каждом объекте нужен \"task\" — id задачи", "each object needs \"task\", the id of a task");
            }

            if (output.Any(a => a.Task == task))
            {
                throw Bad($"задача {task} названа дважды", $"task {task} is there twice");
            }

            var action = JsonRead.AsString(o["action"]) ?? string.Empty;
            if (!Kinds.Contains(action))
            {
                var kinds = string.Join(", ", Kinds);
                throw Bad($"{task}: \"action\" — одно из: {kinds}", $"{task}: \"action\" is one of: {kinds}");
            }

            if (o["note"] is not null && JsonRead.AsString(o["note"]) is null)
            {
                throw Bad($"{task}: \"note\" — строка", $"{task}: \"note\" is a string");
            }

            List<string> paths = [];
            if (action == "allow_paths")
            {
                if (o["paths"] is not JsonArray raw || raw.Any(p => JsonRead.AsString(p) is null))
                {
                    throw Bad($"{task}: для allow_paths нужен \"paths\" — список glob", $"{task}: allow_paths needs \"paths\", a list of globs");
                }

                paths = ProtectedPaths.CleanPaths(raw.Select(JsonRead.Str));
            }

            output.Add(new GoalAction(task, action, (JsonRead.AsString(o["note"]) ?? string.Empty).Trim(), paths));
        }

        return output;
    }

    private static AiflowError Bad(string ru, string en) =>
        new(Lang.L($"файл решений не принят: {ru}", $"the file with the decisions is refused: {en}"));
}
