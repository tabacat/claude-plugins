using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The subscriptions that wait for the permission of the user (<c>&lt;home&gt;/limits/approval.json</c>): their use
/// reached a threshold of <c>limits_approval</c>, and no agent on them starts a new turn until the user allows it.
/// <code>
/// { holds: { &lt;provider&gt;: { at, windows: { &lt;window&gt;: { used_percent, threshold_percent, resets_at } } } },
///   allowed: { &lt;provider&gt;: { &lt;window&gt;: &lt;resets_at&gt; } } }
/// </code>
/// Only the service writes the file, the queue and the review processes read it. A window leaves the hold only by the
/// permission, when its threshold is switched off, or when the account has no limits any more (<see cref="Drop"/>): not by
/// its reset, by missing usage data or by a restart. A missing or a damaged file holds nothing; the next update of the service writes it again from the current usage.
/// </summary>
public static class LimitHolds
{
    /// <summary>Two reset times within this span are the same window.</summary>
    public static readonly TimeSpan SameWindow = TimeSpan.FromSeconds(60);

    /// <summary>The window states that have a use to compare: the window has started and has not reset.</summary>
    private static readonly string[] Live = ["ok", "pace", "high", "out"];

    /// <summary>The hold of one provider that started in this update, with the ids of its windows.</summary>
    public sealed record Started(string Provider, IReadOnlyList<string> Windows);

    /// <summary>What an update of the file did. <paramref name="Damaged"/>: the file could not be read and is written anew.</summary>
    public sealed record Change(IReadOnlyList<Started> New, bool Damaged);

    /// <summary><c>&lt;home&gt;/limits/approval.json</c>.</summary>
    public static string PathOf(string? home = null) => Path.Combine(home ?? AiflowPaths.Home(), "limits", "approval.json");

    /// <summary>The holds by provider (a copy); empty without a file.</summary>
    public static JsonObject Read(string? home = null) => Holds(AiflowJson.Read(PathOf(home)) as JsonObject);

    /// <summary>
    /// Compares the <c>limits</c> object of the service with the thresholds (<see cref="GlobalSettings.ReadApproval"/>):
    /// adds the windows that reached theirs and were not allowed for this reset, and drops those whose threshold is off.
    /// Takes the lock and writes only for a change. Throws <see cref="IOException"/> when the lock is busy.
    /// </summary>
    public static Change Update(JsonObject limits, JsonObject thresholds, DateTimeOffset now, string? home = null)
    {
        List<Started> Compare(JsonObject holds, JsonObject allowed)
        {
            Prune(allowed, now);
            foreach (var (provider, hold) in holds.ToList())
            {
                var windows = (JsonObject)hold!["windows"]!;
                foreach (var (window, _) in windows.ToList())
                {
                    if (Threshold(thresholds, provider, window) is null)
                    {
                        windows.Remove(window);
                    }
                }

                if (windows.Count == 0)
                {
                    holds.Remove(provider);
                }
            }

            var started = new List<Started>();
            foreach (var p in (limits["providers"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var provider = JsonRead.AsString(p["id"]) ?? string.Empty;
                var reached = (p["windows"] as JsonArray ?? []).OfType<JsonObject>()
                    .Where(w => Live.Contains(JsonRead.AsString(w["state"])) && JsonRead.AsString(w["resets_at"]) is not null);
                var added = new List<string>();
                var had = holds.ContainsKey(provider);
                foreach (var w in reached)
                {
                    var window = JsonRead.AsString(w["id"]) ?? string.Empty;
                    var resets = JsonRead.AsString(w["resets_at"])!;
                    var used = JsonRead.Float(w["used_percent"]) ?? 0;
                    if (Threshold(thresholds, provider, window) is not { } threshold || used < threshold
                        || Same(JsonRead.AsString((allowed[provider] as JsonObject)?[window]), resets))
                    {
                        continue;
                    }

                    if (holds[provider] is not JsonObject hold)
                    {
                        holds[provider] = hold = new JsonObject { ["at"] = Time.Iso(now), ["windows"] = new JsonObject() };
                    }

                    // the next window of a held one that is at the threshold too takes its place: the permission is for it
                    ((JsonObject)hold["windows"]!)[window] = new JsonObject
                    {
                        ["used_percent"] = used,
                        ["threshold_percent"] = threshold,
                        ["resets_at"] = resets,
                    };
                    added.Add(window);
                }

                if (!had && added.Count > 0)
                {
                    started.Add(new Started(provider, added));
                }
            }

            return started;
        }

        // most rounds change nothing: the lock is only for a write
        var file = AiflowJson.Read(PathOf(home)) as JsonObject;
        var (heldNow, allowedNow) = (Holds(file), Part(file, "allowed"));
        Compare(heldNow, allowedNow);
        return Differs(file, home, heldNow, allowedNow) ? Locked(home, Compare) : new Change([], false);
    }

    /// <summary>
    /// The permission of the user: lifts the named windows of the provider and remembers them until their reset. A window
    /// that is not named (it reached its threshold after the user looked) stays held. → the windows it lifted.
    /// </summary>
    public static IReadOnlyList<string> Allow(string provider, IEnumerable<string> windows, string? home = null)
    {
        var lifted = new List<string>();
        Locked(home, (holds, allowed) =>
        {
            if ((holds[provider] as JsonObject)?["windows"] is not JsonObject held)
            {
                return [];
            }

            foreach (var window in windows.Distinct())
            {
                if (held[window] is not JsonObject w)
                {
                    continue;
                }

                if (allowed[provider] is not JsonObject mine)
                {
                    allowed[provider] = mine = [];
                }

                mine[window] = w["resets_at"]?.DeepClone();
                held.Remove(window);
                lifted.Add(window);
            }

            if (held.Count == 0)
            {
                holds.Remove(provider);
            }

            return [];
        });
        return lifted;
    }

    /// <summary>The window was reset before its time: the permission for it is over. A hold of it stays.</summary>
    public static void Forget(string provider, string window, string? home = null)
    {
        if ((AiflowJson.Read(PathOf(home))?["allowed"]?[provider] as JsonObject)?.ContainsKey(window) != true)
        {
            return;
        }

        Locked(home, (_, allowed) =>
        {
            if (allowed[provider] is JsonObject mine && mine.Remove(window) && mine.Count == 0)
            {
                allowed.Remove(provider);
            }

            return [];
        });
    }

    /// <summary>
    /// The account behind the provider has no limits: its hold and its permissions go. → true when a hold was lifted.
    /// Throws <see cref="IOException"/> when the lock is busy.
    /// </summary>
    public static bool Drop(string provider, string? home = null)
    {
        var file = AiflowJson.Read(PathOf(home)) as JsonObject;
        if (Part(file, "holds")[provider] is null && Part(file, "allowed")[provider] is null)
        {
            return false;
        }

        var lifted = false;
        Locked(home, (holds, allowed) =>
        {
            lifted = holds.Remove(provider);
            allowed.Remove(provider);
            return [];
        });
        return lifted;
    }

    // one change of the file at a time, from the round of the service and from the button
    private static Change Locked(string? home, Func<JsonObject, JsonObject, List<Started>> change)
    {
        var path = PathOf(home);
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var gate = new FileLock(Path.Combine(dir, "approval.lock"), staleMinutes: 1);
        if (!gate.Acquire(10))
        {
            throw new IOException(Lang.L("пауза по лимиту занята, повторите", "the pause at the limit is busy, retry"));
        }

        try
        {
            var file = AiflowJson.Read(path) as JsonObject;
            var damaged = file is null && File.Exists(path);
            var (holds, allowed) = (Holds(file), Part(file, "allowed"));
            var started = change(holds, allowed);
            if (Differs(file, home, holds, allowed))
            {
                AiflowJson.Write(path, new JsonObject { ["holds"] = holds, ["allowed"] = allowed });
            }

            return new Change(started, damaged);
        }
        finally
        {
            gate.Release();
        }
    }

    // the file is not what it should be: another content, or damaged (then it is written also without a hold)
    private static bool Differs(JsonObject? file, string? home, JsonObject holds, JsonObject allowed) =>
        file is null
            ? holds.Count > 0 || allowed.Count > 0 || File.Exists(PathOf(home))
            : !JsonNode.DeepEquals(Holds(file), holds) || !JsonNode.DeepEquals(Part(file, "allowed"), allowed);

    // a permission whose window has reset says nothing any more
    private static void Prune(JsonObject allowed, DateTimeOffset now)
    {
        foreach (var (provider, node) in allowed.ToList())
        {
            var windows = node as JsonObject ?? [];
            foreach (var (window, resets) in windows.ToList())
            {
                if (Time.ParseIso(JsonRead.AsString(resets)) is not { } at || at + SameWindow <= now)
                {
                    windows.Remove(window);
                }
            }

            if (windows.Count == 0)
            {
                allowed.Remove(provider);
            }
        }
    }

    private static long? Threshold(JsonObject thresholds, string provider, string window) =>
        JsonRead.Int((thresholds[provider] as JsonObject)?[window]);

    private static bool Same(string? a, string? b) =>
        Time.ParseIso(a) is { } x && Time.ParseIso(b) is { } y && (x - y).Duration() <= SameWindow;

    // the holds of the file with at least one window; anything else in it is not a hold
    private static JsonObject Holds(JsonObject? file)
    {
        var holds = Part(file, "holds");
        foreach (var (provider, hold) in holds.ToList())
        {
            if ((hold as JsonObject)?["windows"] is not JsonObject { Count: > 0 })
            {
                holds.Remove(provider);
            }
        }

        return holds;
    }

    private static JsonObject Part(JsonObject? file, string key) => file?[key] is JsonObject part ? part.DeepClone().AsObject() : [];
}
