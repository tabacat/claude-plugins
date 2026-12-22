using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary>
/// The registry of the panel consoles that show a session: <c>terminals.json</c> in the aiflow home,
/// <c>{"attach": [{"sid", "pid"}]}</c>, where <c>pid</c> is the root process of the console. The terminal host of the
/// service writes it; the queue reads it (also in a separate <c>aiflow tick</c> process) to tell a session watched in
/// the panel from one watched in an external terminal.
/// </summary>
public static class PanelAttaches
{
    public const string FileName = "terminals.json";

    /// <summary>The registry of this machine: <c>terminals.json</c> in <see cref="AiflowPaths.Home"/>.</summary>
    public static string DefaultPath() => Path.Combine(AiflowPaths.Home(), FileName);

    /// <summary>Writes the consoles (session, root pid) atomically.</summary>
    public static void Write(string path, IEnumerable<(string Sid, long Pid)> consoles) =>
        AiflowJson.Write(path, new JsonObject
        {
            ["attach"] = new JsonArray([.. consoles.Select(c => (JsonNode?)new JsonObject { ["sid"] = c.Sid, ["pid"] = c.Pid })]),
        });

    /// <summary>
    /// The root pids of the panel consoles of <paramref name="sid"/> that are alive (<paramref name="alive"/>, by
    /// default <see cref="ProcessInfo.PidAlive"/>). A missing or unreadable file gives none.
    /// </summary>
    public static IReadOnlySet<long> Pids(string path, string sid, Func<long, bool>? alive = null)
    {
        alive ??= ProcessInfo.PidAlive;
        var pids = new HashSet<long>();
        JsonNode? data;
        try
        {
            data = AiflowJson.Read(path);
        }
#pragma warning disable CA1031 // an unreadable registry is no registry: every attach counts as external
        catch (Exception)
        {
            return pids;
        }
#pragma warning restore CA1031

        foreach (var e in (data as JsonObject)?["attach"] as JsonArray ?? [])
        {
            if (e is JsonObject o && JsonRead.AsString(o["sid"]) == sid && JsonRead.Int(o["pid"]) is { } pid && alive(pid))
            {
                pids.Add(pid);
            }
        }

        return pids;
    }
}
