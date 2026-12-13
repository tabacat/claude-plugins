using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Aiflow.Server.Nodes;

/// <summary>
/// Rate limits of challenge, enroll and token: per client IP through the ASP.NET Core rate limiter, per
/// node id in the handlers (the node id is in the body). Fixed windows of one minute, so a node id taken
/// from an unverified body can block another node for one minute at most.
/// </summary>
public sealed class NodeRateLimits(TimeProvider time)
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public const string ChallengePolicy = "node-challenge";

    public const string EnrollPolicy = "node-enroll";

    public const string TokenPolicy = "node-token";

    /// <summary>Requests per client IP per window.</summary>
    public static readonly IReadOnlyDictionary<string, int> PerIp = new Dictionary<string, int>
    {
        [ChallengePolicy] = 30,
        [EnrollPolicy] = 10,
        [TokenPolicy] = 20,
    };

    /// <summary>Requests per node id per window.</summary>
    public static readonly IReadOnlyDictionary<string, int> PerNode = new Dictionary<string, int>
    {
        [ChallengePolicy] = 6,
        [EnrollPolicy] = 3,
        [TokenPolicy] = 6,
    };

    private const int MaxTrackedKeys = 50_000;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, (DateTimeOffset Start, int Count)> _windows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _audited = new(StringComparer.Ordinal);

    /// <summary>Counts a request of the node; <c>false</c> with the time to wait when over the limit.</summary>
    public bool TryAcquire(string policy, string nodeId, out TimeSpan retryAfter)
    {
        var now = time.GetUtcNow();
        var key = policy + "|" + nodeId;
        lock (_lock)
        {
            if (_windows.Count >= MaxTrackedKeys)
            {
                PurgeLocked(now);
            }

            if (!_windows.TryGetValue(key, out var window) || now - window.Start >= Window)
            {
                window = (now, 0);
            }

            if (window.Count >= PerNode[policy])
            {
                retryAfter = window.Start + Window - now;
                return false;
            }

            _windows[key] = (window.Start, window.Count + 1);
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    /// <summary>True for the first rejection of a partition in a window: only that one is audited.</summary>
    public bool ShouldAudit(string partition)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            if (_audited.TryGetValue(partition, out var at) && now - at < Window)
            {
                return false;
            }

            _audited[partition] = now;
            return true;
        }
    }

    /// <summary>Forgets finished windows.</summary>
    public void Purge()
    {
        lock (_lock)
        {
            PurgeLocked(time.GetUtcNow());
        }
    }

    private void PurgeLocked(DateTimeOffset now)
    {
        foreach (var (key, window) in _windows.ToList())
        {
            if (now - window.Start >= Window)
            {
                _windows.Remove(key);
            }
        }

        foreach (var (key, at) in _audited.ToList())
        {
            if (now - at >= Window)
            {
                _audited.Remove(key);
            }
        }
    }

    /// <summary>Client address after the forwarded headers; TestServer and unix sockets share the key "unknown".</summary>
    public static string ClientIp(HttpContext context) => Audit.AuditLog.IpOf(context) ?? "unknown";

    public static IResult Rejected(TimeSpan retryAfter, HttpContext context)
    {
        context.Response.Headers.RetryAfter = RetryAfterSeconds(retryAfter);
        return NodeProtocol.Error(StatusCodes.Status429TooManyRequests, "rate_limited", "Too many requests; retry later.");
    }

    private static string RetryAfterSeconds(TimeSpan retryAfter) =>
        Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

    /// <summary>Per-IP policies and the 429 answer of the rate limiter middleware.</summary>
    public static void Configure(RateLimiterOptions options)
    {
        foreach (var (policy, limit) in PerIp)
        {
            options.AddPolicy(policy, context => RateLimitPartition.GetFixedWindowLimiter(
                ClientIp(context),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = Window, QueueLimit = 0 }));
        }

        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = async (rejected, cancellationToken) =>
        {
            var context = rejected.HttpContext;
            var retryAfter = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var value) ? value : Window;
            var ip = ClientIp(context);
            var limits = context.RequestServices.GetRequiredService<NodeRateLimits>();
            if (limits.ShouldAudit("ip|" + context.Request.Path + "|" + ip))
            {
                var registry = context.RequestServices.GetRequiredService<NodeRegistry>();
                await registry.AuditAsync(
                    "node.rate_limited", "ip:" + ip, ip, new { path = context.Request.Path.Value, per = "ip" }, cancellationToken);
            }

            context.Response.Headers.RetryAfter = RetryAfterSeconds(retryAfter);
            await context.Response.WriteAsJsonAsync(
                new NodeProtocol.ErrorBody("rate_limited", "Too many requests; retry later."),
                NodeProtocol.Json,
                cancellationToken);
        };
    }
}
