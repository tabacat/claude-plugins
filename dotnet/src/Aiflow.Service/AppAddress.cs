using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service;

/// <summary>
/// The answer of a panel action: whether it worked, the error text and the panel's answer (<see cref="ServiceClient.PanelAction"/>).
/// </summary>
public delegate (bool Ok, string Error, JsonObject Data) PanelActionCall(string baseUrl, string action, string tid, string project,
    JsonObject? extra);

/// <summary>
/// An <c>aiflow://…</c> address from a system notification or the tray menu (the command <c>aiflow url</c>): <c>panel</c>
/// opens the panel, <c>chat</c> the coordinator chat of a project, the action addresses (approve, retry, open, undo, fixbase, acceptred) are done by the service on behalf of
/// the user and the result is said by a notification, so no window is needed. Anything that changes a task needs the
/// panel token (<c>k</c>): a page of a browser can open such an address too, and only a notification of this service
/// knows the token. <c>show</c> opens a window
/// (<see cref="ServiceState.Show"/> of the running service by <see cref="Create"/>; <see cref="ServiceSeams.OpenWindow"/>
/// when not given). The system started this process by a click, so it may take the foreground and the service may not:
/// before the action it passes that right on to the service (<paramref name="servicePid"/>, <see cref="ServiceSeams.Windows"/>).
/// </summary>
public sealed class AppAddress(ServiceSeams seams, Func<string> panelBase, PanelActionCall panelAction, Func<string> token,
    Func<string, string>? show = null, Func<int?>? servicePid = null)
{
    private readonly Func<string, string> _show = show ?? seams.OpenWindow;

    /// <summary>
    /// The actions on a task: the action of the panel and the result for the notification (empty: no notification).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (string Name, (string Ru, string En)? Done)> TaskActions =
        new Dictionary<string, (string, (string, string)?)>(StringComparer.Ordinal)
        {
            ["approve"] = ("approve", ("план будет одобрен на ближайшем проходе очереди", "the plan will be approved on the next queue pass")),
            ["retry"] = ("retry", ("повтор поставлен в очередь", "retry queued")),
            ["open"] = ("open_session", null),
            ["undo"] = ("undo", null),
        };

    /// <summary>The actions on the project, not a task: the answers to the question about a red base branch.</summary>
    public static readonly IReadOnlyDictionary<string, (string Name, (string Ru, string En) Done)> ProjectActions =
        new Dictionary<string, (string, (string, string))>(StringComparer.Ordinal)
        {
            ["fixbase"] = ("fix_base", ("задача на починку базовой ветки будет поставлена на ближайшем проходе очереди",
                "the task that fixes the base branch is added on the next queue pass")),
            ["acceptred"] = ("accept_red", ("ревью и мерж продолжают, хотя базовая ветка красная",
                "review and merge continue though the base branch is red")),
        };

    /// <summary>The result of a taken-back command.</summary>
    public static readonly IReadOnlyDictionary<string, (string Ru, string En)> Undone =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["approve"] = ("одобрение плана отменено", "plan approval cancelled"),
            ["retry"] = ("повтор отменён", "retry cancelled"),
        };

    /// <summary>The address of this service: the real service (started when it is not running), the real panel client.</summary>
    public static AppAddress Create(ServiceSeams seams, ServiceClient? client = null)
    {
        client ??= new ServiceClient();
        var state = new ServiceState(seams);
        return new AppAddress(seams, () => ServiceState.PanelUrl(state.Ensure()),
            (baseUrl, action, tid, project, extra) => client.PanelAction(baseUrl, action, tid, project, extra), ServiceClient.PanelToken,
            url => state.Show(url), RunningPid);
    }

    // the pid of service.json of the running service, or null
    private static int? RunningPid() =>
        ServiceState.Info() is { } data && JsonRead.Int(data["pid"]) is long pid and > 0 and <= int.MaxValue ? (int)pid : null;

    /// <summary>
    /// Handles the address. → the exit code: 0 done, 1 failed (also: the service has no panel, or the token is out of
    /// date), 2 not an address of this program or without what the action needs.
    /// </summary>
    public int Open(string url)
    {
        var (scheme, host, path, query) = Split(url.Trim());
        if (scheme != ToastTexts.AppScheme)
        {
            return 2;
        }

        var action = (host.Length > 0 ? host : path.Trim('/')).ToLowerInvariant();
        var q = ParseQuery(query);
        // the log of the service gets what came from the notification; the token is not written
        seams.Log.WriteLine($"{Time.Iso(seams.Clock)} адрес из уведомления: {(action.Length > 0 ? action : "panel")}"
            + (q.GetValueOrDefault("id") is { Length: > 0 } id ? $" {id}" : string.Empty));
        seams.Log.Flush();
        var panel = panelBase();
        if (panel.Length == 0)
        {
            return 1;
        }

        GrantForeground();
        if (action is "" or "panel")
        {
            _show(panel);
            return 0;
        }

        var link = $"{ToastTexts.AppScheme}://panel";
        var project = q.GetValueOrDefault("project") ?? string.Empty;
        if (ProjectActions.TryGetValue(action, out var forProject))
        {
            if (!TokenIs(q))
            {
                return Stale(link);
            }

            var (ok, error, _) = panelAction(panel, forProject.Name, string.Empty, project, null);
            Say(ok ? Lang.L(forProject.Done.Ru, forProject.Done.En) : Lang.L($"не получилось — {error}", $"failed: {error}"), link);
            return ok ? 0 : 1;
        }

        if (action == "chat")
        {
            return project.Length > 0 ? OpenChat(panel, project, link) : 2;
        }

        if (!TaskActions.TryGetValue(action, out var forTask) || q.GetValueOrDefault("id") is not { Length: > 0 } tid)
        {
            return 2;
        }

        if (action != "open" && !TokenIs(q))
        {
            return Stale(link);
        }

        if (action == "undo")
        {
            return Undo(panel, forTask.Name, tid, project, q.GetValueOrDefault("cid") ?? string.Empty, link);
        }

        var extra = action == "approve" ? new JsonObject { ["later"] = true } : null;
        var (done, why, data) = panelAction(panel, forTask.Name, tid, project, extra);
        if (!done && action == "open")
        {
            // the task is only queued, without a session: the panel waits for it and opens it (openFromLink, boot.js)
            _show(PanelLinks.TaskOpenUrl(project, tid, panel, app: false));
            return 0;
        }

        if (!done)
        {
            Say(Lang.L($"{tid}: не получилось — {why}", $"{tid}: failed: {why}"), link);
            return 1;
        }

        if (action == "open" && InPanel(data))
        {
            _show(PanelLinks.TaskOpenUrl(project, tid, panel, app: false));
            return 0;
        }

        if (forTask.Done is { } text)
        {
            IReadOnlyList<(string Label, string Url)> buttons = [];
            if (JsonRead.Truthy(data["undo"]))
            {
                buttons =
                [
                    (Lang.L("Отменить", "Cancel"), $"{ToastTexts.AppScheme}://undo?id={Quote(tid)}&project={Quote(project)}"
                        + $"&cid={Quote(JsonRead.Str(data["undo"]))}&k={Quote(token())}"),
                ];
            }

            Say($"{tid}: {Lang.L(text.Ru, text.En)}", link, buttons);
        }

        return 0;
    }

    // the coordinator chat of a project: the setting session_open says where it opens
    private int OpenChat(string panel, string project, string link)
    {
        var (ok, error, data) = panelAction(panel, "open_orchestrator", string.Empty, project, null);
        if (!ok)
        {
            Say(Lang.L($"чат не открылся — {error}", $"the chat did not open: {error}"), link);
            return 1;
        }

        if (InPanel(data))
        {
            _show(PanelLinks.ChatOpenUrl(project, panel));
        }

        return 0;
    }

    // the session opened in the panel: a chat, or a terminal of the panel (null: it found none to open there). The
    // panel window shows it; a session in an external terminal needs no window
    private static bool InPanel(JsonObject data) => data.ContainsKey("terminal") || JsonRead.AsString(data["kind"]) == "chat";

    // a pid that is missing or not of a running service: no grant, the action still runs
    private void GrantForeground()
    {
        if (servicePid?.Invoke() is { } pid and > 0)
        {
            seams.Windows.AllowForeground(pid);
        }
    }

    private int Undo(string panel, string name, string tid, string project, string cid, string link)
    {
        var (ok, error, data) = panelAction(panel, name, tid, project, new JsonObject { ["value"] = cid });
        if (!ok)
        {
            Say(Lang.L($"{tid}: отменить не получилось — {error}", $"{tid}: could not cancel: {error}"), link);
            return 1;
        }

        var cmd = data["cmd"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        var (ru, en) = cmd is not null && Undone.TryGetValue(cmd, out var known) ? known : ("отменено", "cancelled");
        Say($"{tid}: {Lang.L(ru, en)}", link);
        return 0;
    }

    private int Stale(string link)
    {
        Say(Lang.L("Кнопка уведомления устарела — действие не выполнено, сделайте его в панели",
            "This notification button is out of date: nothing was done, do it in the panel"), link);
        return 1;
    }

    // the token of the address is the token of the panel, compared in constant time
    private bool TokenIs(Dictionary<string, string> q) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(q.GetValueOrDefault("k") ?? string.Empty),
            Encoding.UTF8.GetBytes(token()));

    // a quiet notification without a tag
    private void Say(string text, string link, IReadOnlyList<(string Label, string Url)>? actions = null) =>
        seams.ShowToasts([new ToastItem("aiflow", text, link, actions ?? [], Loud: false, Tag: null)]);

    // percent-encoded, the slash too
    private static string Quote(string value) => Uri.EscapeDataString(value);

    /// <summary>
    /// The scheme in lower case, the host (with user info and port, when given), the path and the query; the fragment
    /// is dropped. An address without a scheme is all path.
    /// </summary>
    public static (string Scheme, string Host, string Path, string Query) Split(string url)
    {
        var colon = url.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !char.IsAsciiLetter(url[0]) || !url[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
        {
            return (string.Empty, string.Empty, url, string.Empty);
        }

        var scheme = url[..colon].ToLowerInvariant();
        var rest = url[(colon + 1)..];
        var hash = rest.IndexOf('#', StringComparison.Ordinal);
        rest = hash >= 0 ? rest[..hash] : rest;
        var host = string.Empty;
        if (rest.StartsWith("//", StringComparison.Ordinal))
        {
            var end = rest.IndexOfAny(['/', '?'], 2);
            end = end < 0 ? rest.Length : end;
            host = rest[2..end];
            rest = rest[end..];
        }

        var mark = rest.IndexOf('?', StringComparison.Ordinal);
        return mark >= 0 ? (scheme, host, rest[..mark], rest[(mark + 1)..]) : (scheme, host, rest, string.Empty);
    }

    /// <summary>The query as name → value: the first value of each name, empty values dropped.</summary>
    public static Dictionary<string, string> ParseQuery(string query)
    {
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq < 0)
            {
                continue;
            }

            var value = Unquote(pair[(eq + 1)..]);
            if (value.Length > 0)
            {
                output.TryAdd(Unquote(pair[..eq]), value);
            }
        }

        return output;
    }

    // + is a space, then the percent escapes are decoded
    private static string Unquote(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));
}
