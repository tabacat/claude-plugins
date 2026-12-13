using System.Collections.Concurrent;

namespace Aiflow.Server.Nodes;

/// <summary>
/// One-time challenges in memory (protocol v1, section 4.2): bound to a node id, valid 60 seconds,
/// removed on the first use whatever the outcome. Single server instance only.
/// </summary>
public sealed class ChallengeStore(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    public const int MaxLive = 10_000;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public int Count => _entries.Count;

    /// <summary>Issues a challenge for the node, or returns <c>null</c> when the store is full.</summary>
    public (string Challenge, DateTimeOffset ExpiresAt)? Issue(string nodeId)
    {
        if (_entries.Count >= MaxLive)
        {
            Purge();
            if (_entries.Count >= MaxLive)
            {
                return null;
            }
        }

        var expiresAt = time.GetUtcNow() + Lifetime;
        while (true)
        {
            var challenge = NodeKey.NewSecret();
            if (_entries.TryAdd(challenge, new Entry(nodeId, expiresAt)))
            {
                return (challenge, expiresAt);
            }
        }
    }

    /// <summary>
    /// Removes the challenge and tells whether it was live and issued for this node. Only one caller can
    /// remove a given challenge, so concurrent reuse is impossible.
    /// </summary>
    public bool TryConsume(string challenge, string nodeId)
    {
        if (!_entries.TryRemove(challenge, out var entry))
        {
            return false;
        }

        return entry.NodeId == nodeId && time.GetUtcNow() < entry.ExpiresAt;
    }

    /// <summary>Drops expired challenges.</summary>
    public int Purge()
    {
        var now = time.GetUtcNow();
        var removed = 0;
        foreach (var (challenge, entry) in _entries)
        {
            if (entry.ExpiresAt <= now && _entries.TryRemove(challenge, out _))
            {
                removed++;
            }
        }

        return removed;
    }

    private sealed record Entry(string NodeId, DateTimeOffset ExpiresAt);
}
