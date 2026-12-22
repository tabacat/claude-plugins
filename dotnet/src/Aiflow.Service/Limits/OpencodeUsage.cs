using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service.Limits;

/// <summary>
/// The opencode Go usage: <c>GET https://opencode.ai/inference/go/v1/usage</c> with the Bearer key. The body has
/// <c>usage.rolling</c> (5 h), <c>usage.weekly</c> and <c>usage.monthly</c>, each with <c>status</c>
/// (<c>ok</c>/<c>rate-limited</c>), <c>percent</c> (0..100) and <c>resetsAt</c> (ISO). 401: the key is refused;
/// 403: the key is not covered by Go. The key never goes into an error text.
/// </summary>
public static class OpencodeUsage
{
    public const string Url = "https://opencode.ai/inference/go/v1/usage";

    /// <summary>The request timeout.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A window whose 0 % reset lies within this span of fetch time + window length has not started yet.
    /// </summary>
    public static readonly TimeSpan NotStartedSlack = TimeSpan.FromMinutes(2);

    /// <summary>The provider without a key.</summary>
    public static ProviderData NoKey() => Of("no_data", LimitReasons.NoKey, null, []);

    /// <summary>
    /// Asks the usage. <paramref name="last"/>: the last result; an error keeps its windows with status
    /// <c>error</c>. A window that showed use at an earlier fetch of the same reset is not "not started" again.
    /// </summary>
    public static ProviderData Fetch(string key, HttpMessageHandler handler, DateTimeOffset now, ProviderData? last)
    {
        string body;
        try
        {
            using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout };
            using var request = new HttpRequestMessage(HttpMethod.Get, Url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = client.Send(request);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return Failed(LimitReasons.Unauthorized, now, last);
            }

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                return Failed(LimitReasons.NotCovered, now, last);
            }

            if (!response.IsSuccessStatusCode)
            {
                return Failed(LimitReasons.BadResponse, now, last);
            }

            using var reader = new StreamReader(response.Content.ReadAsStream());
            body = reader.ReadToEnd();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or OperationCanceledException)
        {
            return Failed(LimitReasons.Network, now, last);
        }

        return Parse(body, now, last) ?? Failed(LimitReasons.BadResponse, now, last);
    }

    /// <summary>The provider of a usage body; null when the body is not the usage.</summary>
    public static ProviderData? Parse(string body, DateTimeOffset now, ProviderData? last)
    {
        if (!AiflowJson.TryParse(body, out var node) || node?["usage"] is not JsonObject usage)
        {
            return null;
        }

        var windows = new List<LimitWindowData>();
        foreach (var (key, id) in new[] { ("rolling", "five_hour"), ("weekly", "week"), ("monthly", "month") })
        {
            if (usage[key] is not JsonObject w)
            {
                continue;
            }

            if (ClaudeSnapshot.Number(w["percent"]) is not { } percent)
            {
                return null;
            }

            var resets = Time.ParseIso(JsonRead.AsString(w["resetsAt"]));
            var limited = JsonRead.AsString(w["status"]) == "rate-limited";
            var notStarted = percent <= 0 && !limited && resets is { } r
                && (r - (now + LimitStates.Length(id, r))).Duration() <= NotStartedSlack
                && !UsedBefore(last, id, r);
            windows.Add(new LimitWindowData(id, percent, resets, limited, notStarted));
        }

        return windows.Count == 0 ? null : Of("ok", null, now, windows);
    }

    /// <summary>An earlier fetch of the same window and reset showed use: it has started even if it reads 0 now.</summary>
    private static bool UsedBefore(ProviderData? last, string id, DateTimeOffset resets) =>
        last?.Windows.Any(w => w.Id == id && w.ResetsAt == resets && w.UsedPercent > 0) == true;

    /// <summary>An error keeps the last windows and the time they were fetched.</summary>
    private static ProviderData Failed(string reason, DateTimeOffset now, ProviderData? last) =>
        Of("error", reason, last?.FetchedAt ?? now, last?.Windows ?? []);

    private static ProviderData Of(string status, string? reason, DateTimeOffset? at, IReadOnlyList<LimitWindowData> windows) =>
        new("opencode", "opencode", "Go", "opencode_api", status, reason, at, windows);
}
