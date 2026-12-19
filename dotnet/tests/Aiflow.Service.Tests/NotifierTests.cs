using System.Text.Json.Nodes;
using Aiflow.Service.Desktop;

namespace Aiflow.Service.Tests;

/// <summary>The programs that show and remove system notifications: the command line and the environment, nothing is shown.</summary>
public sealed class NotifierTests : ServiceCase
{
    private readonly List<ToastCommand> _run = [];
    private readonly HashSet<string> _found = ["powershell.exe", "osascript", "notify-send"];

    private Notifier On(string platform) => new(platform, name => _found.Contains(name) ? "/bin/" + name : null, _run.Add);

    [Fact]
    public void Windows_shows_through_hidden_powershell_with_the_values_in_the_environment()
    {
        On("windows").Toast("aiflow · p", "a: план готов", "aiflow://panel", [("Открыть чат", "aiflow://open?id=a")], loud: true, ("a", "p1"));

        var command = Assert.Single(_run);
        Assert.Equal(["/bin/powershell.exe", "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command"], command.Args.Take(6));
        Assert.Equal(Notifier.ShowScript(Notifier.PowerShellApp), command.Args[6]);
        Assert.Contains("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe", command.Args[6]);
        Assert.Equal("aiflow · p", command.Env["AIFLOW_TOAST_TITLE"]);
        Assert.Equal("a: план готов", command.Env["AIFLOW_TOAST_TEXT"]);
        Assert.Equal("a", command.Env["AIFLOW_TOAST_TAG"]);
        Assert.Equal("p1", command.Env["AIFLOW_TOAST_GROUP"]);
        Assert.Contains("aiflow://open?id=a", command.Env["AIFLOW_TOAST_XML"]);
        Assert.Contains("a: план готов", command.Env["AIFLOW_TOAST_XML"]);
    }

    [Fact]
    public void Windows_shows_and_clears_under_the_own_id_when_it_is_registered()
    {
        var notifier = new Notifier("windows", name => _found.Contains(name) ? "/bin/" + name : null, _run.Add,
            () => ToastAppId.Id);

        notifier.Toast("t", "x");
        notifier.Clear(("a", "p1"));

        Assert.Equal(2, _run.Count);
        Assert.All(_run, c => Assert.DoesNotContain("WindowsPowerShell", c.Args[6], StringComparison.Ordinal));
        Assert.Contains("CreateToastNotifier('aiflow.desktop')", _run[0].Args[6], StringComparison.Ordinal);
        Assert.Contains(",'aiflow.desktop')", _run[1].Args[6], StringComparison.Ordinal);
    }

    [Fact]
    public void Windows_falls_back_to_the_powershell_id_when_the_own_one_is_not_registered_or_cannot_be_read()
    {
        var places = new DesktopPlaces { Platform = "windows", AppIdKey = @"Software\aiflow-tests\" + Guid.NewGuid().ToString("N") };
        new Notifier("windows", name => _found.Contains(name) ? "/bin/" + name : null, _run.Add, () => ToastAppId.ForToasts(places))
            .Toast("t", "x");
        new Notifier("windows", name => _found.Contains(name) ? "/bin/" + name : null, _run.Add,
            () => throw new UnauthorizedAccessException("denied")).Clear(("a", "p1"));

        Assert.Equal(Notifier.ShowScript(Notifier.PowerShellApp), _run[0].Args[6]);
        Assert.Equal(Notifier.ClearScript(Notifier.PowerShellApp), _run[1].Args[6]);
    }

    [Fact]
    public void Windows_without_a_tag_gives_empty_tag_and_group()
    {
        On("windows").Toast("t", "x");

        Assert.Equal(("", ""), (_run[0].Env["AIFLOW_TOAST_TAG"], _run[0].Env["AIFLOW_TOAST_GROUP"]));
    }

    [Fact]
    public void Windows_falls_back_to_powershell_without_an_extension_and_stays_silent_without_any()
    {
        _found.Remove("powershell.exe");
        _found.Add("powershell");
        On("windows").Toast("t", "x");
        Assert.Equal("/bin/powershell", _run[0].Args[0]);

        _found.Clear();
        _run.Clear();
        On("windows").Toast("t", "x");
        Assert.Empty(_run);
    }

    [Fact]
    public void Mac_gives_the_texts_to_osascript_through_the_environment()
    {
        On("macos").Toast("title", "text");

        var command = Assert.Single(_run);
        Assert.Equal("osascript", command.Args[0]);
        Assert.Equal("-e", command.Args[1]);
        Assert.Contains("system attribute \"AIFLOW_TOAST_TEXT\"", command.Args[2]);
        Assert.Contains("system attribute \"AIFLOW_TOAST_TITLE\"", command.Args[2]);
        Assert.Equal(("title", "text"), (command.Env["AIFLOW_TOAST_TITLE"], command.Env["AIFLOW_TOAST_TEXT"]));
    }

    [Fact]
    public void Linux_uses_notify_send_when_there_is_one_and_nothing_otherwise()
    {
        On("linux").Toast("title", "text");
        Assert.Equal(["/bin/notify-send", "title", "text"], Assert.Single(_run).Args);

        _found.Remove("notify-send");
        _run.Clear();
        On("linux").Toast("title", "text");
        Assert.Empty(_run);
    }

    [Fact]
    public void A_program_that_cannot_be_started_is_a_notification_that_is_not_shown()
    {
        var notifier = new Notifier("linux", _ => "x", _ => throw new FileNotFoundException());

        notifier.Toast("t", "x");
    }

    [Fact]
    public void Show_tells_each_item_and_one_summary_for_more_than_three()
    {
        var notifier = On("linux");
        List<ToastItem> few = [.. Enumerable.Range(1, 3).Select(i => new ToastItem("aiflow", $"n{i}", null, [], false, null))];

        notifier.Show(few);
        Assert.Equal(["n1", "n2", "n3"], _run.Select(c => c.Args[2]));

        _run.Clear();
        notifier.Show([.. few, new ToastItem("aiflow", "n4", null, [], false, null)]);
        Assert.Single(_run);
    }

    [Fact]
    public void Clear_removes_by_tag_and_group_on_windows_only()
    {
        On("windows").Clear(("a", "p1"));

        var command = Assert.Single(_run);
        Assert.Equal(Notifier.ClearScript(Notifier.PowerShellApp), command.Args[6]);
        Assert.Contains("History.Remove", command.Args[6]);
        Assert.Equal(("a", "p1"), (command.Env["AIFLOW_TOAST_TAG"], command.Env["AIFLOW_TOAST_GROUP"]));

        _run.Clear();
        On("macos").Clear(("a", "p1"));
        On("linux").Clear(("a", "p1"));
        Assert.Empty(_run);
    }

    [Fact]
    public void Clear_without_powershell_does_nothing()
    {
        _found.Clear();

        On("windows").Clear(("a", "p1"));

        Assert.Empty(_run);
    }

    [Fact]
    public void Plan_of_a_goal_task_approved_by_the_queue_wakes_nobody()
    {
        var events = new List<JsonObject>
        {
            new() { ["kind"] = "goal_plan", ["task"] = "a", ["text"] = "план задачи цели" },
            new() { ["kind"] = "goal_round", ["task"] = "g", ["text"] = "раунд" },
        };

        Assert.Empty(ToastTexts.Items([], events));
    }

    [Fact]
    public void Reached_goal_is_told_with_its_text_and_failed_after_merge_loud_without_a_task_tag()
    {
        var reached = new JsonObject { ["kind"] = "goal_done", ["task"] = "g", ["text"] = "g: заметки работают" };
        var failed = new JsonObject { ["kind"] = "after_merge_failed", ["task"] = "a", ["text"] = "«deploy» не прошла" };

        var items = ToastTexts.Items([], [reached, failed]);

        Assert.Contains("заметки работают", items[0].Text);
        Assert.Equal([(true, null)], items.Skip(1).Select(i => (i.Loud, i.Tag)));
    }
}
