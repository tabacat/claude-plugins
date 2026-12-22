using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Server.Nodes;
using Aiflow.Service.Actions;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Node;

/// <summary>The node client as the service sees it: a poke after a queue pass, and a stop.</summary>
public interface INodeClient
{
    /// <summary><c>poke</c>: a queue pass ended, the snapshot may have changed.</summary>
    void Poke();

    /// <summary><c>close</c>: stops the threads; a positive <paramref name="wait"/> waits for them.</summary>
    void Close(TimeSpan wait);
}

/// <summary>
/// <c>Client</c> of <c>aiflow_node.py</c>: the threads of the server node in the service. <c>node-state</c> sends the
/// snapshot of the projects (<see cref="RemoteState.State"/>) when it changed or the heartbeat is due;
/// <c>node-commands</c> long-polls the commands of the server, runs them as actions of the service and posts the
/// results (<c>seen.json</c> keeps them, so that a redelivered command is not run twice). Without <c>node.json</c>
/// the threads only wait for a join; a revoked or unknown node makes no requests until the node joins again.
/// The threads wait on events, never sleep, and never die: a failure is one log line and a retry with backoff.
/// </summary>
public sealed class NodeClient : INodeClient
{
    /// <summary><c>TOKEN_MARGIN</c>: the token is renewed when less than 10 minutes are left.</summary>
    public const double TokenMargin = 600;

    /// <summary><c>SEEN_MAX</c>: the results of commands kept in <c>seen.json</c>.</summary>
    public const int SeenMax = 1000;

    private readonly Func<IEnumerable<KeyValuePair<string, Store>>> _stores;
    private readonly Func<JsonObject, string, (int Status, JsonObject Body)> _run;
    private readonly Func<string, Store, JsonObject> _projectState;
    private readonly TimeProvider _clock;
    private readonly Action<string> _log;
    private readonly ManualResetEventSlim _stop = new();
    private readonly ManualResetEventSlim _changed = new();
    private readonly Lock _lock = new();
    private readonly Dictionary<string, string> _logged = new(StringComparer.Ordinal);
    private readonly List<Thread> _threads = [];
    private Ident? _ident;
    private string? _token;
    private double _tokenExp;
    private Ident? _blocked; // the ident the server gives no token to (revoked, unknown)
    private double _pendingUntil;
    private OrderedDictionary<string, JsonNode?> _seen;

    /// <param name="stores">The projects of the service by key.</param>
    /// <param name="run">The actions of the service: (body, origin) → (HTTP status, answer).</param>
    /// <param name="projectState">The state of one project for the snapshot.</param>
    /// <param name="clock">"Now" of the token, the snapshot and the retries.</param>
    /// <param name="log">One line of the service log (without the time stamp).</param>
    public NodeClient(Func<IEnumerable<KeyValuePair<string, Store>>> stores, Func<JsonObject, string, (int Status, JsonObject Body)> run,
        Func<string, Store, JsonObject> projectState, TimeProvider clock, Action<string> log)
    {
        _stores = stores;
        _run = run;
        _projectState = projectState;
        _clock = clock;
        _log = log;
        _seen = LoadSeen();
    }

    /// <summary>
    /// <c>start(wake)</c>: the client of a running service over its projects, its actions (they hurry the service) and
    /// its session cache, with its threads started.
    /// </summary>
    public static NodeClient ForHost(ServiceHost host)
    {
        var projects = new LocalProjects(() => host.State.Client.Projects(), host.Seams.Clock, sessions: host.Sessions,
            cache: host.StateCache, log: host.LogLine);
        var actions = PanelHost.ActionsOf(projects, host, null, host.Seams);
        return new NodeClient(projects.Stores, actions.Run, projects.ProjectState, host.Seams.Clock, host.LogLine).Start();
    }

    /// <summary><c>snapshot_hash</c>: SHA-256 of the snapshot without <c>now</c> (at any depth) and <c>seq</c>, keys sorted.</summary>
    public static string SnapshotHash(JsonNode? snapshot)
    {
        var text = Canonical(snapshot)?.ToJsonString() ?? "null";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <inheritdoc/>
    public void Poke() => _changed.Set();

    /// <summary>Starts the threads <c>node-state</c> and <c>node-commands</c>.</summary>
    public NodeClient Start()
    {
        _threads.Add(new Thread(StateLoop) { IsBackground = true, Name = "node-state" });
        _threads.Add(new Thread(CommandsLoop) { IsBackground = true, Name = "node-commands" });
        foreach (var thread in _threads)
        {
            thread.Start();
        }

        return this;
    }

    /// <inheritdoc/>
    public void Close(TimeSpan wait)
    {
        _stop.Set();
        _changed.Set();
        if (wait > TimeSpan.Zero)
        {
            foreach (var thread in _threads)
            {
                thread.Join(wait);
            }
        }
    }

    /// <summary><c>ready</c>: the ident of the node when the server may be called now, else null.</summary>
    public Ident? Ready()
    {
        var ident = CurrentIdent();
        lock (_lock)
        {
            return ident is null || ident == _blocked || Now() < _pendingUntil ? null : ident;
        }
    }

    /// <summary><c>execute</c>: one command of the server as an action of the service → <c>{ok, data, error}</c>.</summary>
    public JsonObject Execute(JsonObject cmd)
    {
        if (NodeFiles.ParseZulu(cmd["expires_at"]) is { } exp && exp < Now())
        {
            return new JsonObject { ["ok"] = false, ["data"] = null, ["error"] = "expired" };
        }

        if (JsonRead.AsString(cmd["action"]) is not { Length: > 0 } action)
        {
            return new JsonObject { ["ok"] = false, ["data"] = null, ["error"] = "bad_command" };
        }

        var body = new JsonObject
        {
            ["action"] = action,
            ["project"] = cmd["project"]?.DeepClone(),
            ["id"] = cmd["task"]?.DeepClone(),
            ["value"] = cmd["value"]?.DeepClone(),
            ["later"] = JsonRead.Truthy(cmd["later"]),
        };
        var issuedBy = JsonRead.Truthy(cmd["issued_by"]) ? JsonRead.Str(cmd["issued_by"]) : "?";
        int code;
        JsonObject data;
        try
        {
            (code, data) = _run(body, ActionTexts.RemotePrefix + issuedBy);
        }
        catch (Exception e)
        {
            // a failed action is an answer to the server, not the end of the thread
            (code, data) = (500, new JsonObject { ["error"] = e.Message is { Length: > 0 } m ? m : e.GetType().Name });
        }

        if (code == 200)
        {
            return new JsonObject { ["ok"] = true, ["data"] = data, ["error"] = null };
        }

        var error = JsonRead.Truthy(data["error"]) ? JsonRead.Str(data["error"]) : $"HTTP {code}";
        return new JsonObject { ["ok"] = false, ["data"] = data, ["error"] = error };
    }

    private static JsonNode? Canonical(JsonNode? value) => value switch
    {
        JsonObject o => new JsonObject(o.Where(kv => kv.Key is not ("now" or "seq"))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => KeyValuePair.Create(kv.Key, Canonical(kv.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Canonical)]),
        _ => value?.DeepClone(),
    };

    private double Now() => _clock.GetUtcNow().ToUnixTimeMilliseconds() / 1000.0;

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds));

    private Ident? CurrentIdent()
    {
        var node = NodeFiles.LoadNode();
        var ident = node is null
            ? null
            : new Ident(JsonRead.Str(node["origin"]), JsonRead.Str(node["node_id"]), JsonRead.Truthy(node["joined_at"]) ? JsonRead.Str(node["joined_at"]) : null);
        lock (_lock)
        {
            if (ident != _ident)
            {
                (_ident, _token, _tokenExp, _pendingUntil) = (ident, null, 0, 0);
                var status = NodeFiles.LoadStatus();
                _blocked = ident is not null && JsonRead.AsString(status["node_id"]) == ident.NodeId
                    && JsonRead.AsString(status["status"]) is "revoked" or "not_joined"
                    ? ident
                    : null;
                _changed.Set();
            }
        }

        return ident;
    }

    private void LogOnce(string where, string text)
    {
        lock (_logged)
        {
            if (_logged.TryGetValue(where, out var last) && last == text)
            {
                return;
            }

            _logged[where] = text;
        }

        Try(() => _log($"node: {where}: {text}"));
    }

    private void Fail(string where, Exception e)
    {
        var text = e.Message is { Length: > 0 } m ? m : e.GetType().Name;
        Try(() => NodeFiles.RecordError(text, _clock));
        LogOnce(where, text);
    }

    private void Ok(string where)
    {
        lock (_logged)
        {
            _logged.Remove(where);
        }

        NodeFiles.SaveStatus(new JsonObject { ["last_ok_at"] = NodeFiles.Zulu(_clock) });
    }

    private static void Try(Action write)
    {
        try
        {
            write();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // the status file and the log are reports: a failed write never stops the thread
        }
    }

    /// <summary>
    /// <c>get_token</c>: the cached token, a new one when less than <see cref="TokenMargin"/> is left or
    /// <paramref name="force"/>. A server that gives none (pending, revoked, unknown node) records the status and throws.
    /// </summary>
    public string GetToken(Ident ident, bool force = false)
    {
        lock (_lock)
        {
            if (!force && _token is not null && Now() < _tokenExp - TokenMargin)
            {
                return _token;
            }

            var (code, data) = NodeHttp.Request("POST", ident.Origin, "/node/v1/challenge", new JsonObject { ["node_id"] = ident.NodeId });
            if (code != 200 || data is not JsonObject c || !JsonRead.Truthy(c["challenge"]))
            {
                throw new AiflowError(NodeHttp.ErrorText(code, data));
            }

            var challenge = JsonRead.Str(c["challenge"]);
            (code, data) = NodeHttp.Request("POST", ident.Origin, "/node/v1/token", new JsonObject
            {
                ["node_id"] = ident.NodeId,
                ["challenge"] = challenge,
                ["signature"] = NodeIdentity.Sign(NodeKey.SigningString(NodeKey.PurposeToken, ident.Origin, ident.NodeId, challenge)),
            });
            var answer = data as JsonObject ?? [];
            if (code == 200 && JsonRead.Truthy(answer["token"]))
            {
                var now = Now();
                _token = JsonRead.Str(answer["token"]);
                _tokenExp = Math.Min(NodeFiles.ParseZulu(answer["expires_at"]) ?? now + 3600, now + 3600);
                NodeFiles.SaveStatus(new JsonObject { ["node_id"] = ident.NodeId, ["status"] = "approved", ["last_ok_at"] = NodeFiles.Zulu(_clock) });
                return _token;
            }

            var status = JsonRead.AsString(answer["status"]);
            if (code == 403 && status is "pending" or "revoked")
            {
                NodeFiles.SaveStatus(new JsonObject { ["node_id"] = ident.NodeId, ["status"] = status });
                if (status == "pending")
                {
                    _pendingUntil = Now() + NodeFiles.PendingRetry();
                }
                else
                {
                    _blocked = ident;
                    NodeFiles.RecordError(L("сервер отозвал ноду: нужен новый aiflow node join",
                        "the server revoked the node: a new aiflow node join is needed"), _clock);
                }

                throw new BlockedException(status);
            }

            if (code == 401 && JsonRead.AsString(answer["error"]) == "unknown_node")
            {
                _blocked = ident;
                NodeFiles.SaveStatus(new JsonObject { ["node_id"] = ident.NodeId, ["status"] = "not_joined" });
                NodeFiles.RecordError(L("сервер не знает эту ноду: войдите снова — aiflow node join",
                    "the server does not know this node: join again with aiflow node join"), _clock);
                throw new BlockedException("not_joined");
            }

            throw new AiflowError(NodeHttp.ErrorText(code, data));
        }
    }

    /// <summary><c>authed</c>: a request with the token; a 401 gets one new token and one retry.</summary>
    public (int Code, JsonNode? Data) Authed(Ident ident, string method, string path, JsonNode? body = null,
        bool compress = false, double timeout = 30)
    {
        var token = GetToken(ident);
        var (code, data) = NodeHttp.Request(method, ident.Origin, path, body, token, compress, timeout);
        if (code == 401)
        {
            // the token was revoked or ended early: once more with a new one
            token = GetToken(ident, force: true);
            (code, data) = NodeHttp.Request(method, ident.Origin, path, body, token, compress, timeout);
        }

        return (code, data);
    }

    /// <summary><c>snapshot</c>: the state of the projects for the server.</summary>
    public JsonObject Snapshot(long seq = 0) => RemoteState.State(_stores(), _projectState, seq, _clock);

    private void StateLoop()
    {
        string? lastHash = null;
        double lastSent = 0, retryAt = 0, backoff = NodeFiles.RetryStart();
        var dirty = true;
        while (!_stop.IsSet)
        {
            if (_changed.IsSet)
            {
                _changed.Reset();
                dirty = true;
            }

            var ident = Ready();
            var now = Now();
            if (ident is null || now < retryAt)
            {
                _changed.Wait(Seconds(ident is null ? 2.0 : Math.Min(2.0, retryAt - now)));
                continue;
            }

            var heartbeat = NodeFiles.Heartbeat();
            var due = now - lastSent >= heartbeat;
            if (!dirty && !due)
            {
                _changed.Wait(Seconds(Math.Min(2.0, lastSent + heartbeat - now)));
                continue;
            }

            try
            {
                var snap = Snapshot();
                var hash = SnapshotHash(snap);
                if (hash == lastHash && !due)
                {
                    dirty = false;
                    continue;
                }

                snap["seq"] = NodeFiles.NextSeq(_clock);
                var (code, data) = Authed(ident, "PUT", "/node/v1/state", snap, compress: true);
                if (code is not (200 or 202 or 204))
                {
                    throw new AiflowError(NodeHttp.ErrorText(code, data));
                }

                (lastHash, lastSent, dirty, backoff) = (hash, Now(), false, NodeFiles.RetryStart());
                NodeFiles.SaveStatus(new JsonObject { ["last_state_at"] = NodeFiles.Zulu(_clock) });
                Ok("state");
            }
            catch (BlockedException)
            {
            }
            catch (Exception e)
            {
                // the thread never dies: the network, the server, a broken project
                Fail("state", e);
                (retryAt, backoff) = (Now() + backoff, Math.Min(backoff * 2, 60));
            }
        }
    }

    private OrderedDictionary<string, JsonNode?> LoadSeen()
    {
        var path = NodeFiles.FileOf("seen.json");
        var seen = new OrderedDictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (!File.Exists(path))
        {
            return seen;
        }

        try
        {
            if (AiflowJson.Parse(File.ReadAllText(path, Encoding.UTF8)) is not JsonObject data || data["results"] is not JsonArray results)
            {
                throw new FormatException("'results'");
            }

            foreach (var item in results)
            {
                if (item is not JsonArray { Count: 2 } pair)
                {
                    throw new FormatException(L("ожидалась пара [id, ответ]", "a pair [id, result] was expected"));
                }

                seen[JsonRead.Str(pair[0])] = pair[1]?.DeepClone();
            }

            return seen;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException
            or ArgumentException or InvalidOperationException)
        {
            _log("node: " + L($"seen.json испорчен, начинаю с пустого: {e.Message}", $"seen.json is corrupt, starting empty: {e.Message}"));
            return new OrderedDictionary<string, JsonNode?>(StringComparer.Ordinal);
        }
    }

    /// <summary>The results of the commands answered so far, by command id, oldest first.</summary>
    public IReadOnlyList<KeyValuePair<string, JsonNode?>> Seen => [.. _seen];

    /// <summary>Remembers the result of a command and writes <c>seen.json</c> (the last <see cref="SeenMax"/>).</summary>
    public void Remember(string id, JsonNode? result)
    {
        _seen[id] = result;
        SaveSeen();
    }

    private void SaveSeen()
    {
        while (_seen.Count > SeenMax)
        {
            _seen.RemoveAt(0);
        }

        var results = new JsonArray();
        foreach (var (id, result) in _seen)
        {
            results.Add(new JsonArray(id, result?.DeepClone()));
        }

        AiflowJson.Write(NodeFiles.FileOf("seen.json"), new JsonObject { ["results"] = results });
    }

    private void Handle(Ident ident, JsonNode? item)
    {
        if (item is not JsonObject cmd || !JsonRead.Truthy(cmd["id"]))
        {
            return;
        }

        var id = JsonRead.Str(cmd["id"]);
        if (!_seen.TryGetValue(id, out var result) || result is null)
        {
            // a redelivery gets the stored result and is not run again
            result = Execute(cmd);
            Remember(id, result);
        }

        // cleaned here, not in Execute: a result stored by an earlier version goes out by the same rule
        var clean = RemoteState.Sanitize(result, _stores().Select(s => s.Value.Root));
        var (code, data) = Authed(ident, "POST", $"/node/v1/commands/{id}/result", clean);
        if (code is not (200 or 202 or 204))
        {
            throw new AiflowError(NodeHttp.ErrorText(code, data));
        }
    }

    private void CommandsLoop()
    {
        double retryAt = 0, backoff = NodeFiles.RetryStart();
        while (!_stop.IsSet)
        {
            var ident = Ready();
            if (ident is null)
            {
                // not joined, waiting for approval or revoked: look again every 2 s
                _stop.Wait(TimeSpan.FromSeconds(2));
                continue;
            }

            if (Now() < retryAt)
            {
                _stop.Wait(Seconds(Math.Min(2.0, Math.Max(0.05, retryAt - Now()))));
                continue;
            }

            try
            {
                var wait = NodeFiles.PollWait();
                var (code, data) = Authed(ident, "GET", $"/node/v1/commands?wait={wait}", timeout: wait + 15);
                if (code == 200)
                {
                    if ((data as JsonObject)?["commands"] is JsonArray commands)
                    {
                        foreach (var cmd in commands.ToList())
                        {
                            Handle(ident, cmd);
                        }
                    }
                }
                else if (code != 204)
                {
                    throw new AiflowError(NodeHttp.ErrorText(code, data));
                }

                backoff = NodeFiles.RetryStart();
                Ok("commands");
            }
            catch (BlockedException)
            {
            }
            catch (Exception e)
            {
                Fail("commands", e);
                (retryAt, backoff) = (Now() + backoff, Math.Min(backoff * 2, 60));
            }
        }
    }

    /// <summary>The node as <c>node.json</c> names it: the server, the node id and the time of the join.</summary>
    public sealed record Ident(string Origin, string NodeId, string? JoinedAt);

    /// <summary><c>Blocked</c>: the server gives no token (pending, revoked, unknown node).</summary>
    public sealed class BlockedException(string status) : Exception(status)
    {
        public string Status { get; } = status;
    }
}
