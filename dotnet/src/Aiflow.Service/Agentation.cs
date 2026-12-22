using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Service;

/// <summary>
/// The agentation source of <see cref="Events"/>. agentation is a toolbar of annotations in the browser and an MCP
/// server (<c>agentation-mcp server</c>) with an HTTP API and an SSE stream. Events come two ways, both give the same
/// aiflow events (a repeat is cut by the annotation's key):
/// <list type="bullet">
/// <item><see cref="Run"/>: the service follows the SSE stream of the agentation server: new annotations and the
/// human replies in their threads. The address is <c>url</c> of the source's settings, else the MCP configuration of
/// agentation (<c>--port</c> / <c>--http-url</c>, only of this machine), else <c>:4747</c>;</item>
/// <item><see cref="Webhook"/>: the webhooks of the toolbar and of the server on <c>POST /api/notify?source=agentation</c>
/// of the service. They work without the agentation server too.</item>
/// </list>
/// The task is found by the port of the page (<c>aiflow serve</c>) and by the annotation's <c>sourceFile</c> when it
/// is absolute. The agent answers in the annotation's thread with the agentation MCP tools.
/// </summary>
public static partial class Agentation
{
    /// <summary>The name of this source in the events, the settings and <c>?source=</c>.</summary>
    public const string Source = "agentation";

    /// <summary>The address of the server when neither the settings nor the MCP configuration names one.</summary>
    public const string DefaultUrl = "http://localhost:4747";

    /// <summary>The pause before the next connection to the stream.</summary>
    public const int RetrySeconds = 20;

    /// <summary>The longest wait for a line: the server pings every 30 s, a longer silence is a dead link.</summary>
    public const int ReadTimeoutSeconds = 90;

    /// <summary>
    /// How many seconds a webhook waits for the server's copy of the annotation: the toolbar sends the webhook and
    /// saves the annotation on the server at once.
    /// </summary>
    public const double WebhookWait = 4.0;

    /// <summary>How the session answers in the thread; the annotation id goes in place of <c>{0}</c>.</summary>
    public const string ReplyRules =
        "Answer in the thread of this annotation with the agentation MCP tools, not only in this chat: "
        + "agentation_reply(annotationId=\"{0}\") with what you changed and where to look, or with your question. "
        + "agentation_resolve when the user accepts the change; agentation_dismiss with a reason if you will not do it. "
        + "Do not start agentation_watch_annotations: aiflow brings new annotations and replies to you itself.";

    // no redirects: the only address is the one that was chosen
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    /// <summary>The port of the page's address (80 and 443 by the scheme); null when there is none.</summary>
    public static long? PagePort(string? url)
    {
        if (!Uri.TryCreate(url ?? string.Empty, UriKind.Absolute, out var u) || u.IsFile)
        {
            return null;
        }

        if (!u.IsDefaultPort)
        {
            return u.Port;
        }

        return u.Scheme switch
        {
            "http" => 80,
            "https" => 443,
            _ => null,
        };
    }

    /// <summary>
    /// The address of the agentation server from the MCP configuration: <c>.claude.json</c> of the Claude folder and of
    /// the home (common and project servers) and <c>.mcp.json</c> of the projects. A server started with
    /// <c>--port N</c> or <c>--http-url</c> does not listen on :4747. Only an address of this machine is used
    /// (<see cref="OfThisMachine"/>), a server with another one is skipped: a remote server is <c>url</c> of the
    /// source's settings. <paramref name="configFiles"/> replaces the two <c>.claude.json</c> files (tests).
    /// </summary>
    public static string DiscoverUrl(IEnumerable<string> roots, IEnumerable<string>? configFiles = null)
    {
        var files = configFiles?.ToList() ?? ClaudeJsonFiles();
        var servers = new List<JsonNode?>();
        foreach (var f in files)
        {
            var d = AiflowJson.Read(f) as JsonObject;
            servers.AddRange(Values(d?["mcpServers"]));
            foreach (var p in Values(d?["projects"]))
            {
                servers.AddRange(Values((p as JsonObject)?["mcpServers"]));
            }
        }

        foreach (var r in roots)
        {
            servers.AddRange(Values((AiflowJson.Read(Path.Combine(r, ".mcp.json")) as JsonObject)?["mcpServers"]));
        }

        var found = new List<string>();
        foreach (var s in servers.OfType<JsonObject>())
        {
            var args = new List<JsonNode?> { s["command"] };
            args.AddRange(JsonRead.Or(s["args"], null) as JsonArray ?? []);
            if (UrlFromArgs(args) is { Length: > 0 } u && OfThisMachine(u))
            {
                found.Add(u);
            }
        }

        return found.FirstOrDefault(u => u != DefaultUrl) ?? DefaultUrl;
    }

    /// <summary>What the session gets for a new annotation.</summary>
    public static string AnnotationText(JsonObject a, string pageUrl)
    {
        var aid = Or(a["id"], "?");
        var kind = Or(a["kind"], "feedback");
        var sb = new StringBuilder($"Annotation {aid} from agentation on {(pageUrl.Length > 0 ? pageUrl : "?")}");
        if (kind != "feedback")
        {
            sb.Append($" ({kind})");
        }

        var comment = Or(a["comment"], string.Empty).Trim();
        sb.Append(":\n\n").Append(comment.Length > 0 ? comment : "(no comment)").Append("\n\n");
        sb.Append(Line("Element", a["element"])).Append(Line("Path", a["elementPath"]))
            .Append(Line("Selected text", a["selectedText"])).Append(Line("React components", a["reactComponents"]))
            .Append(Line("Source file", a["sourceFile"])).Append(Line("Nearby text", a["nearbyText"]));
        if (kind != "feedback")
        {
            sb.Append("The structured data of this annotation: agentation_get_session with its session.\n");
        }

        return sb.Append('\n').Append(Rules(aid)).ToString();
    }

    /// <summary>What the session gets for a human reply in the thread of an annotation.</summary>
    public static string ReplyText(JsonObject a, JsonObject message)
    {
        var aid = Or(a["id"], "?");
        var comment = Or(a["comment"], string.Empty).Trim();
        return $"The user replied in the thread of agentation annotation {aid}"
            + (comment.Length > 0 ? $" (\"{Head(comment, 200)}\")" : string.Empty) + ":\n\n"
            + Or(message["content"], string.Empty).Trim() + "\n\n" + Rules(aid);
    }

    /// <summary>
    /// The key of an annotation. One annotation comes twice, by the toolbar's webhook with its id and from the server's
    /// SSE with another id. What they share is the toolbar's <c>timestamp</c>: the server keeps it.
    /// </summary>
    public static string AnnotationKey(JsonObject a) =>
        JsonRead.Truthy(a["timestamp"]) ? $"a:t{JsonRead.Str(a["timestamp"])}" : $"a:{JsonRead.Str(a["id"])}";

    /// <summary>The event of a pending annotation; null for one without an id or not pending.</summary>
    public static JsonObject? AnnotationEvent(JsonObject a, string pageUrl)
    {
        var status = a["status"];
        if (!JsonRead.Truthy(a["id"]) || !(status is null || JsonRead.AsString(status) == "pending"
                || (status is JsonValue sv && sv.GetValueKind() == JsonValueKind.Null)))
        {
            return null;
        }

        return new JsonObject
        {
            ["source"] = Source,
            ["key"] = AnnotationKey(a),
            ["aliases"] = new JsonArray($"a:{JsonRead.Str(a["id"])}"), // the key of 0.2.170–0.2.172
            ["text"] = AnnotationText(a, pageUrl),
            ["port"] = PagePort(pageUrl),
            ["path"] = SourcePath(a),
            ["created"] = a["timestamp"]?.DeepClone(),
        };
    }

    /// <summary>The event of a human reply in a thread; null for an agent's reply or one without an id.</summary>
    public static JsonObject? ReplyEvent(JsonObject a, JsonObject message, string pageUrl)
    {
        if (!JsonRead.Truthy(message["id"]) || JsonRead.AsString(message["role"]) != "human")
        {
            return null;
        }

        return new JsonObject
        {
            ["source"] = Source,
            ["key"] = $"m:{JsonRead.Str(message["id"])}",
            ["text"] = ReplyText(a, message),
            ["port"] = PagePort(pageUrl),
            ["path"] = SourcePath(a),
            ["created"] = message["timestamp"]?.DeepClone(),
        };
    }

    /// <summary>
    /// The events of a webhook of the toolbar (<c>{event, url, annotation | annotations}</c>) or of the server
    /// (<c>{sessionId, annotations, output}</c>: the "send to the agent" button). A change or removal of an annotation
    /// is not for the session. With the agentation server running the event takes the server's copy of the annotation
    /// (its id is what the agentation MCP needs); while the copy is not there yet, nothing: SSE brings it. Without the
    /// server, the event of the toolbar's data. <paramref name="getJson"/> reads a URL (tests).
    /// </summary>
    public static List<JsonObject> Webhook(JsonObject body, IReadOnlyDictionary<string, string>? query = null,
        Func<IReadOnlyList<string>>? roots = null, double wait = WebhookWait, Func<string, JsonNode?>? getJson = null)
    {
        var evt = body["event"];
        var url = JsonRead.Truthy(body["url"]) ? JsonRead.Str(body["url"])
            : query is not null && query.TryGetValue("url", out var q) ? q : string.Empty;
        var noEvent = evt is null || (evt is JsonValue ev && ev.GetValueKind() == JsonValueKind.Null);
        List<JsonObject> items;
        if (JsonRead.AsString(evt) == "annotation.add" && body["annotation"] is JsonObject one)
        {
            items = [one];
        }
        else if ((JsonRead.AsString(evt) == "submit" || noEvent) && body["annotations"] is JsonArray all)
        {
            items = [.. all.OfType<JsonObject>()];
        }
        else
        {
            return [];
        }

        var server = DiscoverUrl(roots is null ? [] : roots());
        var output = new List<JsonObject>();
        foreach (var item in items)
        {
            var a = item;
            if (IsNone(a["sessionId"]) && JsonRead.Truthy(a["timestamp"]))
            {
                // an annotation of the toolbar, not of the server
                var (reached, copy) = ServerCopy(server, a, wait, getJson ?? GetUrl);
                if (reached && copy is null)
                {
                    continue;
                }

                a = copy ?? a;
            }

            if (AnnotationEvent(a, url) is { } e)
            {
                output.Add(e);
            }
        }

        return output;
    }

    /// <summary>
    /// Follows the SSE stream of the agentation server until <paramref name="stop"/>. The address is
    /// <c>url</c> of <paramref name="cfg"/>, else <see cref="DiscoverUrl"/> of the projects, asked again at each connection.
    /// </summary>
    public static void Run(JsonObject cfg, Func<IReadOnlyList<string>> roots, Func<JsonObject, JsonObject> submit,
        Action<string> log, CancellationToken stop)
    {
        var url = cfg["url"];
        Func<string> urlOf = JsonRead.Truthy(url) ? () => JsonRead.Str(url) : () => DiscoverUrl(roots());
        new Watcher(urlOf, submit, log).Run(stop);
    }

    /// <summary>
    /// The server's copy of a toolbar annotation (the same <c>timestamp</c> and comment); it has the id that
    /// <c>agentation_reply</c> and <c>agentation_resolve</c> work with. (false, null): the server did not answer;
    /// (true, null): there is no copy.
    /// </summary>
    internal static (bool Reached, JsonObject? Copy) ServerCopy(string url, JsonObject a, double wait, Func<string, JsonNode?> getJson)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            JsonArray items;
            try
            {
                items = JsonRead.Or((JsonRead.Or(getJson(url + "/pending"), null) as JsonObject)?["annotations"], null) as JsonArray ?? [];
            }
            catch (Exception e) when (IsNetError(e))
            {
                return (false, null);
            }

            foreach (var x in items.OfType<JsonObject>())
            {
                if (SameValue(x["timestamp"], a["timestamp"]) && Or(x["comment"], string.Empty) == Or(a["comment"], string.Empty))
                {
                    return (true, x);
                }
            }

            if (watch.Elapsed.TotalSeconds >= wait)
            {
                return (true, null);
            }

            Thread.Sleep(500);
        }
    }

    /// <summary>A failure of the network or the answer (an error status, not JSON, a bad address, a timeout).</summary>
    internal static bool IsNetError(Exception e) =>
        e is IOException or HttpRequestException or JsonException or TaskCanceledException or InvalidOperationException
            or UriFormatException or ArgumentException or OperationCanceledException;

    /// <summary>The JSON of a URL, 5 s at most.</summary>
    internal static JsonNode? GetUrl(string url) => GetJson(url, TimeSpan.FromSeconds(5));

    internal static JsonNode? GetJson(string url, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var response = Http.GetAsync(url, cts.Token).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        var bytes = response.Content.ReadAsByteArrayAsync(cts.Token).GetAwaiter().GetResult();
        return AiflowJson.Parse(Encoding.UTF8.GetString(bytes));
    }

    /// <summary>The SSE stream of the server, read line by line; each read waits <see cref="ReadTimeoutSeconds"/> at most.</summary>
    internal static IEnumerable<string> StreamLines(string url, Action connected, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        cts.CancelAfter(TimeSpan.FromSeconds(ReadTimeoutSeconds));
        using var response = Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        using var stream = response.Content.ReadAsStreamAsync(cts.Token).GetAwaiter().GetResult();
        using var reader = new StreamReader(stream, new UTF8Encoding(false, false));
        connected();
        while (true)
        {
            cts.CancelAfter(TimeSpan.FromSeconds(ReadTimeoutSeconds));
            var line = reader.ReadLineAsync(cts.Token).AsTask().GetAwaiter().GetResult();
            if (line is null)
            {
                yield break;
            }

            yield return line;
        }
    }

    // the address of a server entry of the MCP configuration, or null when it is not agentation
    private static string? UrlFromArgs(List<JsonNode?> raw)
    {
        var args = raw.Select(JsonRead.Str).ToList();
        if (!args.Any(a => a.Contains("agentation-mcp", StringComparison.Ordinal)))
        {
            return null;
        }

        foreach (var flag in new[] { "--http-url", "--port" })
        {
            var i = args.IndexOf(flag);
            if (i >= 0 && i + 1 < args.Count)
            {
                var v = args[i + 1];
                return flag == "--http-url" ? v.TrimEnd('/') : $"http://localhost:{v}";
            }
        }

        return DefaultUrl;
    }

    // http or https, no user info, localhost or a loopback IP address: checked on the parsed address
    private static bool OfThisMachine(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
            && u.UserInfo.Length == 0 && Node.NodeHttp.Loopback(u.DnsSafeHost);

    private static List<string> ClaudeJsonFiles()
    {
        var files = new List<string>();
        if (Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir)
        {
            files.Add(Path.Combine(dir, ".claude.json"));
        }

        files.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json"));
        return files;
    }

    // the values of an object; none for anything else
    private static IEnumerable<JsonNode?> Values(JsonNode? node) =>
        JsonRead.Or(node, null) is JsonObject o ? o.Select(p => p.Value) : [];

    // "label: value\n" (400 characters at most), nothing for an empty value
    private static string Line(string label, JsonNode? value)
    {
        var v = Or(value, string.Empty).Trim();
        return v.Length > 0 ? $"{label}: {Head(v, 400)}\n" : string.Empty;
    }

    // the absolute path of sourceFile without :line[:column]; null for a relative one
    private static string? SourcePath(JsonObject a)
    {
        var f = LineColumn().Replace(Or(a["sourceFile"], string.Empty).Trim(), string.Empty);
        return f.Length > 0 && Path.IsPathFullyQualified(f) ? f : null;
    }

    private static string Rules(string aid) => string.Format(CultureInfo.InvariantCulture, ReplyRules, aid);

    // the value as text; the fallback when it is absent, empty, 0 or false
    private static string Or(JsonNode? node, string fallback) => JsonRead.Truthy(node) ? JsonRead.Str(node) : fallback;

    private static bool IsNone(JsonNode? node) => node is null || (node is JsonValue v && v.GetValueKind() == JsonValueKind.Null);

    // equal: numbers by value (1796218831653 and 1796218831653.0), the rest as JSON; absent and null are the same
    private static bool SameValue(JsonNode? x, JsonNode? y)
    {
        if (IsNone(x) || IsNone(y))
        {
            return IsNone(x) && IsNone(y);
        }

        if (x is JsonValue xv && y is JsonValue yv && xv.GetValueKind() == JsonValueKind.Number && yv.GetValueKind() == JsonValueKind.Number)
        {
            return JsonRead.Float(xv) == JsonRead.Float(yv);
        }

        return JsonNode.DeepEquals(x, y);
    }

    // the first n code points (a character outside the BMP is one, not two UTF-16 units)
    private static string Head(string s, int n)
    {
        if (s.Length <= n)
        {
            return s;
        }

        var sb = new StringBuilder();
        var count = 0;
        foreach (var rune in s.EnumerateRunes())
        {
            if (count++ == n)
            {
                break;
            }

            sb.Append(rune.ToString());
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"(:\d+){1,2}$")]
    private static partial Regex LineColumn();
}

/// <summary>
/// The subscription to the SSE stream of the agentation server. <see cref="Handle"/> turns one SSE event into aiflow
/// events (to <c>submit</c>).
/// </summary>
public sealed class Watcher
{
    private readonly Func<string> _urlOf;
    private readonly Func<JsonObject, JsonObject> _submit;
    private readonly Action<string> _log;
    private readonly Func<string, JsonNode?> _getJson;
    private readonly Dictionary<string, JsonObject> _sessions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unmatched = new(StringComparer.Ordinal);

    /// <param name="url">The address of the server, asked again at each connection.</param>
    /// <param name="submit">Delivers an event: <c>Events.Submit</c> of the service.</param>
    /// <param name="log">The log of the service.</param>
    /// <param name="getJson">Reads a path of the server API (tests); null: HTTP, 15 s at most.</param>
    public Watcher(Func<string> url, Func<JsonObject, JsonObject> submit, Action<string> log, Func<string, JsonNode?>? getJson = null)
    {
        _urlOf = url;
        Url = url().TrimEnd('/');
        _submit = submit;
        _log = log;
        _getJson = getJson ?? (path => Agentation.GetJson(Url + path, TimeSpan.FromSeconds(15)));
    }

    /// <summary>The address of the server, without the final <c>/</c>.</summary>
    public string Url { get; private set; }

    /// <summary>Handles one SSE event; true when it delivered a new event to a task.</summary>
    public bool Handle(JsonObject ev)
    {
        var kind = JsonRead.AsString(ev["type"]);
        var sidNode = ev["sessionId"];
        if (!JsonRead.Truthy(sidNode) || JsonRead.Or(ev["payload"], new JsonObject()) is not JsonObject p)
        {
            return false;
        }

        var sid = JsonRead.Str(sidNode);
        if (kind == "annotation.created")
        {
            return Send(sid, Agentation.AnnotationEvent(p, PageUrl(sid)));
        }

        if (kind == "thread.message" && JsonRead.AsString(p["role"]) == "human")
        {
            var annotations = JsonRead.Or(Session(sid, fresh: true)["annotations"], null) as JsonArray ?? [];
            var ann = annotations.OfType<JsonObject>().FirstOrDefault(a =>
                (JsonRead.Or(a["thread"], null) as JsonArray ?? []).OfType<JsonObject>()
                    .Any(m => JsonNode.DeepEquals(m["id"], p["id"])));
            return Send(sid, ann is null ? null : Agentation.ReplyEvent(ann, p, PageUrl(sid)));
        }

        return false;
    }

    /// <summary>One connection to the stream, until it ends or fails.</summary>
    public void Stream(CancellationToken stop)
    {
        Url = _urlOf().TrimEnd('/');
        var lines = Agentation.StreamLines(Url + "/events?agent=true", () =>
        {
            _log($"agentation: connected to {Url}");
            _unmatched.Clear();
        }, stop);
        foreach (var line in lines)
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                if (AiflowJson.Parse(line[6..]) is JsonObject ev)
                {
                    Handle(ev);
                }
            }
            catch (Exception e) when (Agentation.IsNetError(e))
            {
                _log($"agentation: event not handled: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Connects again <see cref="Agentation.RetrySeconds"/> after each end, until <paramref name="stop"/>.
    /// </summary>
    public void Run(CancellationToken stop)
    {
        var down = string.Empty;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                Stream(stop);
                down = string.Empty;
            }
            catch (Exception e) when (Agentation.IsNetError(e))
            {
                if (stop.IsCancellationRequested)
                {
                    return;
                }

                if (down != Url)
                {
                    _log($"agentation: {Url} unavailable ({e.Message}); retrying every {Agentation.RetrySeconds} s");
                    down = Url;
                }
            }

            stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(Agentation.RetrySeconds));
        }
    }

    private JsonObject Session(string sid, bool fresh = false)
    {
        if (fresh || !_sessions.ContainsKey(sid))
        {
            _sessions[sid] = JsonRead.Or(_getJson($"/sessions/{sid}"), null) as JsonObject ?? [];
        }

        return _sessions[sid];
    }

    private string PageUrl(string sid) => JsonRead.Truthy(Session(sid)["url"]) ? JsonRead.Str(Session(sid)["url"]) : string.Empty;

    private bool Send(string sid, JsonObject? ev)
    {
        if (ev is null)
        {
            return false;
        }

        var res = _submit(ev);
        var ok = JsonRead.Truthy(res["ok"]);
        var duplicate = JsonRead.Truthy(res["duplicate"]);
        if (ok && !duplicate)
        {
            var project = Path.GetFileName(Path.TrimEndingDirectorySeparator(JsonRead.Str(res["project"])));
            _log($"agentation: {JsonRead.Str(ev["key"])} → {project}/{JsonRead.Str(res["task"])}");
        }
        else if (!ok && _unmatched.Add(sid))
        {
            var page = Session(sid)["url"];
            _log($"agentation: {(JsonRead.Truthy(page) ? JsonRead.Str(page) : sid)}: {JsonRead.Str(res["error"])}; the annotation waits");
        }

        return ok && !duplicate;
    }
}
