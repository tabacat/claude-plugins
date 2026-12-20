using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Service.Desktop;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Actions;

/// <summary>
/// The project settings window: every option of <c>.aiflow/config.json</c> (<see cref="ProjectOptions"/>), and the same
/// window in the mode of the defaults for all projects (the option keys of <c>~/.aiflow/config.json</c>).
/// </summary>
public sealed partial class PanelActions
{
    /// <summary>
    /// <c>get_project_config</c> <c>{refresh}</c> → <c>{file, mode, sections, options: [{key, value, default, is_set}],
    /// models: {opencode, opencode_error}}</c>; <c>default</c> is built-in ← the service file. The aiflow server does
    /// not get the commands that run on this machine.
    /// </summary>
    private (int, JsonObject) GetProjectConfig(Store store, JsonObject body, string origin)
    {
        var output = ProjectOptions.Snapshot(store.Config(), store.UserConfig() ?? [], origin == LocalActions.Panel, store.DefaultsConfig());
        output["models"] = ModelList(_c.Models(store), body);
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
        if (Validate(Payload(body), local, defaults: false, _c.Models(store), out var values, out var resetKeys) is { } refused)
        {
            return refused;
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

            var keys = ChangedKeys(values, resetKeys);
            var (ru, en) = ActionTexts.Source(origin);
            store.Event("config", null, L($"настройки проекта: {keys} ({ru})", $"project settings: {keys} ({en})"));
            _c.Hurry(store); // the hook reads test_command and the queue its settings at the next pass
        }

        return GetProjectConfig(store, new JsonObject(), origin);
    }

    /// <summary>
    /// <c>get_default_config</c> <c>{refresh}</c>: the window in the mode of the defaults for all projects; the shape of
    /// <c>get_project_config</c> with <c>file: "~/.aiflow/config.json"</c>, <c>mode: "defaults"</c> and without the
    /// options only a project has. <c>value</c> = built-in ← service file, <c>default</c> = built-in, <c>is_set</c> = the
    /// service file sets it. A damaged service file is an error: the window shows it instead of the built-in values.
    /// </summary>
    private (int, JsonObject) GetDefaultConfig(JsonObject body)
    {
        var home = AiflowPaths.Home();
        if (DamagedServiceFile(home))
        {
            return Error(400, L("config.json папки aiflow повреждён", "config.json of the aiflow folder is damaged"));
        }

        var output = ProjectOptions.Snapshot(Store.Defaults(home), Store.ServiceDefaults(home), local: true, Settings.DefaultConfig(),
            defaultsMode: true);
        output["models"] = ModelList(_c.Models(home), body);
        return (200, output);
    }

    /// <summary>
    /// <c>set_default_config</c> <c>{set, reset}</c>: the checks of <c>set_project_config</c>, and an option only a project
    /// has is refused in <c>set</c> and <c>reset</c> (<c>fields</c>); then one locked write of the service file with only
    /// the given keys, every other key of the file stays. Project files do not change: the defaults reach new projects
    /// and the options a later version adds. → the answer of <c>get_default_config</c>.
    /// </summary>
    private (int, JsonObject) SetDefaultConfig(JsonObject body)
    {
        var home = AiflowPaths.Home();
        if (Validate(Payload(body), local: true, defaults: true, _c.Models(home), out var values, out var resetKeys) is { } refused)
        {
            return refused;
        }

        if (values.Count + resetKeys.Count > 0)
        {
            if (GlobalSettings.UpdateDefaults(values, resetKeys, home) is { } error)
            {
                return Error(400, error);
            }

            _c.Host?.LogLine($"умолчания проектов: {ChangedKeys(values, resetKeys)}");
            foreach (var (_, store) in _c.Projects.Stores())
            {
                _c.Hurry(store); // a project that lacks a key takes the new default at its next pass
            }
        }

        return GetDefaultConfig(new JsonObject());
    }

    /// <summary>
    /// <c>set_ui_port</c> <c>{value}</c>: the port of the service panel (0: no panel) → <c>{ui_port, url}</c>. The service
    /// moves its panel to the new port at its next loop, without a restart; the page then follows to <c>url</c>.
    /// </summary>
    private (int, JsonObject) SetUiPort(JsonObject body)
    {
        if (GlobalSettings.Set(GlobalSettings.UiPort, body["value"]) is { } error)
        {
            return Error(400, error);
        }

        var port = GlobalSettings.Read().UiPort;
        _c.Wake();
        return Ok(new JsonObject
        {
            [GlobalSettings.UiPort] = port,
            ["url"] = port == 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}/"),
        });
    }

    /// <summary><c>set_tick_seconds</c> <c>{value}</c>: seconds between the queue passes of every project (at least 10).</summary>
    private (int, JsonObject) SetTickSeconds(JsonObject body)
    {
        var reply = SetGlobal(GlobalSettings.TickSeconds, body);
        if (reply.Item1 == 200)
        {
            _c.Wake();
        }

        return reply;
    }

    /// <summary>
    /// The checks of a call of the window: every value of <c>set</c> and every key of <c>reset</c>. → a 400 answer with
    /// <c>fields: {key: text}</c>, or null and the normalized values and reset keys. <paramref name="defaults"/>: the
    /// defaults for all projects, where an option only a project has is refused.
    /// </summary>
    private static (int, JsonObject)? Validate(JsonObject payload, bool local, bool defaults, OpencodeModels models,
        out Dictionary<string, JsonNode?> values, out List<string> resetKeys)
    {
        var set = payload["set"] as JsonObject ?? [];
        var reset = (payload["reset"] as JsonArray ?? []).Select(Py.AsString).ToList();
        var fields = new JsonObject();
        values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        resetKeys = [];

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

            if (defaults && ProjectOptions.IsProjectOnly(key))
            {
                fields[key] = L("только для проекта — задаётся в его настройках", "a project's own option: set it in the project's settings");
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
                error = ReviewerModelError(models, Py.Str(normalized));
            }

            if (error is not null)
            {
                fields[key] = error;
                continue;
            }

            values[key] = normalized;
        }

        foreach (var key in reset)
        {
            if (key is not null && Known(key, out _))
            {
                resetKeys.Add(key);
            }
        }

        if (fields.Count == 0)
        {
            return null;
        }

        var (status, output) = Error(400, L("не сохранено: проверьте отмеченные опции", "not saved: check the marked options"));
        output["fields"] = fields;
        return (status, output);
    }

    private static string ChangedKeys(Dictionary<string, JsonNode?> values, List<string> resetKeys) =>
        string.Join(", ", values.Keys.Concat(resetKeys.Select(k => k + " ↺")));

    // the opencode models for the reviewer row of the window
    private static JsonObject ModelList(OpencodeModels models, JsonObject body)
    {
        var (items, error) = models.Get(Py.Truthy(Payload(body)["refresh"]));
        return new JsonObject
        {
            ["opencode"] = new JsonArray([.. items.Select(x => (JsonNode?)x)]),
            ["opencode_error"] = error,
        };
    }

    // the service file is there but is not a JSON object
    private static bool DamagedServiceFile(string home)
    {
        var path = GlobalSettings.ConfigPath(home);
        return File.Exists(path) && PyJson.Read(path) is not JsonObject;
    }

    /// <summary>
    /// The fields of the window's call. They come in <c>value</c>: the aiflow server passes to the node only
    /// action, project, id, value and later. A call with the fields at the top level is read as well.
    /// </summary>
    private static JsonObject Payload(JsonObject body) => body["value"] as JsonObject ?? body;

    /// <summary>The checks of <c>set_reviewer_model</c>: provider/model, and a name close to one of the opencode list is a typo.</summary>
    private static string? ReviewerModelError(OpencodeModels models, string value)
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

        var note = Models.UnknownModelNote(value, models.Get().Items);
        return note.Length > 0 ? note : null;
    }
}
