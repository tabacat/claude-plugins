using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Server.Nodes;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Node;

/// <summary>The <c>node</c> of <c>/api/state</c> of every local panel: <see cref="NodeCli.PanelInfo"/>.</summary>
public sealed class PanelNode : IPanelNode
{
    public JsonNode? Info() => NodeCli.PanelInfo();
}

/// <summary>The result of <see cref="NodeCli.Enroll"/>: <c>{code, status, node_id, fingerprint, origin, message}</c>.</summary>
public sealed record EnrollResult(int Code, string Status, string NodeId, string Fingerprint, string Origin, string Message);

/// <summary>
/// <c>aiflow node join|status|leave</c> and the link of this machine to the server for the panel (<c>enroll</c>,
/// <c>join</c>, <c>leave</c>, <c>status</c>, <c>STATUS_TEXT</c>, <c>_failing</c>, <c>status_line</c>,
/// <c>state_text</c>, <c>panel_info</c>, <c>cli</c> of <c>aiflow_node.py</c>; <c>_node_view</c> of
/// <c>aiflow_actions.py</c>).
/// </summary>
public static class NodeCli
{
    /// <summary><c>STATUS_TEXT</c>: (ru, en) of each state.</summary>
    public static readonly IReadOnlyDictionary<string, (string Ru, string En)> StatusText =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["not_joined"] = ("не в сервере: aiflow node join <адрес>", "not joined: aiflow node join <origin>"),
            ["pending"] = ("ждёт одобрения", "waits for approval"),
            ["approved"] = ("подключена", "connected"),
            ["revoked"] = ("отозвана сервером", "revoked by the server"),
        };

    /// <summary>
    /// <c>enroll</c>: joins the server without output. Code 0: the node waits for approval or is approved; 3: revoked;
    /// 2: another refusal of the server. A bad address or an unreachable server throws <see cref="AiflowError"/>.
    /// <paramref name="announce"/> gets the node id and the fingerprint as soon as the key is ready, before any request.
    /// </summary>
    public static EnrollResult Enroll(
        string? origin, string? name, bool fresh, TimeProvider clock, Action<string, string>? announce = null)
    {
        origin = NodeHttp.NormalizeOrigin(origin);
        name = DefaultName(name);
        Directory.CreateDirectory(NodeFiles.Dir());
        var nid = NodeIdentity.KeyId();
        var st = NodeFiles.LoadStatus();
        if (fresh || nid is null || (JsonRead.AsString(st["status"]) == "revoked" && JsonRead.AsString(st["node_id"]) == nid))
        {
            // the server revoked this key: it cannot join with it again
            NodeIdentity.NewKey();
            nid = NodeIdentity.KeyId();
        }

        if (string.IsNullOrEmpty(nid))
        {
            throw new AiflowError(L("ключ ноды не создан", "the node key was not made"));
        }

        var fp = NodeIdentity.Fingerprint(nid);
        announce?.Invoke(nid, fp);
        int code;
        JsonNode? data;
        try
        {
            (code, data) = NodeHttp.Request("POST", origin, "/node/v1/challenge", new JsonObject { ["node_id"] = nid });
            if (code != 200 || data is not JsonObject answer || !JsonRead.Truthy(answer["challenge"]))
            {
                throw new AiflowError(NodeHttp.ErrorText(code, data));
            }

            var challenge = JsonRead.Str(answer["challenge"]);
            (code, data) = NodeHttp.Request("POST", origin, "/node/v1/enroll", new JsonObject
            {
                ["public_key"] = NodeIdentity.PublicPem(),
                ["name"] = name,
                ["plugin_version"] = BuildInfo.Version,
                ["challenge"] = challenge,
                ["signature"] = NodeIdentity.Sign(NodeKey.SigningString(NodeKey.PurposeEnroll, origin, nid, challenge)),
            });
        }
        catch (NetError e)
        {
            throw new AiflowError(L($"сервер {origin} недоступен: {e.Message}", $"server {origin} is unreachable: {e.Message}"));
        }

        var status = code switch
        {
            202 => "pending",
            409 => "approved",
            403 when data is JsonObject o && JsonRead.AsString(o["status"]) is { } s && NodeFiles.Statuses.Contains(s) => s,
            _ => null,
        };
        if (code is 202 or 409)
        {
            var prev = NodeFiles.LoadStatus();
            AiflowJson.Write(NodeFiles.FileOf("node.json"), new JsonObject
            {
                ["origin"] = origin,
                ["name"] = name,
                ["node_id"] = nid,
                ["joined_at"] = NodeFiles.Zulu(clock),
            });
            NodeFiles.SaveStatus(new JsonObject
            {
                ["node_id"] = nid,
                ["status"] = status,
                ["last_ok_at"] = NodeFiles.Zulu(clock),
                ["last_error"] = null,
                ["last_state_at"] = JsonRead.AsString(prev["node_id"]) == nid ? prev["last_state_at"]?.DeepClone() : null,
                ["seq"] = JsonRead.Int(JsonRead.Or(prev["seq"], 0)) ?? 0,
            });
            return new EnrollResult(0, status!, nid, fp, origin, status == "pending"
                ? L("нода ждёт одобрения на сервере", "the node waits for approval on the server")
                : L("нода уже одобрена на сервере", "the node is already approved"));
        }

        if (status == "revoked")
        {
            NodeFiles.SaveStatus(new JsonObject
            {
                ["node_id"] = nid,
                ["status"] = "revoked",
                ["last_error"] = new JsonObject { ["at"] = NodeFiles.Zulu(clock), ["message"] = "revoked" },
            });
            return new EnrollResult(3, "revoked", nid, fp, origin,
                L("сервер отозвал эту ноду; следующий join создаст новый ключ", "the server revoked this node; the next join makes a new key"));
        }

        return new EnrollResult(2, "failed", nid, fp, origin, L("вход не выполнен: ", "join failed: ") + NodeHttp.ErrorText(code, data));
    }

    /// <summary><c>join</c>: <see cref="Enroll"/> that prints the node id, the fingerprint and the result.</summary>
    public static int Join(string? origin, string? name, bool fresh, TextWriter stdout, TextWriter stderr, TimeProvider clock)
    {
        var r = Enroll(origin, name, fresh, clock, (nid, fp) =>
        {
            stdout.Write($"node_id: {nid}\n");
            stdout.Write($"fingerprint: {fp}\n");
        });
        (r.Code != 0 ? stderr : stdout).Write(r.Message + "\n");
        return r.Code;
    }

    /// <summary><c>leave</c>: deletes the key, <c>node.json</c> and <c>status.json</c>.</summary>
    public static int Leave(bool quiet, TextWriter? stdout = null)
    {
        foreach (var file in new[] { NodeFiles.KeyPath(), NodeFiles.FileOf("node.json"), NodeFiles.FileOf("status.json") })
        {
            // unlink(missing_ok=True): no node folder is no error either
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        if (!quiet)
        {
            stdout?.Write(L("нода вышла из сервера: ключ и настройки удалены", "the node left the server: the key and settings are removed") + "\n");
        }

        return 0;
    }

    /// <summary>
    /// <c>status</c>: <c>{node_id, origin, name, status, last_ok_at, last_error, last_state_at, seq, last_pass_at,
    /// passes, service_running}</c>.
    /// </summary>
    public static JsonObject Status()
    {
        var node = NodeFiles.LoadNode();
        var st = NodeFiles.LoadStatus();
        var passes = AiflowJson.Read(NodeFiles.FileOf("passes.json")) as JsonObject ?? [];
        var state = "not_joined";
        if (node is not null)
        {
            state = JsonRead.AsString(st["node_id"]) == JsonRead.AsString(node["node_id"]) && JsonRead.AsString(st["status"]) is { } s
                && NodeFiles.Statuses.Contains(s)
                ? s
                : "pending";
        }

        bool running;
        try
        {
            running = ServiceState.Info() is not null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // a broken lock does not hide the status
            running = false;
        }

        return new JsonObject
        {
            ["node_id"] = node?["node_id"]?.DeepClone(),
            ["origin"] = node?["origin"]?.DeepClone(),
            ["name"] = node?["name"]?.DeepClone(),
            ["status"] = state,
            ["last_ok_at"] = st["last_ok_at"]?.DeepClone(),
            ["last_error"] = JsonRead.Truthy(st["last_error"]) ? st["last_error"]!.DeepClone() : null,
            ["last_state_at"] = st["last_state_at"]?.DeepClone(),
            ["seq"] = JsonRead.Int(JsonRead.Or(st["seq"], 0)) ?? 0,
            ["last_pass_at"] = passes["last_pass_at"]?.DeepClone(),
            ["passes"] = JsonRead.Int(JsonRead.Or(passes["passes"], 0)) ?? 0,
            ["service_running"] = running,
        };
    }

    /// <summary><c>_failing</c>: the last error is newer than the last success.</summary>
    public static bool Failing(JsonObject s) =>
        s["last_error"] is JsonObject err && err.Count > 0
        && (NodeFiles.ParseZulu(err["at"]) ?? 0) > (NodeFiles.ParseZulu(s["last_ok_at"]) ?? 0);

    /// <summary><c>state_text</c>: the state in words without the address: «ждёт одобрения», «подключена: ошибка — …».</summary>
    public static string StateText(JsonObject s)
    {
        var status = JsonRead.Str(s["status"]);
        var text = StatusText.TryGetValue(status, out var t) ? L(t.Ru, t.En) : status;
        if (Failing(s) && status != "revoked")
        {
            var message = s["last_error"] is JsonObject err && JsonRead.Truthy(err["message"]) ? JsonRead.Str(err["message"]) : string.Empty;
            text += L(": ошибка — ", ": error: ") + NodeFiles.Cut(message, 160);
        }

        return text;
    }

    /// <summary><c>status_line</c>: one line about the server link (<c>aiflow status</c>, the panel); null when not joined.</summary>
    public static string? StatusLine(JsonObject? s = null)
    {
        s ??= Status();
        if (!JsonRead.Truthy(s["origin"]))
        {
            return null;
        }

        var origin = JsonRead.Str(s["origin"]);
        var text = StateText(s);
        return L($"сервер {origin}: {text}", $"server {origin}: {text}");
    }

    /// <summary><c>panel_info</c>: the <c>node</c> field of <c>/api/state</c> of the local panel, or null.</summary>
    public static JsonObject? PanelInfo()
    {
        JsonObject s;
        string? line;
        try
        {
            s = Status();
            line = StatusLine(s);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // the panel works without it
            return null;
        }

        if (string.IsNullOrEmpty(line))
        {
            return null;
        }

        return new JsonObject
        {
            ["origin"] = s["origin"]?.DeepClone(),
            ["status"] = s["status"]?.DeepClone(),
            ["error"] = Failing(s),
            ["text"] = line,
            ["state"] = StateText(s),
            ["name"] = s["name"]?.DeepClone(),
            ["fingerprint"] = FingerprintOf(s),
        };
    }

    /// <summary><c>_node_view</c>: the link of this machine to the server for the settings form, without paths and keys.</summary>
    public static JsonObject SettingsView()
    {
        var s = Status();
        var message = s["last_error"] is JsonObject err && JsonRead.Truthy(err["message"]) ? JsonRead.Str(err["message"]) : string.Empty;
        return new JsonObject
        {
            ["origin"] = s["origin"]?.DeepClone(),
            ["name"] = s["name"]?.DeepClone(),
            ["status"] = s["status"]?.DeepClone(),
            ["fingerprint"] = FingerprintOf(s),
            ["error"] = Failing(s) ? NodeFiles.Cut(message, 160) : string.Empty,
        };
    }

    /// <summary>
    /// <c>cli</c>: <c>join</c>, <c>leave</c>, or the status as text or (<c>--json</c>) as <c>json.dumps(indent=2)</c>.
    /// </summary>
    public static int Run(
        string? command, string? origin, string? name, bool newKey, bool json, TextWriter stdout, TextWriter stderr,
        TimeProvider clock)
    {
        if (command == "join")
        {
            return Join(origin, name, newKey, stdout, stderr, clock);
        }

        if (command == "leave")
        {
            return Leave(quiet: false, stdout);
        }

        var s = Status();
        if (json)
        {
            stdout.Write(AiflowJson.Indented(s, 2) + "\n");
            return 0;
        }

        stdout.Write((StatusLine(s) ?? L(StatusText["not_joined"].Ru, StatusText["not_joined"].En)) + "\n");
        foreach (var key in new[] { "node_id", "name", "last_ok_at", "last_state_at", "seq", "last_pass_at", "passes", "service_running" })
        {
            stdout.Write($"  {key}: {JsonRead.Str(s[key])}\n");
        }

        if (JsonRead.Truthy(s["last_error"]))
        {
            var err = s["last_error"] as JsonObject;
            stdout.Write($"  last_error: {JsonRead.Str(err?["at"])} {JsonRead.Str(err?["message"])}\n");
        }

        return 0;
    }

    /// <summary>
    /// The default name of the node: the host name; whitespace collapsed, at most 64 characters, <c>node</c> when empty.
    /// </summary>
    public static string DefaultName(string? name)
    {
        var text = string.IsNullOrEmpty(name) ? HostName() : name;
        var collapsed = NodeFiles.Cut(string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), 64);
        return collapsed.Length > 0 ? collapsed : "node";
    }

    private static string? FingerprintOf(JsonObject s) =>
        JsonRead.Truthy(s["node_id"]) ? NodeIdentity.Fingerprint(JsonRead.Str(s["node_id"])) : null;

    private static string HostName()
    {
        try
        {
            var host = Dns.GetHostName();
            return string.IsNullOrEmpty(host) ? "node" : host;
        }
        catch (SocketException)
        {
            return "node";
        }
    }
}
