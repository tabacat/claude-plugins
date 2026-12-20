using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Aiflow.Tools;

/// <summary>What the console shows about a Claude session: context share (percent), cost (dollars) and tokens. Unknown is null.</summary>
public sealed record SessionMeta(int? Context, double? Cost, long? Tokens);

/// <summary>
/// The numbers of one session parsed from its transcripts: the usage per model (as <c>Transcripts.Usage</c> gives
/// <c>models</c>), the model and the input of the last answer, and the tokens (input + output + cache write).
/// </summary>
public sealed record MeterTotals(JsonObject Models, string? LastModel, long LastInput, long Tokens);

/// <summary>A meter value read by the panel state: <paramref name="Stale"/> — the transcript files changed since the value (or there is none), a background compute is needed.</summary>
public sealed record MeterReading(SessionMeta Meta, bool Stale);

/// <summary>A computed session for the persistent store: the file key it was computed for and its totals (null: no usage).</summary>
public sealed record MeterRow(string Key, MeterTotals? Totals);

/// <summary>Where the deferred meter hands the sessions that need a compute (the background warmer of the service).</summary>
public interface IMeterQueue
{
    /// <summary>Asks for a background compute of <paramref name="sessionId"/>; <paramref name="active"/>: its task is not final (it goes first).</summary>
    void Enqueue(string sessionId, bool active);
}

/// <summary>
/// Context share, cost and tokens of one Claude session. The totals are cached per session by the list of its transcript
/// files with each file's write time and size: a poll of an unchanged transcript reads nothing.
/// Two modes. Synchronous (the default: the CLI, MCP and the single-project panel): a miss parses the transcript on the
/// spot. Deferred (the service, <see cref="Defer"/>): a read never parses; it returns the cached value, stale or none,
/// and the caller hands the session to <see cref="Queue"/>, whose thread calls <see cref="Refresh"/>.
/// </summary>
public static class SessionMeter
{
    /// <summary>The window of a <c>[1m]</c> model, tokens.</summary>
    public const long MillionWindow = 1_000_000;

    private static readonly ConcurrentDictionary<string, (string Key, MeterTotals? Totals)> Cache = new();

    private static readonly ConcurrentDictionary<string, long> Generations = new();

    private static long _generation;

    /// <summary>The background queue of the deferred mode; null: synchronous mode.</summary>
    public static IMeterQueue? Queue { get; private set; }

    /// <summary>Drops the cache and goes back to the synchronous mode (for tests).</summary>
    public static void Forget()
    {
        Cache.Clear();
        Generations.Clear();
        Queue = null;
    }

    /// <summary>Switches to the deferred mode with <paramref name="queue"/>; null: back to the synchronous mode.</summary>
    public static void Defer(IMeterQueue? queue) => Queue = queue;

    /// <summary>
    /// The generation of the cached value of <paramref name="sessionId"/>: it changes whenever that value changes (a
    /// compute, <see cref="Refresh"/>, <see cref="Seed"/>), and only then. The panel state keeps a built row of a finished
    /// task while the generations of its sessions stay the same; 0: no value was recorded.
    /// </summary>
    public static long Generation(string sessionId) => Generations.GetValueOrDefault(sessionId);

    /// <summary>
    /// A value of the persistent store: it stands in the cache until the files differ from <paramref name="key"/>. A
    /// value already in the cache is kept (it is newer).
    /// </summary>
    public static void Seed(string sessionId, string key, MeterTotals? totals)
    {
        if (Cache.TryAdd(sessionId, (key, totals)))
        {
            Bump(sessionId);
        }
    }

    /// <summary>
    /// The meta of a session. <paramref name="entryModel"/> is the model name of the session entry (may end in <c>[1m]</c>),
    /// <paramref name="launchWindow"/> the window the queue launched it with (0: none recorded).
    /// </summary>
    public static SessionMeta Measure(string sessionId, string? entryModel, long launchWindow,
        IReadOnlyDictionary<string, Price> prices, IReadOnlyDictionary<string, long> windows) =>
        Read(sessionId, entryModel, launchWindow, prices, windows).Meta;

    /// <summary>
    /// <see cref="Measure"/> with the staleness. In the synchronous mode a miss is computed here and is never stale; in
    /// the deferred mode nothing is parsed: the cached value (also of older files) or unknown, and stale when the files
    /// changed. A session without transcript files is unknown and not stale.
    /// </summary>
    public static MeterReading Read(string sessionId, string? entryModel, long launchWindow,
        IReadOnlyDictionary<string, Price> prices, IReadOnlyDictionary<string, long> windows)
    {
        var files = Transcripts.SessionFiles(sessionId);
        if (files.Count == 0)
        {
            return new MeterReading(new SessionMeta(null, null, null), false);
        }

        var key = Key(files);
        MeterTotals? totals;
        var stale = false;
        if (Cache.TryGetValue(sessionId, out var hit) && hit.Key == key)
        {
            totals = hit.Totals;
        }
        else if (Queue is not null)
        {
            totals = hit.Key is null ? null : hit.Totals; // the old value stays shown until the new one is computed
            stale = true;
        }
        else
        {
            totals = Compute(sessionId, files);
            Cache[sessionId] = (key, totals);
            Bump(sessionId);
        }

        return new MeterReading(Meta(totals, entryModel, launchWindow, prices, windows), stale);
    }

    /// <summary>
    /// The background compute: parses the session when its files differ from the cached key and caches the result.
    /// → the row to persist, null when nothing was parsed (the key is cached already, or no transcript files).
    /// </summary>
    public static MeterRow? Refresh(string sessionId)
    {
        var files = Transcripts.SessionFiles(sessionId);
        if (files.Count == 0)
        {
            return null;
        }

        var key = Key(files);
        if (Cache.TryGetValue(sessionId, out var hit) && hit.Key == key)
        {
            return null;
        }

        var totals = Compute(sessionId, files);
        Cache[sessionId] = (key, totals);
        Bump(sessionId);
        return new MeterRow(key, totals);
    }

    // a new generation from one counter of the process: a value never repeats, also after Forget
    private static void Bump(string sessionId) => Generations[sessionId] = Interlocked.Increment(ref _generation);

    private static SessionMeta Meta(MeterTotals? totals, string? entryModel, long launchWindow,
        IReadOnlyDictionary<string, Price> prices, IReadOnlyDictionary<string, long> windows)
    {
        if (totals is null)
        {
            return new SessionMeta(null, null, null);
        }

        double? cost = null;
        var (_, total, unknown) = Prices.Priced(totals.Models, prices);
        if (unknown.Count < totals.Models.Count)
        {
            cost = total;
        }

        int? context = null;
        if (totals.LastModel is not null && totals.LastInput > 0)
        {
            // the window of the launch wins: the session compacts by it, whatever the model can hold
            var launched = launchWindow > 0;
            long? window = launched ? launchWindow
                : (entryModel ?? string.Empty).EndsWith("[1m]", StringComparison.Ordinal) ? MillionWindow
                : Prices.ContextWindow(totals.LastModel, windows);
            if (window is { } w)
            {
                if (!launched && totals.LastInput > w)
                {
                    w = MillionWindow;
                }

                context = (int)Math.Min(100, Math.Round(100.0 * totals.LastInput / w, MidpointRounding.AwayFromZero));
            }
        }

        return new SessionMeta(context, cost, totals.Tokens);
    }

    // the files of the session with each one's write time and size: a stat per file, no read
    private static string Key(List<string> files) => string.Join("|", files.Select(f =>
    {
        var info = new FileInfo(f);
        return info.Exists ? $"{f}:{info.LastWriteTimeUtc.Ticks}:{info.Length}" : f + ":-";
    }));

    private static MeterTotals? Compute(string sessionId, List<string> files)
    {
        if (Sessions.HostedSessions.ToolOf(sessionId) is not null)
        {
            return Sessions.HostedSessions.Totals(sessionId); // a hosted session: the usage of its turns in the event log
        }

        if (Transcripts.Usage(sessionId) is not { } usage || usage["models"] is not JsonObject models || models.Count == 0)
        {
            return null;
        }

        var tokens = models.Select(p => p.Value as JsonObject).OfType<JsonObject>()
            .Sum(u => Usage.Int(u["input"]) + Usage.Int(u["output"]) + Usage.Int(u["cache_write"]));
        // the last answer of the main log written last gives the context
        string? lastModel = null;
        long lastInput = 0;
        var mains = files.Where(f => !f.Replace('\\', '/').Contains("/subagents/", StringComparison.Ordinal)).ToList();
        if (mains.Count > 0)
        {
            try
            {
                var main = mains.OrderBy(f => File.GetLastWriteTimeUtc(f)).Last();
                if (Transcripts.MessagesOf(main).LastOrDefault() is { Value: { } last })
                {
                    var u = Transcripts.MessageUsage(last.Usage);
                    lastModel = last.Model;
                    lastInput = Usage.Int(u["input"]) + Usage.Int(u["cache_read"]) + Usage.Int(u["cache_write"]);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        return new MeterTotals((JsonObject)models.DeepClone(), lastModel, lastInput, tokens);
    }
}
