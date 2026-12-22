using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Prompts;
using Aiflow.Server.Modes;
using Aiflow.Service.Desktop;
using static Aiflow.Core.Lang;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>The form of the project settings: <c>get_settings</c> and the setters of its fields.</summary>
internal sealed class ProjectSettingsActions(PanelContext context, UpdateActions updates)
{
    private readonly PanelContext _c = context;

    internal static (int, JsonObject) SetDescription(Store store, JsonObject body, string origin)
    {
        var value = OneLine(Value(body), 160);
        var (ru, en) = ActionTexts.Source(origin);
        store.SetConfig("description", value);
        store.Event("config", null, L("описание проекта: " + (value.Length > 0 ? value : "убрано") + $" ({ru})",
            "project description: " + (value.Length > 0 ? value : "removed") + $" ({en})"));
        return Ok(new JsonObject { ["description"] = value });
    }

    internal (int, JsonObject) SetTestCommand(Store store, JsonObject body, string origin)
    {
        var value = OneLine(Value(body), 1000);
        var (ru, en) = ActionTexts.Source(origin);
        store.SetConfig("test_command", value);
        store.Event("config", null, L("команда тестов: " + (value.Length > 0 ? value : "убрана — тесты как обычно") + $" ({ru})",
            "test command: " + (value.Length > 0 ? value : "removed — tests as usual") + $" ({en})"));
        _c.Hurry(store); // the session list of the hook is updated at the next pass
        return Ok(new JsonObject { ["test_command"] = value });
    }

    internal static (int, JsonObject) SetExplorer(Store store, JsonObject body, string origin)
    {
        var value = Value(body);
        if (!Prompts.Explorers.Contains(value))
        {
            return Error(400, L("агент поиска: aiflow или project", "search agent: aiflow or project"));
        }

        var (ru, en) = ActionTexts.Source(origin);
        store.SetConfig("explorer", value);
        store.Event("config", null, L("поиск по коду: " + (value == "project" ? "агент проекта" : "aiflow:explorer") + $" ({ru})",
            "code search: " + (value == "project" ? "the project's agents" : "aiflow:explorer") + $" ({en})"));
        return Ok(new JsonObject { ["explorer"] = value });
    }

    /// <summary>
    /// <c>set_coordinator_model</c>: the model and effort of the "Give a task" chat. From the next click: the open chat is
    /// replaced by a new one.
    /// </summary>
    internal static (int, JsonObject) SetCoordinatorModel(Store store, JsonObject body, string origin)
    {
        var model = Models.CheckModelField("coordinator_model", body["model"]);
        var effort = Models.CheckModelField("coordinator_effort", body["effort"]);
        var (ru, en) = ActionTexts.Source(origin);
        var m = string.IsNullOrEmpty(model) ? "sonnet" : model;
        var e = effort ?? string.Empty;
        store.SetConfig("coordinator_model", m);
        store.SetConfig("coordinator_effort", e);
        var what = m + (e.Length > 0 ? $", effort {e}" : string.Empty);
        store.Event("config", null, L($"модель координатора: {what} ({ru})", $"coordinator model: {what} ({en})"));
        return Ok(new JsonObject { ["coordinator_model"] = m, ["coordinator_effort"] = e });
    }

    internal (int, JsonObject) SetReviewerModel(Store store, JsonObject body, string origin)
    {
        var value = body["value"] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null;
        if (value is null || value.Length > 200 || (value.Length > 0 && !OpencodeModels.ModelRegex().IsMatch(value)))
        {
            return Error(400, L("модель указывается как provider/model, например deepseek/deepseek-chat",
                "give the model as provider/model, e.g. deepseek/deepseek-chat"));
        }

        if (value.Length > 0)
        {
            // a typo in the name costs two failed reviews: checked against the opencode list when there is one
            var note = Models.UnknownModelNote(value, _c.Models(store).Get().Items);
            if (note.Length > 0)
            {
                return Error(400, note);
            }
        }

        var (ru, en) = ActionTexts.Source(origin);
        store.SetConfig("reviewer_model", value);
        store.Event("config", null, L($"модель ревьюера: {(value.Length > 0 ? value : "по умолчанию opencode")} ({ru})",
            $"reviewer model: {(value.Length > 0 ? value : "opencode default")} ({en})"));
        return Ok(new JsonObject { ["reviewer_model"] = value });
    }

    /// <summary><c>get_settings</c>: the settings of the project for the form; the test command only for the local panel.</summary>
    internal (int, JsonObject) GetSettings(Store store, JsonObject body, string origin)
    {
        var (items, error) = _c.Models(store).Get(JsonRead.Truthy(body["refresh"]));
        var cfg = store.Config();
        var output = new JsonObject
        {
            ["reviewer_model"] = JsonRead.Truthy(cfg["reviewer_model"]) ? cfg["reviewer_model"]!.DeepClone() : string.Empty,
            ["explorer"] = Prompts.ExplorerMode(cfg),
            ["coordinator_model"] = JsonRead.Truthy(cfg["coordinator_model"]) ? cfg["coordinator_model"]!.DeepClone() : "sonnet",
            ["coordinator_effort"] = JsonRead.Truthy(cfg["coordinator_effort"]) ? cfg["coordinator_effort"]!.DeepClone() : string.Empty,
            ["description"] = JsonRead.Truthy(cfg["description"]) ? cfg["description"]!.DeepClone() : string.Empty,
        };
        if (origin == LocalActions.Panel)
        {
            output["test_command"] = Prompts.TestCommand(cfg);
            output["node"] = _c.Seams.NodeView();
            MachineSettingsActions.MachineSettings(output);
        }

        output["models"] = new JsonArray([.. items.Select(x => (JsonNode?)x)]);
        output["models_error"] = error;
        output["version"] = updates.Version(origin);
        return (200, output);
    }
}
