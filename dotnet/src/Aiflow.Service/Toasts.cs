using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Server.Modes;

namespace Aiflow.Service;

/// <summary>One desktop notification (an item of <c>toast_items</c>).</summary>
/// <param name="Title">The title: <c>aiflow</c> or <c>aiflow · &lt;project&gt;</c>.</param>
/// <param name="Text">The text of the event.</param>
/// <param name="Link">The address of a click on the notification, or null.</param>
/// <param name="Actions">The buttons (label, address).</param>
/// <param name="Loud">With sound: the event waits for an answer.</param>
/// <param name="Tag">The (tag, group) by which it is cleared later, or null.</param>
public sealed record ToastItem(string Title, string Text, string? Link, IReadOnlyList<(string Label, string Url)> Actions,
    bool Loud, (string Tag, string Group)? Tag)
{
    /// <summary>When it was collected (seconds of the clock): the panel may take up the task before it is shown.</summary>
    public double At { get; init; }
}

/// <summary>
/// The panel of the service as a desktop notification needs it (<c>_toast_panel</c>): its address, the project key, the
/// panel token, the repository address, the PRs and the open plan questions of the tasks, and whether <c>aiflow://</c>
/// addresses are registered.
/// </summary>
public sealed record ToastPanel(string Url, string Project = "", string Token = "", string RepoUrl = "",
    IReadOnlyDictionary<string, long>? Prs = null, IReadOnlyDictionary<string, int>? Questions = null, bool AppLinks = false);

/// <summary>The texts of desktop notifications (<c>toast_*</c> of <c>aiflow.py</c>).</summary>
public static class ToastTexts
{
    /// <summary><c>TOASTS_AT_ONCE</c>: more notifications at once become one "N events".</summary>
    public const int AtOnce = 3;

    /// <summary><c>APP_SCHEME</c>: the system gives <c>aiflow://…</c> to the service and <c>http://…</c> to the browser.</summary>
    public const string AppScheme = "aiflow";

    /// <summary><c>toast_tag</c>: (tag, group) of a notification about a task; Windows takes at most 64 characters.</summary>
    public static (string Tag, string Group)? Tag(string? project, string? task)
    {
        if (string.IsNullOrEmpty(task))
        {
            return null;
        }

        var group = string.IsNullOrEmpty(project) ? "aiflow" : project;
        return (task[..Math.Min(64, task.Length)], group[..Math.Min(64, group.Length)]);
    }

    /// <summary><c>toast_link</c>: the address of a click on the notification: the panel.</summary>
    public static string? Link(ToastPanel? panel)
    {
        if (panel is null || panel.Url.Length == 0)
        {
            return null;
        }

        return panel.AppLinks ? $"{AppScheme}://panel" : panel.Url.TrimEnd('/') + "/";
    }

    /// <summary>
    /// <c>toast_actions</c>: the buttons of a notification about a task, the same as in the panel: approve the plan or
    /// retry, open the chat, open the PR. Approve and retry carry the panel token.
    /// </summary>
    public static List<(string Label, string Url)> Actions(ToastPanel? panel, JsonObject? ev)
    {
        var baseUrl = Link(panel);
        if (baseUrl is null || ev is null || panel is null)
        {
            return [];
        }

        var kind = Text(ev["kind"]);
        var project = Uri.EscapeDataString(panel.Project);
        var key = $"&k={Uri.EscapeDataString(panel.Token)}";
        var signedIn = panel.Token.Length > 0;
        if (kind == "base_red" && signedIn)
        {
            // the question about the red base branch is about the project, not a task
            string Ask(string action) => panel.AppLinks
                ? $"{AppScheme}://{action}?project={project}{key}"
                : $"{baseUrl}#{action}=1&project={project}{key}";
            return [(Lang.L("Поставить починку", "Add a fix task"), Ask("fixbase")),
                (Lang.L("Продолжить ревью", "Continue review"), Ask("acceptred"))];
        }

        if (!JsonRead.Truthy(ev["task"]))
        {
            return [];
        }

        var tid = JsonRead.Str(ev["task"]);
        var id = Uri.EscapeDataString(tid);
        string Of(string action, bool signed) => (panel.AppLinks
            ? $"{AppScheme}://{action}?id={id}&project={project}"
            : $"{baseUrl}#{action}={id}&project={project}") + (signed ? key : string.Empty);

        var output = new List<(string, string)>();
        // a plan with open questions is not approved: an approve button would only mislead
        if (kind is "plan_ready" or "plan_updated" && signedIn && (panel.Questions?.GetValueOrDefault(tid) ?? 0) == 0)
        {
            output.Add((Lang.L("Одобрить план", "Approve plan"), Of("approve", true)));
        }

        if (kind == "needs_human" && signedIn)
        {
            output.Add((Lang.L("Повторить", "Retry"), Of("retry", true)));
        }

        output.Add((Lang.L("Открыть чат", "Open chat"), Of("open", false)));
        if (panel.Prs?.GetValueOrDefault(tid) is long pr and not 0 && panel.RepoUrl.Length > 0)
        {
            output.Add((Lang.L("Открыть PR", "Open PR"), $"{panel.RepoUrl.TrimEnd('/')}/pull/{pr}"));
        }

        return output;
    }

    /// <summary>
    /// <c>toast_items</c>: the notifications of the events that wait for the user (<c>desktop_notify</c> of the config).
    /// <paramref name="project"/>: the project name in the title (the service runs several).
    /// </summary>
    public static List<ToastItem> Items(JsonObject cfg, IEnumerable<JsonObject> events, string? project = null, ToastPanel? panel = null)
    {
        if (cfg.ContainsKey("desktop_notify") && !JsonRead.Truthy(cfg["desktop_notify"]))
        {
            return [];
        }

        var title = string.IsNullOrEmpty(project) ? "aiflow" : $"aiflow · {project}";
        var key = panel?.Project ?? string.Empty;
        var output = new List<ToastItem>();
        foreach (var ev in events)
        {
            var kind = Text(ev["kind"]);
            if (!Settings.NotifyKinds.Contains(kind) || Settings.NoToastKinds.Contains(kind))
            {
                continue;
            }

            var task = JsonRead.Truthy(ev["task"]) ? JsonRead.Str(ev["task"]) : null;
            output.Add(new ToastItem(title, Short(Text(ev["text"])), Link(panel),
                Actions(panel, ev), Settings.LoudKinds.Contains(kind),
                Settings.UntaggedToastKinds.Contains(kind) ? null : Tag(key, task)));
        }

        return output;
    }

    /// <summary>
    /// <c>toast_xml</c>: a Windows notification; a click and each button open their address (activation by protocol).
    /// Without <paramref name="loud"/> it is silent. At most five buttons.
    /// </summary>
    public static string Xml(string title, string text, string? link, IReadOnlyList<(string Label, string Url)>? actions, bool loud = false)
    {
        var head = link is { Length: > 0 } ? $"<toast activationType=\"protocol\" launch={QuoteAttr(link)}>" : "<toast>";
        var buttons = string.Concat((actions ?? []).Take(5).Select(a =>
            $"<action content={QuoteAttr(a.Label)} activationType=\"protocol\" arguments={QuoteAttr(a.Url)}/>"));
        var audio = loud ? string.Empty : "<audio silent=\"true\"/>";
        return $"{head}<visual><binding template=\"ToastGeneric\"><text>{Escape(title)}</text><text>{Escape(text)}</text>"
            + $"</binding></visual>{audio}{(buttons.Length > 0 ? "<actions>" + buttons + "</actions>" : string.Empty)}</toast>";
    }

    /// <summary>
    /// <c>show_toasts</c> without the display: more than <see cref="AtOnce"/> items become one, with sound only when one
    /// of them waits for an answer. → the notifications to show.
    /// </summary>
    public static List<ToastItem> Batch(IReadOnlyList<ToastItem> items)
    {
        if (items.Count <= AtOnce)
        {
            return [.. items];
        }

        var asks = items.Count(it => it.Loud);
        var titles = items.Select(it => it.Title).Distinct().ToList();
        var text = Lang.L($"Событий: {items.Count}", $"{items.Count} events");
        if (asks > 0)
        {
            text += Lang.L($", из них ждут вашего ответа: {asks}", $", {asks} of them wait for your answer");
        }

        return [new ToastItem(titles.Count == 1 ? titles[0] : "aiflow", text + Lang.L(". Подробности в панели", ". Details in the panel"),
            items.Select(it => it.Link).FirstOrDefault(l => !string.IsNullOrEmpty(l)), [], asks > 0, null)];
    }

    /// <summary><c>_toast_panel</c>: the panel of the service for the notifications of <paramref name="store"/>, or null.</summary>
    public static ToastPanel? PanelOf(Store store, string url, bool appLinks)
    {
        if (url.Length == 0)
        {
            return null;
        }

        var prs = new Dictionary<string, long>(StringComparer.Ordinal);
        var questions = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            foreach (var t in store.Tasks())
            {
                var id = JsonRead.Str(t["id"]);
                if (JsonRead.Truthy(t["pr"]))
                {
                    prs[id] = JsonRead.Int(t["pr"]) ?? 0;
                }

                if (t["plan_questions"] is JsonArray q && q.Count > 0)
                {
                    questions[id] = q.Count;
                }
            }
        }
#pragma warning disable CA1031 // a broken task file must not stop the notification, as in Python
        catch (Exception)
#pragma warning restore CA1031
        {
            prs.Clear();
            questions.Clear();
        }

        var repo = (AiflowJson.Read(Path.Combine(ServiceClient.Home(), "repo_urls.json")) as JsonObject)?[RealPath.Pure(store.Root)];
        return new ToastPanel(url, PanelLinks.ProjectKey(store.Root), ServiceClient.PanelToken(), JsonRead.Truthy(repo) ? JsonRead.Str(repo) : string.Empty,
            prs, questions, appLinks);
    }

    private static string Text(JsonNode? node) => node is null ? string.Empty : JsonRead.Str(node);

    /// <summary>The longest text of a desktop notification.</summary>
    public const int ShortMax = 120;

    private static readonly Regex QuestionHead = new(@"^\s*(#{1,6}\s*|[-*+]\s+|\d+[.)]\s+)?(\*\*|__)?[^.\n]{0,40}?(вопрос|question)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Fence = new(@"^\s*(```|~~~)", RegexOptions.CultureInvariant);
    private static readonly Regex Marker = new(@"^\s*(#{1,6}\s+|[-*+]\s+|\d+[.)]\s+|>\s?)", RegexOptions.CultureInvariant);
    private static readonly Regex MdLink = new(@"\[([^\]]*)\]\([^)]*\)", RegexOptions.CultureInvariant);
    private static readonly Regex Bold = new(@"(\*\*|__)(.+?)\1", RegexOptions.CultureInvariant);
    private static readonly Regex Italic = new(@"(?<![\w*])\*([^*\n]+)\*(?![\w*])|(?<!\w)_([^_\n]+)_(?!\w)", RegexOptions.CultureInvariant);
    private static readonly Regex Code = new(@"`([^`]*)`", RegexOptions.CultureInvariant);

    /// <summary>
    /// The short plain text of an event for a desktop notification: only the head before the questions, without Markdown,
    /// the first paragraph, at most <see cref="ShortMax"/> characters (cut at a word, with an ellipsis).
    /// </summary>
    public static string Short(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n')
            .Where(l => !Fence.IsMatch(l)).ToList();
        var cut = lines.FindIndex(l => QuestionHead.IsMatch(l) || l.TrimEnd().EndsWith('?'));
        var head = cut < 0 ? lines : lines[..cut];
        var paragraph = new List<string>();
        foreach (var line in head.Select(Plain))
        {
            if (line.Length == 0)
            {
                if (paragraph.Count > 0)
                {
                    break;
                }

                continue;
            }

            paragraph.Add(line);
        }

        var text = paragraph.Count > 0 ? string.Join(' ', paragraph) : lines.Select(Plain).FirstOrDefault(l => l.Length > 0) ?? string.Empty;
        return Truncate(text);
    }

    private static string Plain(string line)
    {
        var s = Marker.Replace(line, string.Empty, 1);
        s = MdLink.Replace(s, "$1");
        s = Bold.Replace(s, "$2");
        s = Italic.Replace(s, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        return Code.Replace(s, "$1").Trim();
    }

    private static string Truncate(string text)
    {
        if (text.Length <= ShortMax)
        {
            return text;
        }

        var cut = text[..(ShortMax - 1)];
        var space = cut.LastIndexOf(' ');
        return (space > ShortMax / 2 ? cut[..space] : cut).TrimEnd() + "…";
    }

    private static string Escape(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal);

    // xml.sax.saxutils.quoteattr
    private static string QuoteAttr(string s)
    {
        var data = new StringBuilder(Escape(s)).Replace("\n", "&#10;").Replace("\r", "&#13;").Replace("\t", "&#9;").ToString();
        if (!data.Contains('"', StringComparison.Ordinal))
        {
            return $"\"{data}\"";
        }

        return data.Contains('\'', StringComparison.Ordinal) ? $"\"{data.Replace("\"", "&quot;", StringComparison.Ordinal)}\"" : $"'{data}'";
    }
}

/// <summary>
/// <c>Toasts</c> with <c>handled</c>: the notifications of all projects of one loop round are shown together. After the
/// computer slept, passes catch up while the network is still down: notifications wait <see cref="WakeQuiet"/> seconds
/// and come as one, and failed passes do not notify then. A task the user took up in the panel loses its notifications:
/// the waiting ones are not shown, the shown ones are cleared.
/// </summary>
public sealed class ToastQueue(ServiceSeams seams, ChangeFeed feed)
{
    /// <summary><c>WAKE_GAP</c>: a round took longer (usually ~5 s): the computer slept.</summary>
    public const double WakeGap = 120;

    /// <summary><c>WAKE_QUIET</c>: so long after the wake notifications are collected.</summary>
    public const double WakeQuiet = 90;

    /// <summary><c>HANDLED_KEEP</c>: how long a handled task is remembered.</summary>
    public const double HandledKeep = 3600;

    /// <summary><c>HANDLED_BEFORE</c>: an action so many seconds before the event also drops its notification.</summary>
    public const double HandledBefore = 90;

    private readonly object _gate = new();
    private readonly Dictionary<(string, string), double> _handled = [];
    private readonly HashSet<(string, string)> _shown = [];
    private double _quietUntil;
    private double _last = Seconds(seams.Clock);

    /// <summary>The items that wait for the end of the round.</summary>
    public List<ToastItem> Items { get; } = [];

    /// <summary>Seconds of <paramref name="clock"/> (<c>time.time()</c>).</summary>
    public static double Seconds(TimeProvider clock) => clock.GetUtcNow().ToUnixTimeMilliseconds() / 1000.0;

    /// <summary><c>loop</c>: the start of a round; a long break since the last one is a sleep of the computer.</summary>
    public void Loop()
    {
        var now = Seconds(seams.Clock);
        if (now - _last > WakeGap)
        {
            _quietUntil = now + WakeQuiet;
        }

        _last = now;
    }

    /// <summary><c>quiet</c>: the quiet time after a wake.</summary>
    public bool Quiet() => Seconds(seams.Clock) < _quietUntil;

    /// <summary><c>add</c>: collects items, stamped with the time.</summary>
    public void Add(IEnumerable<ToastItem> items)
    {
        var now = Seconds(seams.Clock);
        Items.AddRange(items.Select(it => it with { At = now }));
    }

    /// <summary><c>flush</c>: shows the collected items (not in the quiet time), but not those of tasks taken up meanwhile.</summary>
    public void Flush()
    {
        if (Items.Count == 0 || Quiet())
        {
            return;
        }

        var items = Items.Where(it => !HandledSince(it.Tag, it.At)).ToList();
        Items.Clear();
        if (items.Count == 0)
        {
            return;
        }

        feed.Changed(); // before showing: the panel must not come later than the notification
        seams.ShowToasts(ToastTexts.Batch(items));
        lock (_gate)
        {
            foreach (var it in items.Where(it => it.Tag is not null))
            {
                _shown.Add(it.Tag!.Value);
            }
        }
    }

    /// <summary><c>handled</c>: the user took up the task in the panel: clear its notifications, skip the waiting ones.</summary>
    public void Handled(string project, string task)
    {
        if (ToastTexts.Tag(project, task) is not { } tag)
        {
            return;
        }

        var now = Seconds(seams.Clock);
        bool shown;
        lock (_gate)
        {
            foreach (var old in _handled.Where(h => now - h.Value > HandledKeep).Select(h => h.Key).ToList())
            {
                _handled.Remove(old);
            }

            _handled[tag] = now;
            shown = _shown.Remove(tag);
        }

        if (shown)
        {
            seams.ClearToasts(tag);
        }
    }

    /// <summary><c>handled_since</c>: the task of <paramref name="tag"/> was taken up after <paramref name="at"/> - 90 s.</summary>
    public bool HandledSince((string, string)? tag, double at)
    {
        if (tag is null)
        {
            return false;
        }

        lock (_gate)
        {
            return _handled.GetValueOrDefault(tag.Value, 0) >= at - HandledBefore;
        }
    }
}
