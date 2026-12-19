using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Aiflow.Tools;

/// <summary>What the console shows about a Claude session: context share (percent), cost (dollars) and tokens. Unknown is null.</summary>
public sealed record SessionMeta(int? Context, double? Cost, long? Tokens);

/// <summary>
/// Context share, cost and tokens of one Claude session. The totals are cached per session by the list of its transcript
/// files with each file's write time and size: a poll of an unchanged transcript reads nothing.
/// </summary>
public static class SessionMeter
{
    /// <summary>The window of a <c>[1m]</c> model, tokens.</summary>
    public const long MillionWindow = 1_000_000;

    private sealed record Totals(JsonObject Models, string? LastModel, long LastInput, long Tokens);

    private static readonly ConcurrentDictionary<string, (string Key, Totals? Totals)> Cache = new();

    /// <summary>Drops the cache (for tests).</summary>
    public static void Forget() => Cache.Clear();

    /// <summary>
    /// The meta of a session. <paramref name="entryModel"/> is the model name of the session entry (may end in <c>[1m]</c>),
    /// <paramref name="launchWindow"/> the window the queue launched it with (0: none recorded).
    /// </summary>
    public static SessionMeta Measure(string sessionId, string? entryModel, long launchWindow,
        IReadOnlyDictionary<string, Price> prices, IReadOnlyDictionary<string, long> windows)
    {
        var totals = Load(sessionId);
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
            long? window = (entryModel ?? string.Empty).EndsWith("[1m]", StringComparison.Ordinal) ? MillionWindow
                : launchWindow > 0 ? launchWindow
                : Prices.ContextWindow(totals.LastModel, windows);
            if (window is { } w)
            {
                if (totals.LastInput > w)
                {
                    w = MillionWindow;
                }

                context = (int)Math.Min(100, Math.Round(100.0 * totals.LastInput / w, MidpointRounding.AwayFromZero));
            }
        }

        return new SessionMeta(context, cost, totals.Tokens);
    }

    private static Totals? Load(string sessionId)
    {
        var files = Transcripts.SessionFiles(sessionId);
        if (files.Count == 0)
        {
            return null;
        }

        var key = string.Join("|", files.Select(f =>
        {
            var info = new FileInfo(f);
            return info.Exists ? $"{f}:{info.LastWriteTimeUtc.Ticks}:{info.Length}" : f + ":-";
        }));
        if (Cache.TryGetValue(sessionId, out var hit) && hit.Key == key)
        {
            return hit.Totals;
        }

        var totals = Compute(sessionId, files);
        Cache[sessionId] = (key, totals);
        return totals;
    }

    private static Totals? Compute(string sessionId, List<string> files)
    {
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

        return new Totals((JsonObject)models.DeepClone(), lastModel, lastInput, tokens);
    }
}
