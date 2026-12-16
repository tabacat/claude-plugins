using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;

namespace Aiflow.Service.Tests;

public sealed class ToastTextTests : ServiceCase
{
    private static readonly ToastPanel Panel = new("http://127.0.0.1:8765", "p1", "tok",
        "https://example.test/o/r", new Dictionary<string, long> { ["a"] = 7 }, new Dictionary<string, int> { ["q"] = 2 });

    [Fact]
    public void Tag_is_task_and_project_cut_to_64_characters()
    {
        var tag = ToastTexts.Tag(new string('p', 80), new string('t', 80));

        Assert.Equal((new string('t', 64), new string('p', 64)), tag);
        Assert.Equal(("a", "aiflow"), ToastTexts.Tag(null, "a"));
        Assert.Null(ToastTexts.Tag("p", null));
    }

    [Fact]
    public void Link_is_the_panel_with_a_slash_or_the_app_address()
    {
        Assert.Equal("http://127.0.0.1:8765/", ToastTexts.Link(Panel));
        Assert.Equal("aiflow://panel", ToastTexts.Link(Panel with { AppLinks = true }));
        Assert.Null(ToastTexts.Link(Panel with { Url = "" }));
        Assert.Null(ToastTexts.Link(null));
    }

    [Fact]
    public void Ready_plan_gets_approve_open_and_pr_buttons()
    {
        var actions = ToastTexts.Actions(Panel, new JsonObject { ["kind"] = "plan_ready", ["task"] = "a" });

        Assert.Equal([
            ("Одобрить план", "http://127.0.0.1:8765/#approve=a&project=p1&k=tok"),
            ("Открыть чат", "http://127.0.0.1:8765/#open=a&project=p1"),
            ("Открыть PR", "https://example.test/o/r/pull/7"),
        ], actions);
    }

    [Fact]
    public void Plan_with_open_questions_gets_no_approve_button()
    {
        var actions = ToastTexts.Actions(Panel, new JsonObject { ["kind"] = "plan_ready", ["task"] = "q" });

        Assert.Equal(["Открыть чат"], actions.Select(a => a.Label));
    }

    [Fact]
    public void Failed_task_gets_retry_through_the_app_address()
    {
        var actions = ToastTexts.Actions(Panel with { AppLinks = true }, new JsonObject { ["kind"] = "needs_human", ["task"] = "b c" });

        Assert.Equal([
            ("Повторить", "aiflow://retry?id=b%20c&project=p1&k=tok"),
            ("Открыть чат", "aiflow://open?id=b%20c&project=p1"),
        ], actions);
    }

    [Fact]
    public void Red_base_asks_about_the_project()
    {
        var actions = ToastTexts.Actions(Panel, new JsonObject { ["kind"] = "base_red" });

        Assert.Equal([
            ("Поставить починку", "http://127.0.0.1:8765/#fixbase=1&project=p1&k=tok"),
            ("Продолжить ревью", "http://127.0.0.1:8765/#acceptred=1&project=p1&k=tok"),
        ], actions);
    }

    [Fact]
    public void No_runner_notice_is_loud_and_has_no_buttons()
    {
        // nothing to fix or continue here: such a build has no pause integration_red
        Assert.Empty(ToastTexts.Actions(Panel, new JsonObject { ["kind"] = "ci_no_runner", ["text"] = "задания analysis не получили раннер" }));
        Assert.Contains("ci_no_runner", Settings.NotifyKinds);
        Assert.Contains("ci_no_runner", Settings.LoudKinds);
    }

    [Fact]
    public void Without_a_token_there_are_no_signed_buttons()
    {
        var actions = ToastTexts.Actions(Panel with { Token = "" }, new JsonObject { ["kind"] = "plan_ready", ["task"] = "a" });

        Assert.Equal(["Открыть чат", "Открыть PR"], actions.Select(a => a.Label));
    }

    [Fact]
    public void Buttons_are_english_in_english()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");
        Lang.Forget();

        var actions = ToastTexts.Actions(Panel, new JsonObject { ["kind"] = "plan_ready", ["task"] = "a" });

        Assert.Equal(["Approve plan", "Open chat", "Open PR"], actions.Select(a => a.Label));
    }

    [Fact]
    public void Items_cover_the_notified_kinds_with_title_tag_and_sound()
    {
        var events = new List<JsonObject>
        {
            new() { ["kind"] = "plan_ready", ["task"] = "a", ["text"] = "a: план готов" },
            new() { ["kind"] = "paused", ["text"] = "пауза" },
            new() { ["kind"] = "cancelled", ["task"] = "c", ["text"] = "отменена" },
            new() { ["kind"] = "started", ["task"] = "d", ["text"] = "начата" },
            new() { ["kind"] = "after_merge_failed", ["task"] = "e", ["text"] = "после слияния" },
        };

        var items = ToastTexts.Items([], events, "proj", Panel);

        Assert.Equal(["a: план готов", "пауза", "после слияния"], items.Select(i => i.Text));
        Assert.All(items, i => Assert.Equal("aiflow · proj", i.Title));
        Assert.Equal([true, false, true], items.Select(i => i.Loud));
        Assert.Equal([("a", "p1"), null, null], items.Select(i => i.Tag));
    }

    [Fact]
    public void Short_removes_markdown_markup()
    {
        Assert.Equal("Plan is ready: see the link and code now", ToastTexts.Short("**Plan** is *ready*: see [the link](https://x.y/z) and `code` now"));
        Assert.Equal("first item", ToastTexts.Short("- first item"));
        Assert.Equal("Title", ToastTexts.Short("## Title"));
    }

    [Fact]
    public void Short_cuts_before_the_questions()
    {
        Assert.Equal("План готов", ToastTexts.Short("План готов\n\n## Вопросы\n1. Что делать?"));
        Assert.Equal("Plan ready", ToastTexts.Short("Plan ready\nWhich option do you want?\nmore"));
        Assert.Equal("Plan ready", ToastTexts.Short("Plan ready\n\n## Open questions\n1. a"));
        Assert.Equal("Plan ready", ToastTexts.Short("Plan ready\n\nThe planner has questions for you: 2\n1. a"));
        Assert.Equal("Plan ready", ToastTexts.Short("Plan ready\n\n1. **Вопрос** про ветку"));
    }

    [Fact]
    public void Short_keeps_the_first_paragraph_and_folds_newlines()
    {
        Assert.Equal("one two", ToastTexts.Short("one\ntwo\n\nthree"));
    }

    [Fact]
    public void Short_falls_back_when_the_text_starts_with_questions()
    {
        Assert.Equal("Вопросы к плану", ToastTexts.Short("Вопросы к плану\n1. a\n2. b"));
        Assert.Equal("Which one?", ToastTexts.Short("Which one?"));
    }

    [Fact]
    public void Short_is_at_most_120_characters_at_a_word()
    {
        var text = string.Join(' ', Enumerable.Repeat("слово", 60));
        var result = ToastTexts.Short(text);

        Assert.True(result.Length <= 120);
        Assert.EndsWith("слово…", result);
    }

    [Fact]
    public void Items_use_the_short_text()
    {
        var items = ToastTexts.Items([], [new JsonObject { ["kind"] = "plan_ready", ["task"] = "a", ["text"] = "**Готово**\n\nВопросы:\n- a?" }]);

        Assert.Equal("Готово", Assert.Single(items).Text);
    }

    [Fact]
    public void Items_are_off_with_desktop_notify_false()
    {
        var items = ToastTexts.Items(new JsonObject { ["desktop_notify"] = false },
            [new JsonObject { ["kind"] = "plan_ready", ["task"] = "a", ["text"] = "x" }]);

        Assert.Empty(items);
    }

    [Fact]
    public void Xml_escapes_texts_and_quotes_attributes()
    {
        var xml = ToastTexts.Xml("a & b", "<x>", "http://h/#a=1&b=\"2\"", [("Say \"hi\"", "u'1\"")], loud: false);

        Assert.Equal(
            "<toast activationType=\"protocol\" launch='http://h/#a=1&amp;b=\"2\"'><visual><binding template=\"ToastGeneric\">"
            + "<text>a &amp; b</text><text>&lt;x&gt;</text></binding></visual><audio silent=\"true\"/>"
            + "<actions><action content='Say \"hi\"' activationType=\"protocol\" arguments=\"u'1&quot;\"/></actions></toast>",
            xml);
    }

    [Fact]
    public void Loud_xml_without_link_and_buttons_is_plain()
    {
        Assert.Equal("<toast><visual><binding template=\"ToastGeneric\"><text>t</text><text>x</text></binding></visual></toast>",
            ToastTexts.Xml("t", "x", null, null, loud: true));
    }

    [Fact]
    public void More_than_three_items_become_one_summary()
    {
        var items = Enumerable.Range(0, 4)
            .Select(i => new ToastItem("aiflow · p", $"e{i}", "http://l/", [], i == 0, null)).ToList();

        var shown = Assert.Single(ToastTexts.Batch(items));

        Assert.Equal("aiflow · p", shown.Title);
        Assert.Equal("Событий: 4, из них ждут вашего ответа: 1. Подробности в панели", shown.Text);
        Assert.True(shown.Loud);
        Assert.Equal("http://l/", shown.Link);
        Assert.Equal(3, ToastTexts.Batch(items[..3]).Count);
    }
}

public sealed class ToastQueueTests : ServiceCase
{
    private static ToastItem Item(string task) =>
        new("aiflow", $"{task}: план готов", null, [], true, (task, "p1"));

    private double Now => ToastQueue.Seconds(Clock);

    [Fact]
    public void Task_handled_before_the_flush_is_not_shown_and_nothing_is_cleared()
    {
        var queue = new ToastQueue(Seams, new ChangeFeed());
        queue.Add([Item("a"), Item("b")]);

        queue.Handled("p1", "a");
        queue.Flush();

        Assert.Equal(["b: план готов"], Assert.Single(Shown).Select(i => i.Text));
        Assert.Empty(Cleared);
    }

    [Fact]
    public void Action_shortly_before_the_event_counts_and_long_before_does_not()
    {
        var queue = new ToastQueue(Seams, new ChangeFeed());
        queue.Handled("p1", "a");

        Assert.True(queue.HandledSince(("a", "p1"), Now + 80));
        Assert.False(queue.HandledSince(("a", "p1"), Now + 150));
        Assert.False(queue.HandledSince(null, Now));
    }

    [Fact]
    public void Shown_notification_is_cleared_once()
    {
        var queue = new ToastQueue(Seams, new ChangeFeed());
        queue.Add([Item("a")]);
        queue.Flush();

        queue.Handled("p1", "a");
        queue.Handled("p1", "a");

        Assert.Equal([("a", "p1")], Cleared);
    }

    [Fact]
    public void Flush_moves_the_generation_before_showing()
    {
        var feed = new ChangeFeed();
        var seen = -1;
        var queue = new ToastQueue(Seams with { ShowToasts = _ => seen = feed.Current }, feed);
        queue.Add([Item("a")]);

        queue.Flush();

        Assert.Equal(1, seen);
    }

    [Fact]
    public void After_a_sleep_notifications_wait_the_quiet_time_and_come_together()
    {
        var queue = new ToastQueue(Seams, new ChangeFeed());
        queue.Loop();
        Clock.Now += TimeSpan.FromSeconds(ToastQueue.WakeGap + 10);
        queue.Loop();
        queue.Add([Item("a")]);

        queue.Flush();
        Assert.True(queue.Quiet());
        Assert.Empty(Shown);

        Clock.Now += TimeSpan.FromSeconds(ToastQueue.WakeQuiet + 1);
        queue.Add([Item("b")]);
        queue.Flush();

        Assert.False(queue.Quiet());
        Assert.Equal(["a: план готов", "b: план готов"], Assert.Single(Shown).Select(i => i.Text));
    }

    [Fact]
    public void Usual_round_is_not_a_sleep()
    {
        var queue = new ToastQueue(Seams, new ChangeFeed());
        queue.Loop();
        Clock.Now += TimeSpan.FromSeconds(5);
        queue.Loop();

        Assert.False(queue.Quiet());
    }
}
