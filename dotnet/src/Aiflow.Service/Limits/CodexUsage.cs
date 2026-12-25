using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Service.Limits;

/// <summary>
/// The usage windows of the Codex subscription. Codex itself tells them: <c>aiflow-holder codex-limits</c> asks its
/// <c>app-server</c> without a conversation, with the login of Codex, and prints
/// <c>{state, plan, windows: {&lt;window&gt;: {percent, resets_at}}}</c>. Between two reads the running Codex sessions get
/// updates, which their holders keep in <c>adapter_state.rate_limits</c>, each window with the time <c>at</c> of its own.
/// </summary>
public static class CodexUsage
{
    /// <summary>The source of the provider.</summary>
    public const string Source = "codex_app_server";

    /// <summary>The limit of one read: the start of Codex, its answers and its stop.</summary>
    public const int TimeoutSeconds = 20;

    /// <summary>The <c>state</c> of an answer with windows; the other states are a reason (<see cref="LimitReasons"/>).</summary>
    public const string Ok = "ok";

    // the last second that DateTimeOffset holds: 9999-12-31T23:59:59Z
    private const double MaxUnixSeconds = 253402300799;

    private static readonly Dictionary<string, string> Plans = new(StringComparer.Ordinal)
    {
        ["free"] = "Free",
        ["go"] = "Go",
        ["plus"] = "Plus",
        ["pro"] = "Pro",
        ["team"] = "Team",
        ["business"] = "Business",
        ["enterprise"] = "Enterprise",
        ["edu"] = "Edu",
    };

    /// <summary>What Codex told at <paramref name="At"/>. The windows are all that the plan has.</summary>
    public sealed record Answer(string State, string? Plan, IReadOnlyList<LimitWindowData> Windows, DateTimeOffset At);

    /// <summary>A window that a session saw at <paramref name="At"/>.</summary>
    public sealed record Seen(LimitWindowData Window, DateTimeOffset At);

    /// <summary>The program of Codex when it is enabled in the tools and found, else null.</summary>
    public static string? Exe(ServiceSeams seams, string home)
    {
        var spec = CliCatalog.Find(CliCatalog.Codex)!;
        return CliToolConfig.IsEnabled(GlobalSettings.ReadTools(home), spec, found: true) ? CliCatalog.Locate(spec, seams.Which) : null;
    }

    /// <summary>
    /// One read, in the aiflow home: in a project Codex would load the settings of that project. → the answer, or why
    /// nothing is known: the reason for a user and the cause for the log.
    /// </summary>
    public static (Answer? Answer, string Reason, string Cause) Read(ServiceSeams seams, string home, string exe)
    {
        var (holder, missing) = seams.Holder(home);
        if (holder is null)
        {
            return (null, LimitReasons.Network, missing ?? "aiflow-holder");
        }

        var result = seams.Run([holder, "codex-limits", "--cwd", home, "--", .. CodexCli.ProgramOf(exe, seams.Which), "app-server"],
            home, TimeoutSeconds, null);
        if (result.ExitCode != 0)
        {
            var cause = result.Stderr.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? $"exit code {result.ExitCode}";
            return (null, LimitReasons.Network, cause.Length > 300 ? cause[..300] : cause);
        }

        return Parse(result.Stdout, seams.Clock.GetUtcNow()) is { } answer
            ? (answer, string.Empty, string.Empty)
            : (null, LimitReasons.BadResponse, "aiflow-holder codex-limits: an answer that cannot be read"); // not its text: it is about an account
    }

    /// <summary>The answer of the command, or null when it is not one: then it says nothing about the use.</summary>
    public static Answer? Parse(string text, DateTimeOffset at)
    {
        if (!AiflowJson.TryParse(text, out var node) || node is not JsonObject json)
        {
            return null;
        }

        var state = JsonRead.AsString(json["state"]);
        var plan = JsonRead.AsString(json["plan"]) is { } name ? Plans.GetValueOrDefault(name) : null;
        if (state is LimitReasons.NoLogin or LimitReasons.NoLimits or LimitReasons.Unavailable)
        {
            return new Answer(state, plan, [], at);
        }

        if (state != Ok || json["windows"] is not JsonObject told)
        {
            return null;
        }

        var windows = new List<LimitWindowData>();
        foreach (var id in LimitStates.WindowIds(Subscriptions.Codex).Where(told.ContainsKey))
        {
            if (Window(id, told[id]) is not { } window)
            {
                return null;
            }

            windows.Add(window);
        }

        return new Answer(Ok, plan, windows, at);
    }

    /// <summary>The newest value of each window in the <paramref name="records"/> of the Codex sessions, the reviewers too.</summary>
    public static IReadOnlyDictionary<string, Seen> InSessions(IEnumerable<JsonObject> records)
    {
        var newest = new Dictionary<string, Seen>(StringComparer.Ordinal);
        foreach (var record in records.Where(r => JsonRead.AsString(r["tool"]) == CliCatalog.Codex))
        {
            if ((record["adapter_state"] as JsonObject)?["rate_limits"] is not JsonObject limits)
            {
                continue;
            }

            foreach (var id in LimitStates.WindowIds(Subscriptions.Codex))
            {
                if (Window(id, limits[id]) is { } window && Time.ParseIso(JsonRead.AsString(limits[id]!["at"])) is { } at
                    && (!newest.TryGetValue(id, out var known) || at > known.At))
                {
                    newest[id] = new Seen(window, at);
                }
            }
        }

        return newest;
    }

    /// <summary>
    /// The windows of a read, each replaced by the value that a session saw after it. The newest value wins, also a lower
    /// one: the account can be another one.
    /// </summary>
    public static IReadOnlyList<LimitWindowData> Merge(Answer read, IReadOnlyDictionary<string, Seen> seen) =>
        [.. LimitStates.WindowIds(Subscriptions.Codex)
            .Select(id => seen.TryGetValue(id, out var s) && s.At > read.At ? s.Window : read.Windows.FirstOrDefault(w => w.Id == id))
            .OfType<LimitWindowData>()];

    // {percent, resets_at}: 0 is no reset time, which only a window without use may have
    private static LimitWindowData? Window(string id, JsonNode? node)
    {
        if (node is not JsonObject w || ClaudeSnapshot.Number(w["percent"]) is not { } percent || !double.IsFinite(percent)
            || ClaudeSnapshot.Number(w["resets_at"]) is not { } reset || !(reset >= 0 && reset <= MaxUnixSeconds)
            || (percent > 0 && reset == 0))
        {
            return null;
        }

        return new LimitWindowData(id, percent, reset > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)reset) : null);
    }
}
