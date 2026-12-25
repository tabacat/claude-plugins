using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.View;

namespace Aiflow.Server.Modes;

/// <summary>
/// The GET routes of the local panel only: the tray summary, the daily charts of every project, the usage report, the log
/// of an <c>after_merge</c> command (with the panel token: it holds command output), the version, and the preview of the
/// chat interface.
/// </summary>
public static class LocalRoutes
{
    /// <summary>At most so many bytes of the end of a script log.</summary>
    public const int ScriptLogCap = 200 * 1024;

    /// <summary>
    /// The page that stands in for the Claude chat around the MCP interface (it gives the interface the tool result and
    /// answers its requests).
    /// </summary>
    internal const string AppPreview = """
        <!doctype html><html lang="__LANG__"><head><meta charset="utf-8"><title>__TITLE__</title>
        <style>body{margin:0;padding:24px;font:14px "Mona Sans VF","Inter Variable",-apple-system,BlinkMacSystemFont,"Segoe UI","Noto Sans",Helvetica,Arial,sans-serif,"Apple Color Emoji","Segoe UI Emoji";background:#f4f4f1;color:#222}
        @media (prefers-color-scheme: dark){body{background:#111;color:#ddd}iframe{background:#1a1a19!important;border-color:#333!important}}
        p{max-width:760px;margin:0 auto 12px;color:#777}iframe{display:block;width:100%;max-width:760px;margin:0 auto;border:1px solid #ddd;border-radius:12px;background:#fcfcfb}</style>
        </head><body><p>__NOTE__</p><iframe id="f" sandbox="allow-scripts"></iframe>
        <script>
        const f = document.getElementById("f"), view = "__VIEW__", args = __ARGS__;
        const data = () => fetch("/app-data?" + new URLSearchParams(Object.assign({view}, args)), {cache: "no-store"}).then(r => r.json());
        const send = m => f.contentWindow.postMessage(Object.assign({jsonrpc: "2.0"}, m), "*");
        window.addEventListener("message", async ev => {
          const m = ev.data;
          if (ev.source !== f.contentWindow || !m || m.jsonrpc !== "2.0") return;
          if (m.method === "ui/initialize") send({id: m.id, result: {protocolVersion: "2026-01-26", hostInfo: {name: "preview", version: "1"},
            hostCapabilities: {}, hostContext: {theme: matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light"}}});
          else if (m.method === "ui/notifications/initialized") { send({method: "ui/notifications/tool-input", params: {arguments: args}});
            send({method: "ui/notifications/tool-result", params: await data()}); }
          else if (m.method === "ui/notifications/size-changed") f.style.height = (m.params.height + 2) + "px";
          else if (m.method === "tools/call") send({id: m.id, result: await data()});
          else if (m.method === "ui/open-link") { window.open(m.params.url, "_blank", "noopener"); send({id: m.id, result: {}}); }
          else if (m.id !== undefined) send({id: m.id, error: {code: -32601, message: "method not found"}});
        });
        f.srcdoc = __APP__;
        </script></body></html>
        """;

    /// <summary>
    /// Maps the routes on <paramref name="api"/> (under <c>/api</c>) and <paramref name="app"/> (the preview);
    /// <paramref name="tokenOk"/> checks the panel token. Must come before the 404 catch-all of <c>/api</c>.
    /// </summary>
    public static void Map(WebApplication app, RouteGroupBuilder api, Func<string, bool> tokenOk)
    {
        api.MapGet("/tray", (HttpContext c) => Json(200, Tray(Projects(c))));
        api.MapGet("/daily", (HttpContext c) => Json(200, DailyOf(Projects(c), Q(c, "days"), Q(c, "project"))));
        api.MapGet("/usage", (HttpContext c) => Json(200, UsageOf(Projects(c), Q(c, "period"), Q(c, "project"))));
        api.MapGet("/script_log", (HttpContext c) => Guarded(c, tokenOk, () => ScriptLog(Projects(c), Q(c, "project"),
            Q(c, "id"), Q(c, "hook"), Q(c, "index"))));
        api.MapGet("/version", (HttpContext c, IActionTarget target) =>
            target.RunAsync(c, JsonSerializer.SerializeToElement(new { action = "get_version" }), c.RequestAborted));
        app.MapGet("/app-preview", (HttpContext c) => AppRoute(c, preview: true));
        app.MapGet("/app-data", (HttpContext c) => AppRoute(c, preview: false));
    }

    /// <summary>
    /// <c>/api/tray</c>: who waits for the user (with the first 160 characters of what is needed), the projects, how many
    /// tasks run and whether a project is paused.
    /// </summary>
    public static JsonObject Tray(LocalProjects projects)
    {
        var waiting = new JsonArray();
        var names = new JsonArray();
        var active = 0;
        var paused = false;
        foreach (var (key, store) in projects.Stores())
        {
            var ps = projects.ProjectState(key, store);
            var name = JsonRead.Str(ps["name"]);
            names.Add(new JsonObject { ["key"] = key, ["name"] = name });
            paused = paused || JsonRead.Truthy(ps["paused"]);
            foreach (var t in (ps["tasks"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (JsonRead.Truthy(t["needs"]))
                {
                    var needs = JsonRead.Str(t["needs"]);
                    waiting.Add(new JsonObject
                    {
                        ["key"] = key,
                        ["project"] = name,
                        ["id"] = t["id"]?.DeepClone(),
                        ["title"] = JsonRead.Truthy(t["title"]) ? JsonRead.Str(t["title"]) : string.Empty,
                        ["needs"] = needs.Length > 160 ? needs[..160] : needs,
                    });
                }
                else
                {
                    var state = t["state"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                    if (state is null || (!TaskStates.Terminal.Contains(state) && state != "answered"))
                    {
                        active++;
                    }
                }
            }
        }

        return new JsonObject { ["waiting"] = waiting, ["projects"] = names, ["active"] = active, ["paused"] = paused };
    }

    /// <summary>
    /// <c>/api/daily</c>: the daily rows of one project (<paramref name="project"/>) or the sums of every initialized
    /// project. <paramref name="days"/> is 1..365, 30 when it is not a number; a project that fails is left out.
    /// </summary>
    public static JsonObject DailyOf(LocalProjects projects, string days, string project)
    {
        var n = int.TryParse(days.Length == 0 ? "30" : days.Trim(), System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out var d) ? Math.Clamp(d, 1, 365) : 30;
        var every = projects.Stores().Where(p => p.Value.Initialized).ToList();
        JsonArray? rows = null;
        var unpriced = new SortedSet<string>(StringComparer.Ordinal);
        var finished = new JsonArray();
        foreach (var (key, store) in every)
        {
            if (project.Length > 0 && key != project)
            {
                continue;
            }

            JsonObject daily;
            try
            {
                daily = Daily.Build(store, n);
            }
#pragma warning disable CA1031 // one broken project does not take the charts down
            catch (Exception)
#pragma warning restore CA1031
            {
                continue;
            }

            foreach (var u in daily["unpriced"] as JsonArray ?? [])
            {
                unpriced.Add(JsonRead.Str(u));
            }

            foreach (var task in daily["finished_tasks"] as JsonArray ?? [])
            {
                finished.Add(task?.DeepClone());
            }

            var add = daily["rows"] as JsonArray ?? [];
            if (rows is null)
            {
                rows = add;
                continue;
            }

            AddRows(rows, add);
        }

        var names = new JsonArray();
        foreach (var (key, store) in every)
        {
            names.Add(new JsonObject { ["key"] = key, ["name"] = Path.GetFileName(RealPath.Pure(store.Root).TrimEnd('/')) });
        }

        return new JsonObject
        {
            ["days"] = n,
            ["rows"] = rows?.DeepClone() ?? new JsonArray(),
            ["unpriced"] = new JsonArray([.. unpriced.Select(u => (JsonNode)u)]),
            ["projects"] = names,
            ["finished_tasks"] = finished,
        };
    }

    /// <summary>
    /// <c>/api/usage</c>: the usage report of the page «Расход» (<see cref="UsageReport"/>) of one project
    /// (<paramref name="project"/>; an unknown one gives no rows) or of every initialized project.
    /// <paramref name="period"/> is week, month or all; any other value is week. A project that fails is left out.
    /// </summary>
    public static JsonObject UsageOf(LocalProjects projects, string period, string project)
    {
        var p = UsageReport.Period(period);
        var every = projects.Stores().Where(s => s.Value.Initialized).ToList();
        var names = every.Select(s => (s.Key, Name: Path.GetFileName(RealPath.Pure(s.Value.Root).TrimEnd('/')))).ToList();
        var built = new List<(string Key, string Name, JsonObject Built)>();
        foreach (var ((key, store), (_, name)) in every.Zip(names))
        {
            if (project.Length > 0 && key != project)
            {
                continue;
            }

            try
            {
                built.Add((key, name, UsageReport.Build(store, p)));
            }
#pragma warning disable CA1031 // one broken project does not take the page down, as /api/daily
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        return UsageReport.Report(p, UsageReport.Since(p), names, built);
    }

    /// <summary>
    /// <c>/api/script_log</c>: the end of the log of the <c>after_merge</c> command <paramref name="index"/> of the task;
    /// 404 for an unknown project, task, hook or command; a missing file is an empty text with <c>missing</c>.
    /// </summary>
    public static (int Status, JsonObject Body) ScriptLog(LocalProjects projects, string project, string id, string hook, string index)
    {
        var none = (404, new JsonObject { ["error"] = Lang.L("нет такого скрипта у задачи", "the task has no such script") });
        if (!projects.TryGetStore(project, out var store) || store.Task(id) is not { } task || task["after_merge"] is not JsonObject am
            || hook != "after_merge" || index.Length == 0 || !index.All(char.IsAsciiDigit))
        {
            return none;
        }

        var commands = (store.Config()["after_merge"] as JsonArray ?? []).Where(c => JsonRead.Str(c).Trim().Length > 0).Count();
        if (!int.TryParse(index, System.Globalization.CultureInfo.InvariantCulture, out var i) || i >= commands)
        {
            return none;
        }

        var scripts = am["scripts"] as JsonArray ?? [];
        var status = i < scripts.Count && scripts[i] is JsonObject row ? row["status"]?.DeepClone() : null;
        var path = Path.Combine(store.Runs, JsonRead.Str(task["id"]), "after_merge", $"{i}.log");
        if (!File.Exists(path))
        {
            return (200, new JsonObject { ["text"] = string.Empty, ["truncated"] = false, ["size"] = 0, ["status"] = status, ["missing"] = true });
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var size = file.Length;
        if (size > ScriptLogCap)
        {
            file.Seek(size - ScriptLogCap, SeekOrigin.Begin);
        }

        var data = new byte[Math.Min(size, ScriptLogCap)];
        file.ReadExactly(data);
        return (200, new JsonObject
        {
            ["text"] = new UTF8Encoding(false, false).GetString(data),
            ["truncated"] = size > ScriptLogCap,
            ["size"] = size,
            ["status"] = status,
        });
    }

    /// <summary>The preview page: <see cref="AppPreview"/> with the language, the texts, the interface and its arguments.</summary>
    public static string PreviewPage(string appPage, string view, JsonObject args) => AppPreview
        .Replace("__LANG__", Lang.Current, StringComparison.Ordinal)
        .Replace("__TITLE__", Lang.L("aiflow · просмотр интерфейса для чата", "aiflow · chat interface preview"), StringComparison.Ordinal)
        .Replace("__NOTE__", Lang.L(
            "Так интерфейс aiflow выглядит в чате Claude. Здесь страница заменяет чат.",
            "This is how the aiflow interface looks in the Claude chat. Here the page stands in for the chat."), StringComparison.Ordinal)
        .Replace("__APP__", ScriptSafe(AiflowJson.Dumps(JsonValue.Create(appPage))), StringComparison.Ordinal)
        .Replace("__VIEW__", view, StringComparison.Ordinal)
        .Replace("__ARGS__", ScriptSafe(AiflowJson.Line(args)), StringComparison.Ordinal);

    // "</" inside a string would close the <script> of the preview page itself
    private static string ScriptSafe(string json) => json.Replace("</", "<\\/", StringComparison.Ordinal);

    private static IResult AppRoute(HttpContext c, bool preview)
    {
        if (c.RequestServices.GetService<IPanelTools>() is not { } tools)
        {
            return Json(404, NoTools());
        }

        var query = c.Request.Query;
        var view = query["view"] is { Count: 1 } v && v[0] == "usage" ? "usage" : "tasks";
        var args = new JsonObject();
        foreach (var key in new[] { "project", "scope", "days" })
        {
            if (query[key].FirstOrDefault(x => !string.IsNullOrEmpty(x)) is { } value)
            {
                args[key] = value;
            }
        }

        if (!preview)
        {
            return Json(200, tools.CallTool("aiflow_" + view, args));
        }

        return Results.Content(PreviewPage(tools.AppPage, view, args), "text/html; charset=utf-8", Encoding.UTF8);
    }

    private static IResult Guarded(HttpContext c, Func<string, bool> tokenOk, Func<IResult> next) =>
        tokenOk(c.Request.Headers[LocalAuth.TokenHeader].ToString()) ? next() : Json(403, new JsonObject { ["error"] = "forbidden" });

    private static IResult Guarded(HttpContext c, Func<string, bool> tokenOk, Func<(int Status, JsonObject Body)> next)
    {
        if (!tokenOk(c.Request.Headers[LocalAuth.TokenHeader].ToString()))
        {
            return Json(403, new JsonObject { ["error"] = "forbidden" });
        }

        var (status, body) = next();
        return Json(status, body);
    }

    // the rows of one more project into the sums, by date: midnight may have passed between two projects
    private static void AddRows(JsonArray into, JsonArray add)
    {
        var byDate = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var r in into.OfType<JsonObject>())
        {
            byDate[JsonRead.Str(r["date"])] = r;
        }

        foreach (var a in add.OfType<JsonObject>())
        {
            if (!byDate.TryGetValue(JsonRead.Str(a["date"]), out var row))
            {
                continue;
            }

            foreach (var k in new[] { "created", "finished", "cancelled" })
            {
                row[k] = Sum(row[k], a[k], round: false);
            }

            AddParts(row, a, "lines", round: false);
            foreach (var k in new[] { "cost", "tokens", "finished_tokens" }.Concat(Daily.Cache))
            {
                AddParts(row, a, k, round: true);
            }

            AddModels(row, a);
        }
    }

    // role → model → numbers: a project can have a role or a model that the sum does not have yet
    private static void AddModels(JsonObject row, JsonObject add)
    {
        if (row["models"] is not JsonObject into)
        {
            return;
        }

        foreach (var (role, models) in add["models"] as JsonObject ?? [])
        {
            if (into[role] is not JsonObject sums)
            {
                into[role] = models?.DeepClone();
                continue;
            }

            foreach (var (model, use) in models as JsonObject ?? [])
            {
                if (sums[model] is not JsonObject sum)
                {
                    sums[model] = use?.DeepClone();
                    continue;
                }

                foreach (var (key, value) in use as JsonObject ?? [])
                {
                    sum[key] = Sum(sum[key], value, round: true);
                }
            }
        }
    }

    private static void AddParts(JsonObject row, JsonObject add, string key, bool round)
    {
        if (row[key] is not JsonObject into)
        {
            return;
        }

        foreach (var (part, value) in add[key] as JsonObject ?? [])
        {
            if (value is JsonObject)
            {
                into[part] ??= new JsonObject();
                AddParts(into, (JsonObject)add[key]!, part, round);
                continue;
            }

            into[part] = Sum(into[part], value, round);
        }
    }

    // a + b, rounded to 4 digits for the money and token sums; whole numbers stay whole
    private static JsonNode Sum(JsonNode? a, JsonNode? b, bool round)
    {
        if (Whole(a, out var x) && Whole(b, out var y))
        {
            return x + y;
        }

        var sum = Number(a) + Number(b);
        return round ? Math.Round(sum, 4) : sum;
    }

    private static bool Whole(JsonNode? node, out long value)
    {
        value = 0;
        if (node is null)
        {
            return true;
        }

        return node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out value);
    }

    private static double Number(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : 0;

    private static LocalProjects Projects(HttpContext c) =>
        c.RequestServices.GetServices<IProjectSource>().OfType<LocalProjects>().FirstOrDefault()
        ?? new LocalProjects(() => [], TimeProvider.System);

    private static string Q(HttpContext c, string key) => c.Request.Query[key].LastOrDefault() ?? string.Empty;

    private static JsonObject NoTools() => new()
    {
        ["error"] = Lang.L("эта панель не показывает интерфейс чата", "this panel shows no chat interface"),
    };

    private static IResult Json(int status, JsonObject body) => Results.Json(body, statusCode: status);
}
