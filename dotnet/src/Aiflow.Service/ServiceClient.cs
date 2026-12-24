using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service;

/// <summary>
/// What the commands need of the aiflow service on this machine: the project registry, the settings and the tokens in
/// the aiflow home, the actions of the panel over HTTP and the poke of a project through the pipe. Tests give their own
/// HTTP handler and panel address.
/// </summary>
public sealed class ServiceClient
{
    /// <summary>The port of the panel when <c>config.json</c> names none.</summary>
    public const int DefaultPort = 8765;

    private readonly HttpMessageHandler? _handler;
    private readonly Func<string> _panelUrl;
    private readonly TimeProvider? _clock;
    private readonly Action<string>? _poke;

    /// <param name="poke">What <see cref="Poke"/> does instead of the pipe (tests); null: the pipe of the service.</param>
    /// <param name="handler">The HTTP handler of the panel requests; null: the system one.</param>
    /// <param name="panelUrl">The address of the running panel; null: from <c>service.lock</c> (<see cref="PanelLinks"/>).</param>
    /// <param name="clock">The clock of <c>added_at</c>.</param>
    public ServiceClient(HttpMessageHandler? handler = null, Func<string>? panelUrl = null, TimeProvider? clock = null,
        Action<string>? poke = null)
    {
        _poke = poke;
        _handler = handler;
        _panelUrl = panelUrl ?? (() => PanelLinks.PanelUrl(PanelLinks.ServiceInfo()));
        _clock = clock;
    }

    /// <summary>The aiflow home: <c>AIFLOW_HOME</c>, else <c>~/.aiflow</c>.</summary>
    public static string Home() => AiflowPaths.Home();

    /// <summary>The resolved path of a root.</summary>
    public static string Norm(string root) => RealPath.Resolve(root);

    /// <summary>The address of the running panel, or <c>""</c>.</summary>
    public string PanelUrl() => _panelUrl();

    /// <summary>The roots in the registry, once per project key.</summary>
    public List<string> Projects()
    {
        var output = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in Entries())
        {
            var root = JsonRead.Str(e["root"]);
            if (seen.Add(PanelLinks.ProjectKey(root)))
            {
                output.Add(Norm(root));
            }
        }

        return output;
    }

    /// <summary>
    /// The roots in the registry for a caller that deletes what is not in it: null when the file is missing or damaged, and
    /// then nothing is known about the projects.
    /// </summary>
    public static List<string>? RegisteredRoots() =>
        (AiflowJson.Read(RegistryPath()) as JsonObject)?["projects"] is JsonArray items && items.All(e => JsonRead.Truthy((e as JsonObject)?["root"]))
            ? [.. items.Select(e => Norm(JsonRead.Str(e!["root"])))]
            : null;

    /// <summary>Adds the project to the registry; true when it was not there.</summary>
    public bool Register(string root)
    {
        var key = PanelLinks.ProjectKey(root);
        return EditRegistry(es => es.Any(e => PanelLinks.ProjectKey(JsonRead.Str(e["root"])) == key)
            ? null
            : [.. es, new JsonObject { ["root"] = Norm(root), ["added_at"] = Time.Iso(_clock) }]);
    }

    /// <summary>Removes the project from the registry; true when it was there.</summary>
    public bool Forget(string root)
    {
        var key = PanelLinks.ProjectKey(root);
        return EditRegistry(es => es.Any(e => PanelLinks.ProjectKey(JsonRead.Str(e["root"])) == key)
            ? [.. es.Where(e => PanelLinks.ProjectKey(JsonRead.Str(e["root"])) != key)]
            : null);
    }

    /// <summary>The service settings: <c>{"ui_port": 8765}</c> updated with <c>config.json</c> of the home.</summary>
    public static JsonObject GlobalConfig()
    {
        var cfg = new JsonObject { ["ui_port"] = DefaultPort };
        if (AiflowJson.Read(Path.Combine(Home(), "config.json")) is JsonObject file)
        {
            foreach (var (key, value) in file)
            {
                cfg[key] = value?.DeepClone();
            }
        }

        return cfg;
    }

    /// <summary>
    /// Compares two versions. The numeric core (before <c>-</c>; build metadata after <c>+</c> is dropped) compares by
    /// the numbers between dots in order, a longer core is larger when the shorter one is its start; a core with a part
    /// that is not a number counts as <c>0</c>. With equal cores the pre-release part decides by SemVer: no pre-release
    /// is above any pre-release (<c>2.3.0 &gt; 2.3.0-99.gabc1234</c>); the dot-separated identifiers compare in order,
    /// numbers numerically, text ordinally, a number below text, and a shorter list is lower when it is the start of
    /// the longer one.
    /// </summary>
    public static int CompareVersions(string a, string b)
    {
        var (coreA, preA) = SplitVersion(a);
        var (coreB, preB) = SplitVersion(b);
        var x = VersionTuple(coreA);
        var y = VersionTuple(coreB);
        for (var i = 0; i < Math.Min(x.Count, y.Count); i++)
        {
            if (x[i] != y[i])
            {
                return x[i].CompareTo(y[i]);
            }
        }

        var byCore = x.Count.CompareTo(y.Count);
        return byCore != 0 ? byCore : ComparePrerelease(preA, preB);
    }

    // the numeric core and the pre-release part (null: none); a leading sign stays in the core
    private static (string Core, string? Pre) SplitVersion(string v)
    {
        v = v.Trim();
        var plus = v.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            v = v[..plus];
        }

        var dash = v.Length > 1 ? v.IndexOf('-', 1) : -1;
        return dash >= 0 ? (v[..dash], v[(dash + 1)..]) : (v, null);
    }

    private static int ComparePrerelease(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return a is null ? (b is null ? 0 : 1) : -1;
        }

        var x = a.Split('.');
        var y = b.Split('.');
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            var numX = x[i].Length > 0 && x[i].All(char.IsAsciiDigit);
            var numY = y[i].Length > 0 && y[i].All(char.IsAsciiDigit);
            int order;
            if (numX && numY)
            {
                order = System.Numerics.BigInteger.Parse(x[i], System.Globalization.CultureInfo.InvariantCulture)
                    .CompareTo(System.Numerics.BigInteger.Parse(y[i], System.Globalization.CultureInfo.InvariantCulture));
            }
            else if (numX != numY)
            {
                order = numX ? -1 : 1; // a number is below text
            }
            else
            {
                order = Math.Sign(string.CompareOrdinal(x[i], y[i]));
            }

            if (order != 0)
            {
                return order;
            }
        }

        return x.Length.CompareTo(y.Length);
    }

    private static List<System.Numerics.BigInteger> VersionTuple(string v)
    {
        var parts = new List<System.Numerics.BigInteger>();
        foreach (var part in v.Split('.'))
        {
            if (!System.Numerics.BigInteger.TryParse(part.Trim(), System.Globalization.NumberStyles.AllowLeadingSign,
                    System.Globalization.CultureInfo.InvariantCulture, out var n))
            {
                return [System.Numerics.BigInteger.Zero];
            }

            parts.Add(n);
        }

        return parts;
    }

    /// <summary>The token of the panel, kept between restarts of the service.</summary>
    public static string PanelToken() => Token("panel.token");

    /// <summary>The token of <c>POST /api/notify</c>.</summary>
    public static string NotifyToken() => Token("notify.token");

    /// <summary>
    /// The token files that an older version wrote become owner-only; their values stay. The start of a panel calls it. A
    /// file whose rights cannot be set stays as it is.
    /// </summary>
    public static void RestrictTokens()
    {
        foreach (var path in new[] { "panel.token", "notify.token" }.Select(n => Path.Combine(Home(), n)).Where(File.Exists))
        {
            try
            {
                OwnerFiles.Restrict(path);
            }
            catch (Exception e) when (OwnerFiles.IsRefusal(e))
            {
                // the token still works
            }
        }
    }

    /// <summary>
    /// An action of the panel on behalf of the user of this machine, the same request as the panel page sends. Returns
    /// whether it worked, the error text and the answer of the panel.
    /// </summary>
    public (bool Ok, string Error, JsonObject Data) PanelAction(string baseUrl, string action, string tid, string project,
        JsonObject? extra = null)
    {
        var body = new JsonObject { ["action"] = action, ["id"] = tid, ["project"] = project };
        foreach (var (key, value) in extra ?? [])
        {
            body[key] = value?.DeepClone();
        }

        using var http = _handler is null ? new HttpClient() : new HttpClient(_handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(30);
        using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/api/action")
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(AiflowJson.Dumps(body))),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Aiflow-Token", PanelToken());
        JsonObject data;
        try
        {
            using var response = http.Send(request);
            var bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                data = TryObject(bytes) ?? [];
                var code = (int)response.StatusCode;
                return (false, JsonRead.Truthy(data["error"]) ? JsonRead.Str(data["error"])
                    : Lang.L($"панель ответила {code}", $"the panel answered {code}"), data);
            }

            data = bytes.Length == 0 ? [] : AiflowJson.Parse(Encoding.UTF8.GetString(bytes)) as JsonObject ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException
            or InvalidOperationException)
        {
            return (false, Lang.L($"панель не отвечает: {e.Message}", $"the panel does not answer: {e.Message}"), []);
        }

        return (!JsonRead.Truthy(data["error"]), JsonRead.Truthy(data["error"]) ? JsonRead.Str(data["error"]) : string.Empty, data);
    }

    /// <summary>
    /// The service half of <c>aiflow notify</c>: <c>POST /api/notify</c> with the event; the service delivers it and
    /// wakes the session at once. Returns the first result of its answer (<c>{ok, project, task}</c>,
    /// <c>{ok, duplicate}</c> or <c>{ok: false, error}</c>), or null when the service is not there or
    /// did not answer with a result: no address, a network error, a status that is not 2xx, a body that is not JSON, no
    /// <c>results</c>.
    /// </summary>
    public JsonObject? Notify(JsonObject ev)
    {
        var baseUrl = PanelUrl();
        if (baseUrl.Length == 0)
        {
            return null;
        }

        using var http = _handler is null ? new HttpClient() : new HttpClient(_handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(30);
        using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/api/notify")
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(AiflowJson.Dumps(ev))),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Aiflow-Token", NotifyToken());
        try
        {
            using var response = http.Send(request);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            var data = bytes.Length == 0 ? null : AiflowJson.Parse(Encoding.UTF8.GetString(bytes)) as JsonObject;
            return JsonRead.Or(data?["results"], null) is JsonArray { Count: > 0 } results ? results[0] as JsonObject : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException
            or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Something local changed in the queue of the project and the service runs the passes: asks it to pass this
    /// project now. It goes through the pipe of the service (<c>hurry</c>), never through the panel, which may be
    /// turned off. Any failure is ignored: the usual pass takes the change.
    /// </summary>
    public void Poke(string root)
    {
        try
        {
            if (_poke is not null)
            {
                _poke(root);
                return;
            }

            ServiceInstance.Send(Home(), new JsonObject { ["cmd"] = "hurry", ["root"] = Norm(root) }, TimeSpan.FromSeconds(2));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // the usual pass takes the change
        }
    }

    private static JsonObject? TryObject(byte[] bytes)
    {
        try
        {
            return bytes.Length == 0 ? [] : AiflowJson.Parse(Encoding.UTF8.GetString(bytes)) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string RegistryPath() => Path.Combine(Home(), "projects.json");

    private static List<JsonObject> Entries() =>
        [.. (AiflowJson.Read(RegistryPath()) as JsonObject)?["projects"] is JsonArray items
            ? items.OfType<JsonObject>().Where(e => JsonRead.Truthy(e["root"]))
            : []];

    // writes change(entries) under projects.lock; null: nothing to change
    private bool EditRegistry(Func<List<JsonObject>, List<JsonObject>?> change)
    {
        Directory.CreateDirectory(Home());
        var registryLock = new FileLock(Path.Combine(Home(), "projects.lock"), staleMinutes: 1, _clock);
        if (!registryLock.Acquire(waitSeconds: 10))
        {
            throw new AiflowError(Lang.L("реестр проектов занят, повторите", "the project registry is busy, try again"));
        }

        try
        {
            var next = change(Entries());
            if (next is null)
            {
                return false;
            }

            AiflowJson.Write(RegistryPath(), new JsonObject { ["projects"] = new JsonArray([.. next.Select(e => e.DeepClone())]) });
            return true;
        }
        finally
        {
            registryLock.Release();
        }
    }

    // the token in the file of the home; a new one (24 random bytes in URL-safe Base64) when there is none
    private static string Token(string name)
    {
        var path = Path.Combine(Home(), name);
        try
        {
            var existing = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (existing.Length >= 24)
            {
                return existing;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        try
        {
            Directory.CreateDirectory(Home());
            var tmp = Path.Combine(Home(), $"{name}.{Environment.ProcessId}");
            OwnerFiles.Write(tmp, Encoding.ASCII.GetBytes(token));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // not written: the token lives until the restart
        }

        return token;
    }
}
