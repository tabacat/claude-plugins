namespace Aiflow.Service.Limits;

/// <summary>One usage window as a source gave it, before the state is computed against the clock.</summary>
/// <param name="Id"><c>five_hour</c>, <c>week</c> or <c>month</c>.</param>
/// <param name="UsedPercent">The used share, 0..100.</param>
/// <param name="ResetsAt">When the window resets; null when the source has no time.</param>
/// <param name="RateLimited">The source says the limit is hit (opencode <c>status: "rate-limited"</c>).</param>
/// <param name="NotStarted">The window has not started yet (opencode: 0 % and a reset a whole window after the fetch).</param>
public sealed record LimitWindowData(string Id, double UsedPercent, DateTimeOffset? ResetsAt, bool RateLimited = false,
    bool NotStarted = false);

/// <summary>What one provider's source gave at its last read or fetch.</summary>
/// <param name="Id"><c>claude</c>, <c>opencode</c> or <c>codex</c>.</param>
/// <param name="Name">The name for a person.</param>
/// <param name="Plan">The plan name, null when the source does not tell it.</param>
/// <param name="Source"><c>claude_code</c> (the windows that the sessions saw), <c>claude_api</c> (the usage endpoint),
/// <c>opencode_api</c> or <c>codex_app_server</c> (<see cref="CodexUsage"/>).</param>
/// <param name="Status"><c>ok</c>, <c>no_data</c> or <c>error</c>.</param>
/// <param name="Reason">Why there are no fresh data (see <see cref="LimitReasons"/>), null with <c>ok</c>.</param>
/// <param name="FetchedAt">When the data were taken.</param>
/// <param name="Windows">The windows the source has; an absent window is <c>no_data</c>.</param>
/// <param name="Complete">The windows are all that the plan has: an absent one is left out, it is not <c>no_data</c>.</param>
public sealed record ProviderData(string Id, string Name, string? Plan, string Source, string Status, string? Reason,
    DateTimeOffset? FetchedAt, IReadOnlyList<LimitWindowData> Windows, bool Complete = false);

/// <summary>The <c>reason</c> values of a provider.</summary>
public static class LimitReasons
{
    public const string NoSnapshot = "no_snapshot";

    public const string NoSubscription = "no_subscription";

    public const string NoKey = "no_key";

    public const string Unauthorized = "unauthorized";

    public const string NotCovered = "not_covered";

    public const string Network = "network";

    public const string BadResponse = "bad_response";

    /// <summary>
    /// No usable Claude Code login on this machine (no credentials file, an expired token, 401/403); Codex: no account.
    /// </summary>
    public const string NoLogin = "no_login";

    /// <summary>Codex works with an account that is not ChatGPT (an API key): there is no subscription to limit it.</summary>
    public const string NoLimits = "no_limits";

    /// <summary>The provider in the settings of Codex tells no usage.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>The source answered 429: the service waits before it asks again.</summary>
    public const string RateLimited = "rate_limited";
}
