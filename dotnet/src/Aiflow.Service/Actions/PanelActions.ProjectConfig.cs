using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Service.Desktop;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Actions;

/// <summary>The project settings window: every option of <c>.aiflow/config.json</c> (<see cref="ProjectOptions"/>).</summary>
public sealed partial class PanelActions
{
    /// <summary>
    /// <c>get_project_config</c> <c>{refresh}</c> → <c>{file, sections, options: [{key, value, default, is_set}],
    /// models: {opencode, opencode_error}}</c>. The aiflow server does not get the commands that run on this machine.
    /// </summary>
    private (int, JsonObject) GetProjectConfig(Store store, JsonObject body, string origin)
    {
        var (items, error) = _c.Models(store).Get(Py.Truthy(Payload(body)["refresh"]));
        var output = ProjectOptions.Snapshot(store.Config(), store.UserConfig() ?? [], origin == LocalActions.Panel);
        output["models"] = new JsonObject
        {
            ["opencode"] = new JsonArray([.. items.Select(x => (JsonNode?)x)]),
            ["opencode_error"] = error,
        };
        return (200, output);
    }

    /// <summary>
    /// <c>set_project_config</c> <c>{set: {key: value}, reset: [key]}</c>: checks every value first and writes the file
    /// once, only the given keys; a reset key is removed from the file. A bad value refuses the whole call with 400 and
    /// <c>fields: {key: text}</c>, nothing written. → the answer of <c>get_project_config</c>.
    /// </summary>
    private (int, JsonObject) SetProjectConfig(Store store, JsonObject body, string origin)
    {
        var local = origin == LocalActions.Panel;
        var payload = Payload(body);
        var set = payload["set"] as JsonObject ?? [];
        var reset = (payload["reset"] as JsonArray ?? []).Select(Py.AsString).ToList();
        var fields = new JsonObject();
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);

        bool Known(string key, out ProjectOption option)
        {
            if (!ProjectOptions.TryGet(key, out option))
            {
                fields[key] = L("неизвестная опция", "unknown option");
                return false;
            }

            if (option.LocalOnly && !local)
            {
                fields[key] = L("меняется только в локальной панели", "changed only in the local panel");
                return false;
            }

            return true;
        }

        foreach (var (key, value) in set)
        {
            if (!Known(key, out var option))
            {
                continue;
            }

            var error = ProjectOptions.Check(option, value, out var normalized);
            if (error is null && key == "reviewer_model")
            {
                error = ReviewerModelError(store, Py.Str(normalized));
            }

            if (error is not null)
            {
                fields[key] = error;
                continue;
            }

            values[key] = normalized;
        }

        var resetKeys = new List<string>();
        foreach (var key in reset)
        {
            if (key is null)
            {
                continue;
            }

            if (Known(key, out _))
            {
                resetKeys.Add(key);
            }
        }

        if (fields.Count > 0)
        {
            var (status, output) = Error(400, L("не сохранено: проверьте отмеченные опции", "not saved: check the marked options"));
            output["fields"] = fields;
            return (status, output);
        }

        if (values.Count + resetKeys.Count > 0)
        {
            try
            {
                store.UpdateConfig(values, resetKeys);
            }
            catch (AiflowError e)
            {
                return Error(400, e.Message);
            }

            var keys = string.Join(", ", values.Keys.Concat(resetKeys.Select(k => k + " ↺")));
            var (ru, en) = ActionTexts.Source(origin);
            store.Event("config", null, L($"настройки проекта: {keys} ({ru})", $"project settings: {keys} ({en})"));
            _c.Hurry(store); // the hook reads test_command and the queue its settings at the next pass
        }

        return GetProjectConfig(store, new JsonObject(), origin);
    }

    /// <summary>
    /// The fields of the window's call. They come in <c>value</c>: the aiflow server passes to the node only
    /// action, project, id, value and later. A call with the fields at the top level is read as well.
    /// </summary>
    private static JsonObject Payload(JsonObject body) => body["value"] as JsonObject ?? body;

    /// <summary>The checks of <c>set_reviewer_model</c>: provider/model, and a name close to one of the opencode list is a typo.</summary>
    private string? ReviewerModelError(Store store, string value)
    {
        if (value.Length == 0)
        {
            return null;
        }

        if (!OpencodeModels.ModelRegex().IsMatch(value))
        {
            return L("модель указывается как provider/model, например deepseek/deepseek-chat",
                "give the model as provider/model, e.g. deepseek/deepseek-chat");
        }

        var note = Models.UnknownModelNote(value, _c.Models(store).Get().Items);
        return note.Length > 0 ? note : null;
    }
}
