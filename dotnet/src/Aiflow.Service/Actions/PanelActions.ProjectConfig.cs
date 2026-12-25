using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Server.Modes;
using Aiflow.Service.Desktop;
using static Aiflow.Core.Lang;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>
/// The project settings window: every option of <c>.aiflow/config.json</c> (<see cref="ProjectOptions"/>), and the same
/// window in the mode of the defaults for all projects (the option keys of <c>~/.aiflow/config.json</c>).
/// </summary>
public sealed partial class PanelActions
{
    /// <summary>
    /// <c>get_project_config</c> <c>{refresh, cached}</c> → <c>{file, mode, sections, options: [{key, value, default, is_set}],
    /// models: {opencode, opencode_error, loading, tools, tools_old}}</c>; <c>default</c> is built-in ← the service file. The aiflow server does
    /// not get the options that only this machine changes (<see cref="ProjectOption.LocalOnly"/>). <c>cached</c>: the answer does not
    /// wait for <c>opencode models</c>; with <c>loading</c> in it the list is old or not there, and the window asks again
    /// without <c>cached</c>. <c>tools</c> comes from the last detection only, never a probe: empty when it is cold, old
    /// (<c>tools_old</c>) only for the local panel with <c>cached</c>, and the window asks <c>get_tools</c> in both cases.
    /// </summary>
    private (int, JsonObject) GetProjectConfig(Store store, JsonObject body, string origin)
    {
        var output = ProjectOptions.Snapshot(store.Config(), store.UserConfig() ?? [], origin == LocalActions.Panel, store.DefaultsConfig());
        output["models"] = ModelList(_c.Models(store), body, origin == LocalActions.Panel);
        return (200, output);
    }

    /// <summary>The effective config of a call of the window and the values a reset key takes.</summary>
    private sealed record ConfigLayers(JsonObject Current, JsonObject Fallback);

    /// <summary>
    /// <c>set_project_config</c> <c>{set: {key: value}, reset: [key]}</c>: checks every value first and writes the file
    /// once, only the given keys; a reset key is removed from the file. A bad value refuses the whole call with 400 and
    /// <c>fields: {key: text}</c>, nothing written. → the answer of <c>get_project_config</c>.
    /// </summary>
    private (int, JsonObject) SetProjectConfig(Store store, JsonObject body, string origin)
    {
        var local = origin == LocalActions.Panel;
        if (Validate(Payload(body), local, defaults: false, _c.Models(store), new ConfigLayers(store.Config(), store.DefaultsConfig()),
            out var values, out var resetKeys) is { } refused)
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

        return GetProjectConfig(store, new JsonObject { ["cached"] = true }, origin);
    }

    /// <summary>
    /// <c>get_default_config</c> <c>{refresh, cached}</c>: the window in the mode of the defaults for all projects; the shape of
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
        output["models"] = ModelList(_c.Models(home), body, local: true);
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
        if (Validate(Payload(body), local: true, defaults: true, _c.Models(home), new ConfigLayers(Store.Defaults(home), Settings.DefaultConfig()),
            out var values, out var resetKeys) is { } refused)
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

        return GetDefaultConfig(new JsonObject { ["cached"] = true });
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
        var reply = MachineSettingsActions.SetGlobal(GlobalSettings.TickSeconds, body);
        if (reply.Item1 == 200)
        {
            _c.Wake();
        }

        return reply;
    }

    /// <summary>
    /// The checks of a call of the window: every value of <c>set</c> and every key of <c>reset</c>. → a 400 answer with
    /// <c>fields: {key: text}</c>, or null and the normalized values and reset keys. <paramref name="defaults"/>: the
    /// defaults for all projects, where an option only a project has is refused. A role row is checked as a whole: the
    /// model and the effort against the tool the row will have (from <c>set</c>, a reset, or <paramref name="layers"/>),
    /// a new tool against the registry (known, can run the role, connected).
    /// </summary>
    private (int, JsonObject)? Validate(JsonObject payload, bool local, bool defaults, OpencodeModels models, ConfigLayers layers,
        out Dictionary<string, JsonNode?> values, out List<string> resetKeys)
    {
        var set = payload["set"] as JsonObject ?? [];
        var reset = (payload["reset"] as JsonArray ?? []).Select(JsonRead.AsString).ToList();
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

        foreach (var key in reset)
        {
            if (key is not null && Known(key, out _))
            {
                resetKeys.Add(key);
            }
        }

        // the value a key will have after the call
        var resets = resetKeys.ToHashSet(StringComparer.Ordinal);
        JsonNode? After(string key) => set.ContainsKey(key) ? set[key]
            : resets.Contains(key) ? ProjectOptions.Get(layers.Fallback, key) : ProjectOptions.Get(layers.Current, key);
        string ToolAfter(string toolKey) => (JsonRead.AsString(After(toolKey)) ?? string.Empty).Trim();

        // the model and effort of a row whose tool changes are checked against the new tool, also when unchanged
        var keys = set.Select(kv => kv.Key).ToList();
        var changedTools = ProjectOptions.All.Where(o => o.Kind == OptionKind.Tool && (set.ContainsKey(o.Key) || resets.Contains(o.Key))
            && ToolAfter(o.Key) != (JsonRead.AsString(ProjectOptions.Get(layers.Current, o.Key)) ?? string.Empty).Trim()).Select(o => o.Key).ToHashSet();
        keys.AddRange(ProjectOptions.All.Where(o => changedTools.Contains(o.ToolKey) && !set.ContainsKey(o.Key)).Select(o => o.Key));
        keys.AddRange(changedTools.Where(k => !set.ContainsKey(k))); // a reset tool key: the tool it falls back to is checked too

        Registry? registry = null;
        foreach (var key in keys)
        {
            if (set.ContainsKey(key) && !Known(key, out _))
            {
                continue;
            }

            ProjectOptions.TryGet(key, out var option);
            var value = After(key);
            string? error;
            JsonNode? normalized;
            if (option.Kind == OptionKind.Tool)
            {
                error = ProjectOptions.Check(option, value, out normalized);
                if (error is null && changedTools.Contains(key))
                {
                    registry ??= new Registry(_c.ToolsDetector, probe: true);
                    error = registry.ToolError(option, JsonRead.Str(normalized));
                }
            }
            else if (option.ToolKey.Length > 0)
            {
                var tool = ToolAfter(option.ToolKey);
                registry ??= new Registry(_c.ToolsDetector, probe: changedTools.Count > 0);
                error = ProjectOptions.Check(option, value, out normalized, tool, registry.Name(tool));
                if (error is null && option.Kind == OptionKind.Model && tool == CliCatalog.Opencode)
                {
                    error = ReviewerModelError(models, JsonRead.Str(normalized));
                }

                // the levels of the catalogue hold only when the installed CLI takes them (an opencode without --variant)
                if (error is null && option.Kind == OptionKind.Effort && JsonRead.Str(normalized).Length > 0 && !registry.TakesEffort(tool))
                {
                    var name = registry.Name(tool) ?? tool;
                    error = L($"effort у {name} не настраивается: установленная версия его не принимает",
                        $"{name} has no effort setting: the installed version does not take it");
                }
            }
            else
            {
                error = ProjectOptions.Check(option, value, out normalized);
            }

            if (error is not null)
            {
                fields[key] = error;
            }
            else if (set.ContainsKey(key))
            {
                values[key] = normalized;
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

    // the models for the role rows of the window: opencode's (as before) and every CLI's from the last detection
    private JsonObject ModelList(OpencodeModels models, JsonObject body, bool local)
    {
        var fresh = true;
        List<string> items;
        string error;
        var cached = JsonRead.Truthy(Payload(body)["cached"]);
        if (cached)
        {
            (items, error, fresh) = models.Last();
        }
        else
        {
            (items, error) = models.Get(JsonRead.Truthy(Payload(body)["refresh"]));
        }

        // the aiflow server cannot ask for a new detection, and an older page (without `cached`) asks only when there are
        // no rows: neither gets the rows of an old one
        var (tools, old) = _c.ToolsDetector.Last();
        return new JsonObject
        {
            ["opencode"] = new JsonArray([.. items.Select(x => (JsonNode?)x)]),
            ["opencode_error"] = error,
            ["loading"] = !fresh,
            ["tools"] = old && !(cached && local) ? [] : tools,
            ["tools_old"] = old,
        };
    }

    /// <summary>
    /// The CLIs of the registry for the checks of a role row: the last detection, probed again only when
    /// <paramref name="probe"/> (a tool of a row changes and must be connected).
    /// </summary>
    private sealed class Registry(Aiflow.Service.CliTools.CliDetector detector, bool probe)
    {
        private List<JsonObject> _rows = Rows(detector, probe);
        private readonly IReadOnlyList<CustomCli> _customs = CliToolConfig.Customs(GlobalSettings.ReadTools());

        private static List<JsonObject> Rows(Aiflow.Service.CliTools.CliDetector detector, bool probe) =>
            [.. ((probe ? detector.Tools()["tools"] : detector.Cached()) as JsonArray ?? []).OfType<JsonObject>()];

        /// <summary>
        /// Whether the installed CLI takes the effort levels of its catalogue entry: its row has <c>efforts</c>. A CLI not
        /// detected yet is probed first.
        /// </summary>
        public bool TakesEffort(string id)
        {
            // only the installed opencode can lack the levels of its catalogue entry: the others need no detection
            if (id != CliCatalog.Opencode)
            {
                return CliCatalog.Find(id)?.Efforts is not null;
            }

            if (_rows.All(r => JsonRead.AsString(r["id"]) != id))
            {
                _rows = Rows(detector, probe: true);
            }

            return _rows.FirstOrDefault(r => JsonRead.AsString(r["id"]) == id)?["efforts"] is JsonArray;
        }

        /// <summary>The name of a CLI for a refusal; null for an unknown id.</summary>
        public string? Name(string id) => CliCatalog.Find(id)?.Name ?? _customs.FirstOrDefault(c => c.Id == id)?.Name;

        /// <summary>A new tool of a row: known, can run the role, connected.</summary>
        public string? ToolError(ProjectOption option, string id)
        {
            var spec = CliCatalog.Find(id);
            if (spec is null && _customs.All(c => c.Id != id))
            {
                return L($"нет такого CLI: {id}", $"there is no such CLI: {id}");
            }

            var name = Name(id)!;
            var custom = _customs.FirstOrDefault(c => c.Id == id);
            if (option.Session && custom is not null && !custom.Session)
            {
                return L($"у CLI «{name}» нет команды продолжения — добавьте её в «Инструменты»",
                    $"the CLI “{name}” has no continuation command — add it in “Tools”");
            }

            if (option.Session && custom is null && spec?.Session != true)
            {
                return L($"{name}: появится с запуском сессий на других CLI", $"{name}: comes with sessions on other CLIs");
            }

            if (option.Key == "reviewer_tool" && spec is { Reviews: false })
            {
                return L($"{name} не может быть ревьюером: выберите другой инструмент", $"{name} cannot be the reviewer: choose another tool");
            }

            var row = _rows.FirstOrDefault(r => JsonRead.AsString(r["id"]) == id);
            var state = JsonRead.AsString(row?["state"]) ?? CliStates.Missing;
            if (state != CliStates.Ok)
            {
                var why = Aiflow.Service.CliTools.CliDetector.Why(state);
                return L($"{name} не подключён ({why}): подключите его в настройках aiflow, раздел «Инструменты»",
                    $"{name} is not connected ({why}): connect it in the aiflow settings, section “Tools”");
            }

            return null;
        }
    }

    // the service file is there but is not a JSON object
    private static bool DamagedServiceFile(string home)
    {
        var path = GlobalSettings.ConfigPath(home);
        return File.Exists(path) && AiflowJson.Read(path) is not JsonObject;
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
