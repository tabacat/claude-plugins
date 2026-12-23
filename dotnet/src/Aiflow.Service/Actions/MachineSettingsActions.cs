using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Lang;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>The settings of the whole machine (<see cref="GlobalSettings"/>) and the limits of the subscriptions.</summary>
internal sealed class MachineSettingsActions(PanelContext context)
{
    private readonly PanelContext _c = context;

    /// <summary>A setting of the whole machine (<see cref="GlobalSettings"/>) from <c>value</c>; 400 on a bad value.</summary>
    internal static (int, JsonObject) SetGlobal(string key, JsonObject body) =>
        GlobalSettings.Set(key, body["value"]) is { } error ? Error(400, error) : Ok(new JsonObject { [key] = body["value"]?.DeepClone() });

    /// <summary>
    /// <c>set_opencode_key</c>: stores the opencode Go key in its own file (an empty string deletes it) and fetches the
    /// usage at once. The key is never echoed.
    /// </summary>
    internal (int, JsonObject) SetOpencodeKey(JsonObject body)
    {
        if (body["value"] is not JsonValue v || !v.TryGetValue<string>(out var key))
        {
            return Error(400, L("ключ opencode: нужна строка", "opencode key: a string is needed"));
        }

        if (key.Trim().Any(char.IsWhiteSpace) || key.Trim().Length > 4096)
        {
            return Error(400, L("ключ opencode: одна строка без пробелов", "opencode key: one line without spaces"));
        }

        try
        {
            GlobalSettings.WriteKey(key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Error(500, L("ключ opencode не сохранён", "the opencode key was not saved"));
        }

        _c.Host?.Limits.KeyChanged();
        return Ok(new JsonObject { ["opencode_key_set"] = GlobalSettings.KeySet() });
    }

    /// <summary><c>refresh_limits</c>: the limits again now; only the service panel has them.</summary>
    internal (int, JsonObject) RefreshLimits() =>
        _c.Host is { } host
            ? Ok(new JsonObject { ["limits"] = host.Limits.Refresh() })
            : Error(400, L("лимиты есть только в панели службы", "the limits are only in the service panel"));

    /// <summary>
    /// The settings of the whole machine into <paramref name="output"/> (<c>get_settings</c> of the local panel and
    /// <c>get_machine_settings</c>, which needs no project); the opencode key only as "is set".
    /// </summary>
    internal static JsonObject MachineSettings(JsonObject output)
    {
        var global = GlobalSettings.Read();
        output[GlobalSettings.UiPort] = global.UiPort;
        output[GlobalSettings.TickSeconds] = global.TickSeconds;
        output[GlobalSettings.SessionOpen] = global.SessionOpen;
        output[GlobalSettings.ConsoleKeepTabs] = global.ConsoleKeepTabs;
        output[GlobalSettings.ConsoleCloseFinished] = global.ConsoleCloseFinished;
        output[GlobalSettings.LimitsWarnPercent] = global.WarnPercent;
        output[GlobalSettings.LimitsPaceNotify] = global.PaceNotify;
        output[GlobalSettings.LimitsOnExhausted] = global.OnExhausted;
        output[GlobalSettings.ClaudeUsagePoll] = global.ClaudeUsagePoll;
        output[GlobalSettings.UpdateChannel] = global.UpdateChannel;
        output["opencode_key_set"] = GlobalSettings.KeySet();
        return output;
    }
}
