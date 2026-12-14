using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>A new task from its raw description (<c>normalize_task</c> of <c>aiflow_store.py</c>).</summary>
public static class TaskIntake
{
    /// <summary>
    /// <c>normalize_task</c>: checks the raw task and builds <c>task.json</c> with the keys in Python's order. Throws
    /// <see cref="AiflowError"/> with Python's text for a bad id, kind, complexity, empty text, model setting, items or
    /// goal rounds.
    /// </summary>
    public static JsonObject NormalizeTask(JsonObject raw, TimeProvider? clock = null)
    {
        var tid = Py.Str(raw.TryGetPropertyValue("id", out var id) ? id : JsonValue.Create(string.Empty)).Trim().ToLowerInvariant();
        if (!TaskStates.TaskIdRegex().IsMatch(tid))
        {
            var r = Py.Repr(tid);
            throw new AiflowError(Lang.L($"некорректный id задачи: {r} (латиница, цифры, дефисы)",
                $"invalid task id: {r} (Latin letters, digits, hyphens)"));
        }

        var kindNode = Py.Or(raw["kind"], JsonValue.Create("task"));
        var kind = Py.AsString(kindNode);
        if (kind is null || !TaskStates.Kinds.Contains(kind))
        {
            var all = string.Join(", ", TaskStates.Kinds);
            throw new AiflowError(Lang.L($"{tid}: kind должен быть одним из {all}", $"{tid}: kind must be one of {all}"));
        }

        var cx = Py.Or(raw["complexity"], null);
        if (cx is not null && (Py.AsString(cx) is not { } cxText || !TaskStates.Complexities.Contains(cxText)))
        {
            var all = string.Join(", ", TaskStates.Complexities);
            throw new AiflowError(Lang.L($"{tid}: complexity должен быть одним из {all}",
                $"{tid}: complexity must be one of {all}"));
        }

        var text = Py.Str(Py.Or(raw["text"], JsonValue.Create(string.Empty))).Trim();
        if (text.Length == 0)
        {
            throw new AiflowError(Lang.L($"{tid}: пустой text", $"{tid}: text is empty"));
        }

        var models = new List<(string Field, string? Value)>();
        try
        {
            foreach (var field in Models.ModelFields)
            {
                models.Add((field, Models.CheckModelField(field, raw[field])));
            }
        }
        catch (AiflowError e)
        {
            throw new AiflowError($"{tid}: {e.Message}");
        }

        var itemCount = Py.Int(Py.Or(raw["items"], JsonValue.Create(1)))
            ?? throw new AiflowError(Lang.L($"{tid}: items должен быть числом пунктов задачи",
                $"{tid}: items must be the number of items in the task"));

        long? goalRounds = null;
        if (kind == "goal" && raw["goal_rounds"] is { } rounds && !(Py.AsString(rounds) is ""))
        {
            goalRounds = Math.Max(1, Py.Int(rounds)
                ?? throw new AiflowError(Lang.L($"{tid}: goal_rounds должен быть числом кругов",
                    $"{tid}: goal_rounds must be a number of rounds")));
        }

        var now = Time.Iso(clock);
        var task = new JsonObject
        {
            ["id"] = tid,
            ["title"] = Py.Str(Py.Or(raw["title"], JsonValue.Create(tid))).Trim(),
            ["text"] = text,
            ["complexity"] = cx?.DeepClone(),
            ["kind"] = kind,
            ["items"] = Math.Max(1, itemCount),
        };
        if (IsTrue(raw["base_fix"]) && kind == "task")
        {
            task["base_fix"] = true;
        }

        if (kind == "session")
        {
            task["direct"] = true;
            task["interactive"] = true;
        }
        else if (IsTrue(raw["interactive"]) && kind == "task")
        {
            task["interactive"] = true;
        }

        if (goalRounds is { } g)
        {
            task["goal_max_rounds"] = g;
        }

        task["depends_on"] = DependsOn(raw["depends_on"]);
        task["ui"] = Py.Or(raw["ui"], null)?.DeepClone();
        foreach (var (field, value) in models)
        {
            task[field] = value;
        }

        task["allowed_protected_paths"] = new JsonArray();
        task["state"] = "new";
        task["pr"] = null;
        task["sessions"] = new JsonObject { ["planner"] = new JsonArray(), ["worker"] = new JsonArray() };
        task["usage"] = new JsonObject();
        task["created_at"] = now;
        task["state_at"] = now;
        task["history"] = new JsonArray(new JsonObject { ["at"] = now, ["event"] = "created", ["by"] = "intake" });
        return task;
    }

    // `x is True` of Python: only the JSON true
    private static bool IsTrue(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.True;

    // [str(d) for d in raw.get("depends_on") or []]: a string gives its characters, an object its keys
    private static JsonArray DependsOn(JsonNode? value)
    {
        var output = new JsonArray();
        switch (Py.Or(value, null))
        {
            case JsonArray a:
                foreach (var d in a)
                {
                    output.Add(Py.Str(d));
                }

                break;
            case JsonObject o:
                foreach (var (key, _) in o)
                {
                    output.Add(key);
                }

                break;
            case JsonValue v when Py.AsString(v) is { } s:
                foreach (var rune in s.EnumerateRunes())
                {
                    output.Add(rune.ToString());
                }

                break;
            case JsonValue v:
                throw new AiflowError($"depends_on: {Py.Str(v)}");
        }

        return output;
    }
}
