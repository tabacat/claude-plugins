using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Actions;

namespace Aiflow.Service.Node;

/// <summary>
/// The files of the server node in <c>&lt;home&gt;/node/</c>: <c>key.pem</c>, <c>node.json</c>, <c>status.json</c>,
/// <c>passes.json</c>. The files of an earlier version are read as they are.
/// </summary>
public static class NodeFiles
{
    /// <summary>The states of the node.</summary>
    public static readonly IReadOnlyList<string> Statuses = ["not_joined", "pending", "approved", "revoked"];

    private static readonly Lock StatusLock = new();

    /// <summary>The folder <c>node/</c> of the aiflow home.</summary>
    public static string Dir() => Path.Combine(ServiceClient.Home(), "node");

    /// <summary>The private key of the node.</summary>
    public static string KeyPath() => FileOf("key.pem");

    /// <summary>A file of the node folder.</summary>
    public static string FileOf(string name) => Path.Combine(Dir(), name);

    /// <summary>The time now as <c>YYYY-MM-DDTHH:MM:SSZ</c>.</summary>
    public static string Zulu(TimeProvider clock) => RemoteState.Zulu(clock.GetUtcNow());

    /// <summary>Seconds since the epoch, or null when the value is not an ISO time.</summary>
    public static double? ParseZulu(JsonNode? text)
    {
        if (JsonRead.AsString(text) is not { Length: > 0 } s
            || !DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t))
        {
            return null;
        }

        return (t - DateTimeOffset.UnixEpoch).TotalSeconds;
    }

    /// <summary>Reads <c>node.json</c> with an origin and a node id, or null (the node never joined).</summary>
    public static JsonObject? LoadNode() =>
        AiflowJson.Read(FileOf("node.json")) is JsonObject data && JsonRead.Truthy(data["origin"]) && JsonRead.Truthy(data["node_id"])
            ? data
            : null;

    /// <summary>Reads <c>status.json</c>, or an empty object.</summary>
    public static JsonObject LoadStatus() => AiflowJson.Read(FileOf("status.json")) as JsonObject ?? [];

    /// <summary>Writes <paramref name="changes"/> into <c>status.json</c> under one lock of the process.</summary>
    public static JsonObject SaveStatus(JsonObject changes)
    {
        lock (StatusLock)
        {
            var data = LoadStatus();
            foreach (var (key, value) in changes)
            {
                data[key] = value?.DeepClone();
            }

            AiflowJson.Write(FileOf("status.json"), data);
            return data;
        }
    }

    /// <summary>Writes the last error of the link, its message cut to 500 characters.</summary>
    public static void RecordError(string message, TimeProvider clock) => SaveStatus(new JsonObject
    {
        ["last_error"] = new JsonObject { ["at"] = Zulu(clock), ["message"] = Cut(message, 500) },
    });

    /// <summary>The next sequence number of a snapshot; it always grows, also after a restart.</summary>
    public static long NextSeq(TimeProvider clock)
    {
        lock (StatusLock)
        {
            var data = LoadStatus();
            var seq = Math.Max((JsonRead.Int(JsonRead.Or(data["seq"], 0)) ?? 0) + 1, clock.GetUtcNow().ToUnixTimeMilliseconds());
            data["seq"] = seq;
            AiflowJson.Write(FileOf("status.json"), data);
            return seq;
        }
    }

    /// <summary>
    /// The loop of the service made one pass of a project: counted in <c>passes.json</c>. The count starts again for
    /// another process or another start time of the service.
    /// </summary>
    public static void RecordPass(string startedAt, TimeProvider clock)
    {
        var path = FileOf("passes.json");
        var pid = Environment.ProcessId;
        if (AiflowJson.Read(path) is not JsonObject data
            || JsonRead.Int(data["pid"]) != pid
            || JsonRead.AsString(data["started_at"]) != startedAt)
        {
            data = new JsonObject { ["passes"] = 0, ["started_at"] = startedAt, ["pid"] = pid };
        }

        data["passes"] = (JsonRead.Int(JsonRead.Or(data["passes"], 0)) ?? 0) + 1;
        data["last_pass_at"] = Zulu(clock);
        AiflowJson.Write(path, data);
    }

    /// <summary>
    /// An interval of the node from the environment in seconds (the tests shorten them), at least 0.05, at most
    /// <paramref name="cap"/>; empty or not a number: <paramref name="defaultValue"/>.
    /// </summary>
    public static double EnvSeconds(string name, double defaultValue, double? cap = null)
    {
        var text = Environment.GetEnvironmentVariable(name);
        var value = string.IsNullOrEmpty(text) ? defaultValue
            : double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && !double.IsNaN(v) ? v
            : defaultValue;
        value = Math.Max(value, 0.05);
        return cap is { } c ? Math.Min(value, c) : value;
    }

    /// <summary>An unchanged snapshot is sent again after this many seconds.</summary>
    public static double Heartbeat() => EnvSeconds("AIFLOW_NODE_HEARTBEAT", 60);

    /// <summary>A node that waits for approval asks for a token again after this many seconds.</summary>
    public static double PendingRetry() => EnvSeconds("AIFLOW_NODE_PENDING_RETRY", 60);

    /// <summary>The <c>wait</c> of the long poll of the commands, whole seconds up to 30.</summary>
    public static int PollWait() => Math.Max(0, (int)EnvSeconds("AIFLOW_NODE_WAIT", 25, cap: 30));

    /// <summary>The first pause after a failure; it doubles up to 60 s.</summary>
    public static double RetryStart() => EnvSeconds("AIFLOW_NODE_RETRY", 5);

    /// <summary>The first <paramref name="max"/> code points of the text (not UTF-16 units).</summary>
    public static string Cut(string text, int max)
    {
        var runes = text.EnumerateRunes().ToList();
        return runes.Count <= max ? text : string.Concat(runes.Take(max).Select(r => r.ToString()));
    }
}
