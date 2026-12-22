using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service.Limits;

/// <summary>
/// The Claude subscription usage, the source of <c>/usage</c> in Claude Code (undocumented):
/// <c>GET https://api.anthropic.com/api/oauth/usage</c> with the OAuth token of the Claude Code login of this machine
/// (<c>&lt;CLAUDE_CONFIG_DIR or ~/.claude&gt;/.credentials.json</c>, <c>claudeAiOauth.accessToken</c>). The body has
/// <c>five_hour</c> / <c>seven_day</c>, each null or <c>{utilization: 0..100, resets_at: ISO|null}</c>. The token is read
/// on each fetch, never written, stored, logged or put into an error text, and goes only to api.anthropic.com.
/// </summary>
public static class ClaudeUsage
{
    public const string Url = "https://api.anthropic.com/api/oauth/usage";

    /// <summary>
    /// The User-Agent of the request: the form of Claude Code itself (a bare client name is reported to get aggressive
    /// 429s). The installed version is not asked (that would start a process each time): a fixed recent one.
    /// </summary>
    public const string UserAgent = "claude-cli/2.1.0 (external, cli)";

    /// <summary>The request timeout.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>How the fetch ended.</summary>
    public enum Outcome
    {
        /// <summary>The usage came: <see cref="Answer.Windows"/>.</summary>
        Ok,

        /// <summary>No usable login: no credentials, an expired token, 401 or 403.</summary>
        NoLogin,

        /// <summary>429: <see cref="Answer.RetryAfter"/> when the answer gives a positive wait.</summary>
        RateLimited,

        /// <summary>Another failure: <see cref="Answer.Reason"/> is <c>network</c> or <c>bad_response</c>.</summary>
        Failed,
    }

    /// <summary>The result of one fetch.</summary>
    /// <param name="Outcome">How it ended.</param>
    /// <param name="Windows">The windows of an <see cref="Outcome.Ok"/> answer, else empty.</param>
    /// <param name="Reason">The <see cref="LimitReasons"/> value of a failure, null with <see cref="Outcome.Ok"/>.</param>
    /// <param name="RetryAfter">The positive <c>retry-after</c> of a 429, else null.</param>
    /// <param name="Status">The HTTP status of the answer, null without one (for the log).</param>
    public sealed record Answer(Outcome Outcome, IReadOnlyList<LimitWindowData> Windows, string? Reason, TimeSpan? RetryAfter,
        int? Status);

    /// <summary>The login of Claude Code: the access token and when it expires (null: unknown).</summary>
    public sealed record Login(string Token, DateTimeOffset? ExpiresAt)
    {
        /// <summary>Never the token: a record would print it.</summary>
        public override string ToString() => $"Login {{ ExpiresAt = {ExpiresAt} }}";
    }

    /// <summary>The Claude Code config folder: <c>CLAUDE_CONFIG_DIR</c>, else <c>~/.claude</c>.</summary>
    public static string ConfigDir(Func<string, string?> env) => env("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir
        ? dir
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    /// <summary><c>&lt;config&gt;/.credentials.json</c>.</summary>
    public static string CredentialsPath(string configDir) => Path.Combine(configDir, ".credentials.json");

    /// <summary>The login of the credentials file, or null: no file, unreadable, damaged, no token.</summary>
    public static Login? ReadLogin(string configDir)
    {
        try
        {
            var path = CredentialsPath(configDir);
            if (!File.Exists(path) || AiflowJson.Read(path) is not JsonObject file
                || file["claudeAiOauth"] is not JsonObject oauth
                || JsonRead.AsString(oauth["accessToken"]) is not { Length: > 0 } token)
            {
                return null;
            }

            DateTimeOffset? expires = null;
            if (ClaudeSnapshot.Number(oauth["expiresAt"]) is { } ms && double.IsFinite(ms) && ms is > 0 and < 253402300799000)
            {
                expires = DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
            }

            return new Login(token, expires);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or FormatException)
        {
            return null;
        }
    }

    /// <summary>Asks the usage with <paramref name="token"/>.</summary>
    public static Answer Fetch(string token, HttpMessageHandler handler)
    {
        string body;
        try
        {
            using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout };
            using var request = new HttpRequestMessage(HttpMethod.Get, Url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
            request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using var response = client.Send(request);
            var status = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new Answer(Outcome.NoLogin, [], LimitReasons.NoLogin, null, status);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new Answer(Outcome.RateLimited, [], LimitReasons.RateLimited, RetryAfter(response), status);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new Answer(Outcome.Failed, [], LimitReasons.BadResponse, null, status);
            }

            using var reader = new StreamReader(response.Content.ReadAsStream());
            body = reader.ReadToEnd();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or OperationCanceledException)
        {
            return new Answer(Outcome.Failed, [], LimitReasons.Network, null, null);
        }

        return Parse(body) is { } windows
            ? new Answer(Outcome.Ok, windows, null, null, 200)
            : new Answer(Outcome.Failed, [], LimitReasons.BadResponse, null, 200);
    }

    /// <summary>
    /// The windows of a usage body; null when the body is not the usage. A null window is left out; a window without
    /// <c>resets_at</c> has not started (it shows idle).
    /// </summary>
    public static IReadOnlyList<LimitWindowData>? Parse(string body)
    {
        if (!AiflowJson.TryParse(body, out var node) || node is not JsonObject usage
            || (!usage.ContainsKey("five_hour") && !usage.ContainsKey("seven_day")))
        {
            return null;
        }

        var windows = new List<LimitWindowData>();
        foreach (var (key, id) in new[] { ("five_hour", "five_hour"), ("seven_day", "week") })
        {
            if (usage[key] is null)
            {
                continue;
            }

            if (usage[key] is not JsonObject w || ClaudeSnapshot.Number(w["utilization"]) is not { } used || !double.IsFinite(used))
            {
                return null;
            }

            var resets = w["resets_at"] is null ? null : Time.ParseIso(JsonRead.AsString(w["resets_at"]));
            windows.Add(new LimitWindowData(id, used, resets));
        }

        return windows;
    }

    // a positive retry-after of the answer (seconds or a date); 0 or none: null
    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        var wait = header?.Delta ?? (header?.Date is { } at ? at - DateTimeOffset.UtcNow : null);
        return wait is { } w && w > TimeSpan.Zero ? w : null;
    }
}
