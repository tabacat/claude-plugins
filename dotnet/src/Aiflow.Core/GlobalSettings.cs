using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The settings of the whole machine that the panel edits (<c>&lt;home&gt;/config.json</c>, never a project config): where
/// a session opens, the console tabs, the usage-limit thresholds and what an exhausted limit does. The opencode key lives
/// in its own file (<c>&lt;home&gt;/opencode-go.key</c>), never in <c>config.json</c>, events, logs or API answers.
/// </summary>
public static class GlobalSettings
{
    /// <summary><c>session_open</c>: <c>panel</c> (a console of the panel) or <c>terminal</c> (an external terminal).</summary>
    public const string SessionOpen = "session_open";

    /// <summary><c>console_keep_tabs</c>: the console tabs stay after a restart of the panel.</summary>
    public const string ConsoleKeepTabs = "console_keep_tabs";

    /// <summary><c>console_close_finished</c>: the console tab of a task closes when the task is finished (off by default).</summary>
    public const string ConsoleCloseFinished = "console_close_finished";

    /// <summary><c>limits_warn_percent</c>: 80, 90 or 95.</summary>
    public const string LimitsWarnPercent = "limits_warn_percent";

    /// <summary><c>limits_pace_notify</c>: notify when the use runs ahead of the window.</summary>
    public const string LimitsPaceNotify = "limits_pace_notify";

    /// <summary><c>limits_on_exhausted</c>: <c>pause</c> (the queues pause) or <c>ask</c> (a notification only).</summary>
    public const string LimitsOnExhausted = "limits_on_exhausted";

    /// <summary>
    /// <c>claude_usage_poll</c>: the service asks the Claude usage endpoint every 5 minutes with the Claude Code login of
    /// this machine (on by default).
    /// </summary>
    public const string ClaudeUsagePoll = "claude_usage_poll";

    /// <summary>
    /// <c>update_channel</c>: <c>stable</c> (the stable releases only, the default) or <c>prerelease</c> (also the
    /// pre-release of master, the higher of the two).
    /// </summary>
    public const string UpdateChannel = "update_channel";

    /// <summary>The update channel of the stable releases (the default).</summary>
    public const string StableChannel = "stable";

    /// <summary>The update channel that also takes the pre-release.</summary>
    public const string PrereleaseChannel = "prerelease";

    /// <summary><c>ui_port</c>: the port of the service panel; 0: no panel.</summary>
    public const string UiPort = "ui_port";

    /// <summary><c>tick_seconds</c>: seconds between the queue passes of a project; at least <see cref="MinTickSeconds"/>.</summary>
    public const string TickSeconds = "tick_seconds";

    /// <summary>The panel port when <c>ui_port</c> is not set.</summary>
    public const int DefaultUiPort = 8765;

    /// <summary>The pass interval when <c>tick_seconds</c> is not set.</summary>
    public const int DefaultTickSeconds = 45;

    /// <summary>The shortest pass interval.</summary>
    public const int MinTickSeconds = 10;

    /// <summary><c>project_groups</c>: the groups of projects (<see cref="ProjectGroups"/>); not a scalar setting, not in <see cref="Keys"/>.</summary>
    public const string ProjectGroupsKey = "project_groups";

    /// <summary><c>tools</c>: the agent CLIs of the machine (<see cref="CliTools.CliToolConfig"/>); not in <see cref="Keys"/>.</summary>
    public const string ToolsKey = "tools";

    /// <summary><c>tools_setup</c>: true once the first-run wizard of the CLIs was answered; not in <see cref="Keys"/>.</summary>
    public const string ToolsSetupKey = "tools_setup";

    /// <summary>
    /// <c>limits_approval</c>: <c>{ provider: { window: percent } }</c>, the use of a subscription from which its agents wait
    /// for the permission of the user (<see cref="LimitHolds"/>); not in <see cref="Keys"/>.
    /// </summary>
    public const string LimitsApprovalKey = "limits_approval";

    /// <summary>The name of the opencode key file in the home.</summary>
    public const string KeyFileName = "opencode-go.key";

    /// <summary>The allowed values of <c>session_open</c>.</summary>
    public static readonly string[] SessionOpenValues = ["panel", "terminal"];

    /// <summary>The allowed values of <c>limits_warn_percent</c>.</summary>
    public static readonly int[] WarnPercents = [80, 90, 95];

    /// <summary>The allowed values of <c>limits_on_exhausted</c>.</summary>
    public static readonly string[] OnExhaustedValues = ["pause", "ask"];

    /// <summary>The allowed values of <c>update_channel</c>.</summary>
    public static readonly string[] UpdateChannelValues = [StableChannel, PrereleaseChannel];

    /// <summary>The keys this class owns, in the order of the settings form.</summary>
    public static readonly string[] Keys =
        [UiPort, TickSeconds, SessionOpen, ConsoleKeepTabs, ConsoleCloseFinished, LimitsWarnPercent, LimitsPaceNotify, LimitsOnExhausted,
            ClaudeUsagePoll, UpdateChannel];

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary><c>&lt;home&gt;/config.json</c>.</summary>
    public static string ConfigPath(string? home = null) => Path.Combine(home ?? AiflowPaths.Home(), "config.json");

    /// <summary><c>&lt;home&gt;/opencode-go.key</c>.</summary>
    public static string KeyPath(string? home = null) => Path.Combine(home ?? AiflowPaths.Home(), KeyFileName);

    /// <summary>The values of the global config; a missing or invalid value is its default.</summary>
    public static Values Read(string? home = null)
    {
        var cfg = AiflowJson.Read(ConfigPath(home)) as JsonObject ?? [];
        return new Values(
            Check(SessionOpen, cfg[SessionOpen]) is null ? JsonRead.Str(cfg[SessionOpen]) : "panel",
            Check(ConsoleKeepTabs, cfg[ConsoleKeepTabs]) is null ? (bool)cfg[ConsoleKeepTabs]! : true,
            Check(LimitsWarnPercent, cfg[LimitsWarnPercent]) is null ? (int)Number(cfg[LimitsWarnPercent])! : 90,
            Check(LimitsPaceNotify, cfg[LimitsPaceNotify]) is null ? (bool)cfg[LimitsPaceNotify]! : true,
            Check(LimitsOnExhausted, cfg[LimitsOnExhausted]) is null ? JsonRead.Str(cfg[LimitsOnExhausted]) : "pause",
            cfg["desktop_notify"] is not JsonValue n || n.GetValueKind() != JsonValueKind.False,
            Check(UiPort, cfg[UiPort]) is null ? Number(cfg[UiPort])!.Value : DefaultUiPort,
            Check(TickSeconds, cfg[TickSeconds]) is null ? Number(cfg[TickSeconds])!.Value : DefaultTickSeconds,
            Check(ClaudeUsagePoll, cfg[ClaudeUsagePoll]) is null ? (bool)cfg[ClaudeUsagePoll]! : true,
            Check(UpdateChannel, cfg[UpdateChannel]) is null ? JsonRead.Str(cfg[UpdateChannel]) : StableChannel,
            Check(ConsoleCloseFinished, cfg[ConsoleCloseFinished]) is null && (bool)cfg[ConsoleCloseFinished]!);
    }

    /// <summary>
    /// Why <paramref name="value"/> is not a valid value of <paramref name="key"/> (a localized text), or null when it is.
    /// An unknown key is never valid.
    /// </summary>
    public static string? Check(string key, JsonNode? value) => key switch
    {
        SessionOpen => value is JsonValue v && v.TryGetValue<string>(out var s) && SessionOpenValues.Contains(s)
            ? null
            : Lang.L("где открывать сессии: panel или terminal", "where sessions open: panel or terminal"),
        ConsoleKeepTabs or ConsoleCloseFinished or LimitsPaceNotify or ClaudeUsagePoll =>
            value is JsonValue b && b.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? null
            : Lang.L("нужно true или false", "true or false is needed"),
        LimitsWarnPercent => Number(value) is { } p && WarnPercents.Contains(p)
            ? null
            : Lang.L("порог предупреждения: 80, 90 или 95", "warning threshold: 80, 90 or 95"),
        LimitsOnExhausted => value is JsonValue e && e.TryGetValue<string>(out var x) && OnExhaustedValues.Contains(x)
            ? null
            : Lang.L("при исчерпании лимита: pause или ask", "when a limit runs out: pause or ask"),
        UpdateChannel => value is JsonValue c && c.TryGetValue<string>(out var channel) && UpdateChannelValues.Contains(channel)
            ? null
            : Lang.L("канал обновлений: stable или prerelease", "update channel: stable or prerelease"),
        UiPort => Number(value) is { } port && port is >= 0 and <= 65535
            ? null
            : Lang.L("порт панели: 0 (без панели) или 1–65535", "panel port: 0 (no panel) or 1–65535"),
        TickSeconds => Number(value) is { } tick && tick >= MinTickSeconds
            ? null
            : Lang.L($"проход очереди: целое число секунд, не меньше {MinTickSeconds}",
                $"queue pass: a whole number of seconds, at least {MinTickSeconds}"),
        _ => Lang.L("неизвестная настройка", "unknown setting"),
    };

    /// <summary>
    /// Writes one key into the global config and keeps the other keys of the file as they are (a locked, atomic
    /// write). → the error text and nothing written, or null.
    /// </summary>
    public static string? Set(string key, JsonNode? value, string? home = null)
    {
        if (Check(key, value) is { } error)
        {
            return error;
        }

        return Edit(home, cfg =>
        {
            cfg[key] = key is LimitsWarnPercent or UiPort or TickSeconds ? JsonValue.Create(Number(value)!.Value) : value!.DeepClone();
            return null;
        });
    }

    /// <summary>
    /// Changes the defaults for all projects in the global config (<see cref="Store.ApplyUpdate"/>: dotted keys, reset
    /// keys removed) in one locked write; every other key of the file stays. The values must be checked already. → the
    /// error text and nothing written, or null.
    /// </summary>
    public static string? UpdateDefaults(IReadOnlyDictionary<string, JsonNode?> set, IEnumerable<string> reset, string? home = null) =>
        Edit(home, cfg =>
        {
            Store.ApplyUpdate(cfg, set, reset);
            return null;
        });

    /// <summary>
    /// A locked read-modify-write of <c>config.json</c> (<c>config.lock</c>): two windows at once do not lose a change.
    /// <paramref name="change"/> changes the file in memory and returns null to write it, or an error text to write
    /// nothing. A busy lock or a damaged file writes nothing either.
    /// </summary>
    private static string? Edit(string? home, Func<JsonObject, string?> change)
    {
        var path = ConfigPath(home);
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var gate = new FileLock(Path.Combine(dir, "config.lock"), staleMinutes: 1);
        if (!gate.Acquire(10))
        {
            return Lang.L("настройки заняты, повторите", "the settings are busy, retry");
        }

        try
        {
            var file = AiflowJson.Read(path);
            if (file is not JsonObject && File.Exists(path))
            {
                return Lang.L("config.json папки aiflow повреждён", "config.json of the aiflow folder is damaged");
            }

            var cfg = file as JsonObject ?? [];
            if (change(cfg) is { } error)
            {
                return error;
            }

            AiflowJson.Write(path, cfg);
            return null;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The groups of projects of the machine; a missing or damaged file or entry gives none (never fails).</summary>
    public static IReadOnlyList<ProjectGroup> ReadGroups(string? home = null) =>
        ProjectGroups.Normalize((AiflowJson.Read(ConfigPath(home)) as JsonObject)?[ProjectGroupsKey]);

    /// <summary>
    /// Changes the groups: a locked read-modify-write of <c>config.json</c> (two windows at once do not lose a change).
    /// <paramref name="change"/> gets the normalized groups; the result is written normalized, the other keys stay. →
    /// the new groups, or the error text and nothing written.
    /// </summary>
    public static ProjectGroups.Result ChangeGroups(Func<IReadOnlyList<ProjectGroup>, ProjectGroups.Result> change, string? home = null)
    {
        ProjectGroups.Result? result = null;
        var error = Edit(home, cfg =>
        {
            result = change(ProjectGroups.Normalize(cfg[ProjectGroupsKey]));
            if (result.Groups is not { } groups)
            {
                return result.Error ?? string.Empty;
            }

            cfg[ProjectGroupsKey] = ProjectGroups.ToJson(groups);
            return null;
        });
        return result is not null && (error is null || result.Groups is null) ? result : new ProjectGroups.Result(null, error);
    }

    /// <summary>The <c>tools</c> object of the machine (a copy); a missing or damaged value is an empty object.</summary>
    public static JsonObject ReadTools(string? home = null) =>
        (AiflowJson.Read(ConfigPath(home)) as JsonObject)?[ToolsKey] is JsonObject tools ? tools.DeepClone().AsObject() : [];

    /// <summary>The first-run wizard of the CLIs was answered (<c>tools_setup</c> is true).</summary>
    public static bool ToolsSetupDone(string? home = null) =>
        (AiflowJson.Read(ConfigPath(home)) as JsonObject)?[ToolsSetupKey] is JsonValue v && v.GetValueKind() == JsonValueKind.True;

    /// <summary>
    /// Changes <c>tools</c> in one locked write (<paramref name="change"/> gets the object, a damaged value as an empty
    /// one; null to write, an error text to write nothing); <paramref name="setupDone"/> also sets <c>tools_setup</c>.
    /// Every other key of the file stays. → the error text and nothing written, or null.
    /// </summary>
    public static string? EditTools(Func<JsonObject, string?> change, bool setupDone = false, string? home = null) =>
        Edit(home, cfg =>
        {
            if (cfg[ToolsKey] is not JsonObject tools)
            {
                tools = [];
                cfg[ToolsKey] = tools;
            }

            if (change(tools) is { } error)
            {
                return error;
            }

            if (setupDone)
            {
                cfg[ToolsSetupKey] = true;
            }

            return null;
        });

    /// <summary>
    /// The thresholds of <c>limits_approval</c> (<c>{ provider: { window: percent } }</c>), only the valid ones: a known
    /// subscription and window (<see cref="Subscriptions"/>) with a whole number 1–99. Absent: off.
    /// </summary>
    public static JsonObject ReadApproval(string? home = null)
    {
        var given = (AiflowJson.Read(ConfigPath(home)) as JsonObject)?[LimitsApprovalKey] as JsonObject;
        var output = new JsonObject();
        foreach (var s in Subscriptions.All)
        {
            var windows = new JsonObject();
            foreach (var window in s.Windows)
            {
                if (Number((given?[s.Id] as JsonObject)?[window]) is { } percent and >= 1 and <= 99)
                {
                    windows[window] = percent;
                }
            }

            if (windows.Count > 0)
            {
                output[s.Id] = windows;
            }
        }

        return output;
    }

    /// <summary>
    /// Writes one threshold of <c>limits_approval</c>; <paramref name="percent"/> null switches it off. The others stay. →
    /// the error text and nothing written, or null.
    /// </summary>
    public static string? SetApproval(string? provider, string? window, JsonNode? percent, string? home = null)
    {
        if (Subscriptions.Find(provider) is not { } subscription || window is null || !subscription.Windows.Contains(window))
        {
            return Lang.L("нет такого окна лимита", "there is no such limit window");
        }

        var value = Number(percent);
        if (percent is not null && value is not (>= 1 and <= 99))
        {
            return Lang.L("порог паузы: целое число от 1 до 99", "the pause threshold: a whole number from 1 to 99");
        }

        return Edit(home, cfg =>
        {
            var all = cfg[LimitsApprovalKey] as JsonObject ?? [];
            var windows = all[subscription.Id] as JsonObject ?? [];
            if (value is { } number)
            {
                windows[window] = number;
            }
            else
            {
                windows.Remove(window);
            }

            // a node has one parent: put back only what the file did not have
            if (windows.Count == 0)
            {
                all.Remove(subscription.Id);
            }
            else if (windows.Parent is null)
            {
                all[subscription.Id] = windows;
            }

            if (all.Count == 0)
            {
                cfg.Remove(LimitsApprovalKey);
            }
            else if (all.Parent is null)
            {
                cfg[LimitsApprovalKey] = all;
            }

            return null;
        });
    }

    /// <summary>The opencode key, or null when there is none (no file, empty, unreadable).</summary>
    public static string? ReadKey(string? home = null)
    {
        try
        {
            var text = File.ReadAllText(KeyPath(home), Utf8).Trim();
            return text.Length > 0 ? text : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The opencode key is stored.</summary>
    public static bool KeySet(string? home = null) => ReadKey(home) is not null;

    /// <summary>
    /// Stores the opencode key (a temporary file moved over the old one; only the owner may read it on Unix); an empty
    /// key deletes the file.
    /// </summary>
    public static void WriteKey(string key, string? home = null)
    {
        var path = KeyPath(home);
        var value = key.Trim();
        if (value.Length == 0)
        {
            File.Delete(path);
            return;
        }

        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{KeyFileName}.{Environment.ProcessId}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(tmp, options))
        {
            stream.Write(Utf8.GetBytes(value));
        }

        File.Move(tmp, path, overwrite: true);
    }

    // an integer of a JSON number (90, 90.0); a string or a fraction is none
    private static int? Number(JsonNode? value)
    {
        if (value is not JsonValue v || v.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        if (v.TryGetValue<int>(out var i))
        {
            return i;
        }

        return v.TryGetValue<double>(out var d) && d == Math.Floor(d) && d is >= int.MinValue and <= int.MaxValue ? (int)d : null;
    }

    /// <summary>The values of the global settings.</summary>
    /// <param name="SessionOpen"><c>panel</c> or <c>terminal</c>.</param>
    /// <param name="ConsoleKeepTabs">The console tabs stay.</param>
    /// <param name="WarnPercent">80, 90 or 95.</param>
    /// <param name="PaceNotify">Notify at <c>pace</c>.</param>
    /// <param name="OnExhausted"><c>pause</c> or <c>ask</c>.</param>
    /// <param name="DesktopNotify">Desktop notifications are on (<c>desktop_notify</c> is not false).</param>
    /// <param name="UiPort">The port of the service panel; 0: no panel.</param>
    /// <param name="TickSeconds">Seconds between the queue passes of a project.</param>
    /// <param name="ClaudeUsagePoll">The Claude usage endpoint is asked (<c>claude_usage_poll</c>, absent: on).</param>
    /// <param name="UpdateChannel"><c>stable</c> or <c>prerelease</c> (<c>update_channel</c>, absent or invalid: stable).</param>
    /// <param name="ConsoleCloseFinished">The tab of a finished task closes (<c>console_close_finished</c>, absent: off).</param>
    public sealed record Values(string SessionOpen, bool ConsoleKeepTabs, int WarnPercent, bool PaceNotify, string OnExhausted,
        bool DesktopNotify, int UiPort = DefaultUiPort, int TickSeconds = DefaultTickSeconds, bool ClaudeUsagePoll = true,
        string UpdateChannel = StableChannel, bool ConsoleCloseFinished = false);
}
