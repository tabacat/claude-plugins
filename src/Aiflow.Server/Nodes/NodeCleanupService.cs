namespace Aiflow.Server.Nodes;

/// <summary>Every 5 minutes: deletes expired tokens and pending requests older than 24 h, drops expired challenges.</summary>
public sealed class NodeCleanupService(
    IServiceScopeFactory scopes,
    ChallengeStore challenges,
    NodeRateLimits limits,
    TimeProvider time,
    ILogger<NodeCleanupService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Node cleanup failed");
            }
        }
    }

    public async Task RunOnceAsync(CancellationToken ct = default)
    {
        challenges.Purge();
        limits.Purge();
        await using var scope = scopes.CreateAsyncScope();
        var (tokens, requests) = await scope.ServiceProvider.GetRequiredService<NodeRegistry>().CleanupAsync(ct);
        if (tokens > 0 || requests > 0)
        {
            logger.LogInformation("Node cleanup: {Tokens} expired tokens, {Requests} expired enrollment requests", tokens, requests);
        }
    }
}
