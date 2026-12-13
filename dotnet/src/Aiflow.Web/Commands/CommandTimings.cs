namespace Aiflow.Server.Commands;

/// <summary>Timings of the command life cycle; one singleton, tests replace it to shorten the waits.</summary>
public sealed class CommandTimings
{
    /// <summary>A command not finished within this time becomes <c>expired</c>.</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>A delivered command without a result is delivered again after this time.</summary>
    public TimeSpan Redelivery { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How long <c>POST /api/action</c> waits for the result before it answers <c>202</c> (real time).</summary>
    public TimeSpan ActionWait { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The longest long-poll of <c>GET /node/v1/commands</c> (real time).</summary>
    public TimeSpan MaxPoll { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The long-poll when the node does not pass <c>wait</c>.</summary>
    public TimeSpan DefaultPoll { get; set; } = TimeSpan.FromSeconds(25);

    /// <summary>Final commands older than this are deleted by the cleanup service.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>A node seen within this time is online.</summary>
    public TimeSpan OnlineWindow { get; set; } = TimeSpan.FromSeconds(90);
}
