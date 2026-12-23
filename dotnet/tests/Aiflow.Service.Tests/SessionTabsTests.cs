using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Service.Desktop;
using Aiflow.Tools;

namespace Aiflow.Service.Tests;

/// <summary>The session tabs and windows of the desktop: what is started where, and which window comes forward.</summary>
public sealed class SessionTabsTests : PanelCase
{
    private SessionTabs Tabs => new(Seams);

    private string LastSession => Launched[^1].Args[^1];

    private static JsonObject Sessions(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void Title_is_the_task_name_and_safe_for_the_terminal()
    {
        var title = SessionTabs.SessionTitle(new JsonObject { ["id"] = "csv-export", ["title"] = "Экспорт; в \"CSV\" & <b>" }, "abc123");

        Assert.StartsWith("csv-export: Экспорт", title, StringComparison.Ordinal);
        foreach (var ch in ";\"&<>|")
        {
            Assert.DoesNotContain(ch, title);
        }

        Assert.Equal("a", SessionTabs.SessionTitle(new JsonObject { ["id"] = "a", ["title"] = "a" }, "s1"));
        Assert.Equal("aiflow s1", SessionTabs.SessionTitle(null, "s1"));
        Assert.Equal("webshop", SessionTabs.SessionTitle(new JsonObject { ["id"] = "webshop" }, "abc"));
        Assert.True(SessionTabs.SessionTitle(new JsonObject { ["id"] = "a", ["title"] = new string('я', 200) }, "s1").Length <= 60);
        Assert.Equal("a: b · s12345", SessionTabs.TaskTabTitle(new JsonObject { ["id"] = "a", ["title"] = "b" }, "s1234567"));
        // two sessions of one CLI have two tabs: the id without the CLI in front of it
        Assert.Equal("a: b · 1a2b3c", SessionTabs.TaskTabTitle(new JsonObject { ["id"] = "a", ["title"] = "b" }, "claude-1a2b3c4d"));
    }

    [Fact]
    public void Tab_of_the_person_comes_forward_when_it_is_open()
    {
        Windows.Open.Add("a · s1");

        Assert.Equal("уже открытой вкладке", Tabs.OpenTerminal(Root, "s1", "a · s1"));
        Assert.Empty(Launched);

        Assert.Equal("вкладке Windows Terminal", Tabs.OpenTerminal(Root, "s2", "a · s2"));
        Assert.Equal([("a · s1", false), ("a · s2", false), ("a · s2", false)], Windows.Focused);
        var launch = Assert.Single(Launched);
        Assert.Equal(
            ["wt.exe", "-w", "aiflow", "new-tab", "-d", Root, "--title", "a · s2", "--suppressApplicationTitle", .. Tabs.PanelCommand("s2")],
            launch.Args);
        Assert.Equal("1", launch.Env!["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"]);
    }

    [Fact]
    public void Without_windows_terminal_a_cmd_window_opens()
    {
        Programs.Clear();

        Assert.Equal("cmd", Tabs.OpenTerminal(Root, "s1", "a · s1"));

        Assert.Equal(["cmd", "/c", "start", "a · s1", "/D", Root, .. Tabs.PanelCommand("s1")], Assert.Single(Launched).Args);
    }

    [Fact]
    public void Linux_and_macos_open_their_terminals()
    {
        Programs.Clear();
        Programs.Add("xterm");
        var linux = new SessionTabs(Seams with { Platform = "linux" });
        var command = string.Join(' ', Tabs.PanelCommand("s1").Select(SessionTabs.ShQuote));

        Assert.Equal("xterm", linux.OpenTerminal("/work/my shop", "s1"));
        Assert.Equal(["xterm", "-e", "sh", "-c", $"cd '/work/my shop' && {command}"], Launched[^1].Args);

        Assert.Equal("Terminal", new SessionTabs(Seams with { Platform = "macos" }).OpenTerminal("/work", "s1"));
        Assert.Equal(["osascript", "-e", $"tell application \"Terminal\" to do script \"cd /work && {command.Replace("\\", "\\\\")}\"",
            "-e", "tell application \"Terminal\" to activate"], Launched[^1].Args);

        Programs.Clear();
        var error = Assert.Throws<AiflowError>(() => linux.OpenTerminal("/work", "s1"));
        Assert.Equal("не нашёл терминал; выполните вручную: claude --resume s1", error.Message);
    }

    [Fact]
    public void Session_id_and_reviewer_need_their_checks()
    {
        Assert.Throws<AiflowError>(() => Tabs.OpenTerminal(Root, "s1 & del"));

        OpencodeFound = false;
        Assert.Throws<AiflowError>(() => Tabs.OpenTerminal(Root, "r1", tool: "opencode"));
        OpencodeFound = true;
        Tabs.OpenTerminal(Root, "r1", "ревьюер a", tool: "opencode");
        Assert.Equal(["opencode", "-s", "r1"], Launched[^1].Args.TakeLast(3));
    }

    [Fact]
    public void Stopped_session_opens_the_session_that_continues_it()
    {
        Add("a", new JsonObject
        {
            ["state"] = "plan_review",
            ["sessions"] = Sessions("""
                {"planner": [{"id": "p1", "session_id": "uuid-p1"},
                             {"id": "p2", "session_id": "uuid-p2", "why": "plan_check"},
                             {"id": "p3", "session_id": "uuid-p3", "why": "amend", "continues": "p2"},
                             {"id": "claude-00000004", "session_id": "uuid-p3", "tool": "claude", "why": "amend", "continues": "p3"}]}
                """),
        });
        const string Live = "claude-00000004"; // the wake of this version took the conversation of the old p3
        Claude.Sessions[Live] = new JsonObject { ["state"] = "done" };

        var (status, body) = Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = "p2" });
        Assert.Equal((200, Live, $"aiflow session-events {Live} --chat"), (status, JsonRead.AsString(body["moved"]), JsonRead.AsString(body["command"])));
        Assert.Equal(Live, JsonRead.AsString(Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = "p1" }).Body["moved"]));
        Assert.False(Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = Live }).Body.ContainsKey("moved"));
        Assert.Equal([Live, Live, Live], Launched.Select(l => l.Args[^2]));
    }

    [Fact]
    public void Session_that_nothing_continues_is_resumed_in_the_task_worktree()
    {
        Add("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = Sessions("""
                {"planner": [{"id": "p1", "session_id": "uuid-p1"}],
                 "worker": [{"id": "w1", "session_id": "uuid-w1"}, {"id": "w2", "session_id": "uuid-w2"}]}
                """),
        });
        var tree = Path.Combine(Root, ".claude", "worktrees", "a");

        Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = "w1" });
        Assert.Equal((Root, "uuid-w1", "--resume"), (Launched[^1].Cwd, LastSession, Launched[^1].Args[^2]));

        Directory.CreateDirectory(tree);
        Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = "w1" });
        Assert.Equal((tree, "uuid-w1"), (Launched[^1].Cwd, LastSession));
        Assert.Equal("w1", JsonRead.AsString(SessionTabs.ContinuedBy(Store.Task("a"), "w1")!["id"]));
        Assert.Null(SessionTabs.ContinuedBy(Store.Task("a"), "zzz"));
    }

    [Theory]
    [InlineData("designing", null, "claude-000000d1")]
    [InlineData("needs_human", "designing", "claude-000000d1")] // the designer stopped with a question
    [InlineData("planning", null, "claude-000000a1")]
    [InlineData("needs_human", "planning", "claude-000000a1")]
    public void Session_of_the_design_stage_is_the_designers(string state, string? before, string expected)
    {
        Add("a", new JsonObject
        {
            ["state"] = state,
            ["history"] = before is null ? [] : new JsonArray(new JsonObject { ["from"] = before, ["to"] = state }),
            ["sessions"] = Sessions("""
                {"planner": [{"id": "claude-000000a1", "session_id": "uuid-p1", "tool": "claude"}],
                 "designer": [{"id": "claude-000000d1", "session_id": "uuid-d1", "tool": "claude"}]}
                """),
        });
        Claude.Sessions["claude-000000a1"] = new JsonObject { ["state"] = "done" };
        Claude.Sessions["claude-000000d1"] = new JsonObject { ["state"] = "done" };

        Assert.Equal($"aiflow session-events {expected} --chat", JsonRead.AsString(Run("open_session", new JsonObject { ["id"] = "a" }).Body["command"]));
        // the designer's chat opens by its id at any state
        Assert.Equal(200, Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = "claude-000000d1" }).Status);
    }

    [Fact]
    public void Design_stage_without_an_earlier_planner_opens_the_designer()
    {
        Add("a", new JsonObject
        {
            ["state"] = "designing",
            ["sessions"] = Sessions("""{"designer": [{"id": "claude-000000d1", "session_id": "uuid-d1", "tool": "claude"}]}"""),
        });
        Claude.Sessions["claude-000000d1"] = new JsonObject { ["state"] = "working" };

        Assert.Equal("aiflow session-events claude-000000d1 --chat", JsonRead.AsString(Run("open_session", new JsonObject { ["id"] = "a" }).Body["command"]));
    }

    [Fact]
    public void Self_executed_session_is_continued_in_the_worker_list()
    {
        // the planner session is in both lists; the wake of the worker continued it in the worker list only
        var t = new JsonObject
        {
            ["sessions"] = Sessions("""
                {"planner": [{"id": "p1", "session_id": "uuid-p1"}],
                 "worker": [{"id": "p1", "session_id": "uuid-p1"}, {"id": "p2", "session_id": "uuid-p2", "continues": "p1", "why": "review_fix"}]}
                """),
        };
        Assert.Equal("p2", JsonRead.AsString(SessionTabs.ContinuedBy(t, "p1")!["id"]));
        Assert.Equal("p2", JsonRead.AsString(SessionTabs.ContinuedBy(t, "p2")!["id"]));
    }

    [Fact]
    public void A_live_session_opens_its_chat_and_an_old_one_its_conversation()
    {
        Add("a", new JsonObject
        {
            ["state"] = "in_review",
            ["sessions"] = Sessions("""
                {"planner": [{"id": "p1", "name": "planner: a", "session_id": "uuid-p1"}],
                 "worker": [{"id": "claude-0000000a", "name": "worker: a", "session_id": "uuid-w1", "tool": "claude"}]}
                """),
        });
        Claude.Sessions["claude-0000000a"] = new JsonObject { ["state"] = "working" };

        var live = Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = "claude-0000000a" }).Body;
        Assert.Equal("aiflow session-events claude-0000000a --chat", JsonRead.AsString(live["command"]));
        Assert.Equal(["session-events", "claude-0000000a", "--chat"], Launched[^1].Args.TakeLast(3));

        // a background session of an older version: the queue did not wake it since, nothing continues it
        var old = Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = "p1" }).Body;
        Assert.Equal("claude --resume uuid-p1", JsonRead.AsString(old["command"]));
        Assert.Equal(["--resume", "uuid-p1"], Launched[^1].Args.TakeLast(2));

        Assert.Equal(200, Run("open_session", new JsonObject { ["id"] = "a" }).Status); // without sid: the last session
        Assert.Equal("claude-0000000a", Launched[^1].Args[^2]);
    }

    [Fact]
    public void A_terminal_that_does_not_open_answers_the_command_to_type()
    {
        Add("a", new JsonObject
        {
            ["state"] = "in_review",
            ["sessions"] = Sessions("""
                {"planner": [{"id": "p1", "session_id": "uuid-p1"}], "worker": [{"id": "claude-0000000a", "session_id": "uuid-w1"}]}
                """),
        });
        Seams = Seams with { Launch = _ => throw new System.ComponentModel.Win32Exception("no such program") };

        var (status, body) = Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = "claude-0000000a" });
        Assert.Equal((400, "aiflow session-events claude-0000000a --chat"), (status, JsonRead.AsString(body["command"])));
        Assert.Contains("no such program", JsonRead.AsString(body["error"]), StringComparison.Ordinal);

        (status, body) = Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = "p1" });
        Assert.Equal((400, "claude --resume uuid-p1"), (status, JsonRead.AsString(body["command"])));

        (status, body) = Run("open_orchestrator");
        Assert.Equal((400, $"aiflow session-events {Assert.Single(Claude.Sessions).Key} --chat"), (status, JsonRead.AsString(body["command"])));
    }

    [Fact]
    public void Open_session_with_a_foreign_sid_or_without_sessions_opens_nothing()
    {
        Add("a", new JsonObject { ["state"] = "in_review", ["sessions"] = Sessions("""{"worker": [{"id": "w1"}]}""") });
        Add("b");

        Assert.Equal(400, Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = "other" }).Status);
        Assert.Equal(400, Run("open_session", new JsonObject { ["id"] = "b" }).Status);
        Assert.Equal(400, Run("open_reviewer", new JsonObject { ["id"] = "b" }).Status);
        Assert.Empty(Launched);
    }

    [Fact]
    public void Reviewer_session_with_sid_opens_opencode_in_the_folder_of_its_run()
    {
        Add("a", new JsonObject { ["state"] = "in_review" });
        var first = Path.Combine(Root, ".claude", "worktrees", "a");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        File.WriteAllText(Path.Combine(Store.Runs, "a", "reviewer.json"), new JsonObject
        {
            ["runs"] = new JsonArray(
                new JsonObject { ["session"] = "r1", ["dir"] = first },
                new JsonObject { ["session"] = "r2", ["dir"] = Path.Combine(Root, "gone") }),
        }.ToJsonString());

        var (status, body) = Run("open_reviewer", new JsonObject { ["id"] = "a", ["sid"] = "r1" });
        Assert.Equal((200, "opencode -s r1"), (status, JsonRead.AsString(body["command"])));
        Assert.Equal(first, Launched[^1].Cwd);
        Assert.Equal(["opencode", "-s", "r1"], Launched[^1].Args.TakeLast(3));

        // the folder of the run is gone: the project root
        Assert.Equal(200, Run("open_reviewer", new JsonObject { ["id"] = "a", ["sid"] = "r2" }).Status);
        Assert.Equal((Root, "r2"), (Launched[^1].Cwd, Launched[^1].Args[^1]));

        Assert.Equal(400, Run("open_reviewer", new JsonObject { ["id"] = "a", ["sid"] = "zzz" }).Status);
        Assert.Equal(2, Launched.Count);
    }

    [Fact]
    public void Reviewer_session_in_the_panel_opens_a_terminal_instead_of_an_external_tab()
    {
        Add("a", new JsonObject { ["state"] = "in_review" });
        var first = Path.Combine(Root, ".claude", "worktrees", "a");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        File.WriteAllText(Path.Combine(Store.Runs, "a", "reviewer.json"), new JsonObject
        {
            ["runs"] = new JsonArray(new JsonObject { ["session"] = "r1", ["dir"] = first }),
        }.ToJsonString());
        var terminals = new FakeTerminals();
        var actions = PanelActions(terminals);

        var (status, body) = Run("open_reviewer", new JsonObject { ["id"] = "a", ["sid"] = "r1", ["target"] = "panel" }, actions: actions);
        Assert.Equal((200, "t1", "reviewer", "r1"),
            (status, JsonRead.AsString(body["terminal"]), JsonRead.AsString(body["kind"]), JsonRead.AsString(body["sid"])));
        var opened = terminals.Opened[0];
        Assert.Equal(["opencode", "-s", "r1"], opened.Command);
        Assert.Equal((first, "a", Key), (opened.Cwd, opened.Task, opened.Project));
        Assert.Empty(Launched);

        Assert.Equal(400, Run("open_reviewer", new JsonObject { ["id"] = "a", ["sid"] = "zzz", ["target"] = "panel" }, actions: actions).Status);
        Assert.Single(terminals.Opened);
    }

    [Fact]
    public void Reviewer_run_in_a_holder_opens_its_events_in_the_panel_and_outside()
    {
        const string Sid = "opencode-0000abcd";
        Add("a", new JsonObject { ["state"] = "in_review" });
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        File.WriteAllText(Path.Combine(Store.Runs, "a", "reviewer.json"), new JsonObject
        {
            ["runs"] = new JsonArray(
                new JsonObject { ["session"] = "ses_old", ["dir"] = Root },
                new JsonObject { ["session"] = "ses_new", ["hosted_sid"] = Sid, ["dir"] = Root }),
        }.ToJsonString());
        var terminals = new FakeTerminals();
        var actions = PanelActions(terminals);

        // the last run, and the same run by its opencode session id and by its holder session
        foreach (var want in (string?[])[null, "ses_new", Sid])
        {
            var request = new JsonObject { ["id"] = "a", ["sid"] = want, ["target"] = "panel" };
            var (status, body) = Run("open_reviewer", request, actions: actions);
            Assert.Equal((200, "reviewer", Sid), (status, JsonRead.AsString(body["kind"]), JsonRead.AsString(body["sid"])));
            Assert.Equal(["session-events", Sid, "--follow"], terminals.Opened[^1].Command.TakeLast(3));
        }

        // outside the panel: the same events
        var outside = Run("open_reviewer", new JsonObject { ["id"] = "a", ["sid"] = "ses_new", ["target"] = "external" }, actions: actions);
        Assert.Equal((200, $"aiflow session-events {Sid} --follow"), (outside.Status, JsonRead.AsString(outside.Body["command"])));
        Assert.Equal(["session-events", Sid, "--follow"], Assert.Single(Launched).Args.TakeLast(3));

        // the run before the holder keeps opencode itself
        Run("open_reviewer", new JsonObject { ["id"] = "a", ["sid"] = "ses_old", ["target"] = "panel" }, actions: actions);
        Assert.Equal(["opencode", "-s", "ses_old"], terminals.Opened[^1].Command);
    }

    [Fact]
    public void Reviewer_with_a_unified_log_opens_as_a_chat_in_the_panel()
    {
        const string Sid = "opencode-0000abcd";
        Add("a", new JsonObject { ["state"] = "in_review" });
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        File.WriteAllText(Path.Combine(Store.Runs, "a", "reviewer.json"), new JsonObject
        {
            ["runs"] = new JsonArray(new JsonObject { ["session"] = "ses_new", ["hosted_sid"] = Sid, ["dir"] = Root }),
        }.ToJsonString());
        HolderRecord(Sid, Root);
        var terminals = new FakeTerminals();
        var actions = PanelActions(terminals);

        foreach (var want in (string?[])[null, "ses_new", Sid])
        {
            var (status, body) = Run("open_reviewer", new JsonObject { ["id"] = "a", ["sid"] = want, ["target"] = "panel" }, actions: actions);
            Assert.Equal((200, "chat", Sid, "reviewer", "a"),
                (status, JsonRead.AsString(body["kind"]), JsonRead.AsString(body["sid"]), JsonRead.AsString(body["role"]), JsonRead.AsString(body["task"])));
        }

        Assert.Empty(terminals.Opened);
        Assert.Empty(Launched);

        // the external terminal keeps the events of the session
        var outside = Run("open_reviewer", new JsonObject { ["id"] = "a", ["sid"] = Sid, ["target"] = "external" }, actions: actions);
        Assert.Equal((200, $"aiflow session-events {Sid} --follow"), (outside.Status, JsonRead.AsString(outside.Body["command"])));
    }

    [Fact]
    public void Running_first_turn_of_the_reviewer_opens_its_events()
    {
        const string Sid = "opencode-0000abcd";
        Add("a", new JsonObject { ["state"] = "in_review" });
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        // the run gets into reviewer.json only when its turn ends
        File.WriteAllText(Path.Combine(Store.Runs, "a", "phase.json"), new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["at"] = Time.Iso(),
            ["phase"] = "reviewer",
            ["session"] = "ses_live",
            ["hosted_sid"] = Sid,
        }.ToJsonString());
        var terminals = new FakeTerminals();
        var actions = PanelActions(terminals);

        foreach (var want in (string[])["ses_live", Sid])
        {
            var (status, body) = Run("open_reviewer", new JsonObject { ["id"] = "a", ["sid"] = want, ["target"] = "panel" }, actions: actions);
            Assert.Equal((200, Sid), (status, JsonRead.AsString(body["sid"])));
            Assert.Equal(["session-events", Sid, "--follow"], terminals.Opened[^1].Command.TakeLast(3));
        }
    }

    [Fact]
    public void Session_of_a_task_with_its_worktree_removed_opens_with_resume()
    {
        Add("a", new JsonObject
        {
            ["state"] = "merged",
            ["worktree_dropped"] = "2026-03-01T09:00:00Z",
            ["sessions"] = Sessions("""{"worker": [{"id": "w1", "session_id": "uuid-w1"}]}"""),
        });

        var (status, body) = Run("open_session", new JsonObject { ["id"] = "a" });

        Assert.Equal((200, "claude --resume uuid-w1"), (status, JsonRead.AsString(body["command"])));
        Assert.Equal(("--resume", "uuid-w1"), (Launched[^1].Args[^2], LastSession));
    }

    [Fact]
    public void Resume_carries_the_session_settings()
    {
        var settings = SessionTabs.SettingsArg();
        Assert.Equal(Path.Combine(AiflowPaths.Home(), "session-settings.json"), settings);
        Assert.Equal(ClaudeEnv.SessionSettings, File.ReadAllText(settings));

        // the panel terminal: --settings before --resume, the id stays the last argument
        Assert.Equal(["claude", "--settings", settings, "--resume", "uuid-1"], Tabs.PanelCommand("uuid-1"));

        // an external tab: the same, and the shell line of linux quotes each argument
        Tabs.OpenTerminal(Root, "uuid-1", "a · uuid-1", tool: "resume");
        Assert.Equal(["claude", "--settings", settings, "--resume", "uuid-1"], Launched[^1].Args.TakeLast(5));
        Programs.Add("xterm");
        Programs.Remove("wt.exe");
        new SessionTabs(Seams with { Platform = "linux" }).OpenTerminal("/work", "uuid-1", tool: "resume");
        Assert.Equal($"cd /work && claude --settings {SessionTabs.ShQuote(settings)} --resume uuid-1", Launched[^1].Args[^1]);
        Assert.Equal("'/my home/session-settings.json'", SessionTabs.ShQuote("/my home/session-settings.json"));
    }

    [Fact]
    public void Orchestrator_chat_opens_a_new_tab_and_a_running_one_reuses_its_tab()
    {
        var (status, body) = Run("open_orchestrator");
        Assert.Equal((200, true), (status, (bool)body["started"]!));
        var sid = Launched[^1].Args[^2];
        Assert.Equal(["session-events", sid, "--chat"], Launched[^1].Args.TakeLast(3));
        var title = SessionTabs.SessionTitle(new JsonObject { ["id"] = Path.GetFileName(Root) }, sid);
        Assert.Equal([(title, true)], Windows.Focused); // only the focus after the start, not a search for an old tab

        Windows.Open.Add(title);
        var again = Run("open_orchestrator");
        Assert.Equal((200, false, "уже открытой вкладке"), (again.Status, (bool)again.Body["started"]!, JsonRead.Str(again.Body["where"])));
        Assert.Single(Launched);
    }

    [Fact]
    public void Real_launch_refuses_a_terminal_that_would_run_a_refused_tool()
    {
        var error = Assert.Throws<FileNotFoundException>(() =>
            Launcher.Start(new DesktopLaunch(["wt.exe", "-w", "aiflow", "new-tab", "claude", "--resume", "s1"], Root)));

        Assert.Equal("claude", error.FileName);
    }

    [Fact]
    public void Explorer_window_is_found_by_folder_name_or_full_path()
    {
        var p = Path.Combine("C:", "work", "web-shop");
        foreach (var title in new[] { "web-shop", "web-shop - File Explorer", "Web-Shop — Проводник", p, $"{p} - File Explorer" })
        {
            Assert.True(Opener.ExplorerTitleMatches(title, p), title);
        }

        foreach (var title in new[] { "web", "web-shop2", "web-shop-old - File Explorer", "Downloads - File Explorer" })
        {
            Assert.False(Opener.ExplorerTitleMatches(title, p), title);
        }
    }

    [Fact]
    public void Model_list_takes_the_names_from_the_opencode_output()
    {
        ModelsOutput = "\u001b[1mopenai/gpt-5\u001b[0m\nnot a model\ndeepseek/deepseek-chat\nopenai/gpt-5\n";
        var models = new OpencodeModels(Root, Seams);

        var (found, none) = models.Get();
        Assert.Equal(["deepseek/deepseek-chat", "openai/gpt-5"], found);
        Assert.Equal(string.Empty, none);

        var failing = new OpencodeModels(Root, Seams with
        {
            Run = (cmd, _, _, _) => new ProcessResult(cmd, 1, string.Empty, "no providers configured"),
        });
        var (items, error) = failing.Get();
        Assert.Empty(items);
        Assert.Equal("opencode models завершился с ошибкой: no providers configured", error);
    }

    [Fact]
    public void Open_session_in_the_panel_opens_a_chat_or_the_old_conversation_in_a_terminal()
    {
        const string Live = "claude-0000000a";
        Add("a", new JsonObject
        {
            ["state"] = "in_review",
            ["sessions"] = Sessions("""
                {"planner": [{"id": "p1", "name": "planner: a", "session_id": "uuid-p1"}],
                 "worker": [{"id": "claude-0000000a", "name": "worker: a", "session_id": "uuid-w1", "tool": "claude"}]}
                """),
        });
        Claude.Sessions[Live] = new JsonObject { ["state"] = "working" };
        HolderRecord(Live, Root, "claude");
        var terminals = new FakeTerminals();
        var actions = PanelActions(terminals);
        JsonObject InPanel(string sid) => new() { ["id"] = "a", ["sid"] = sid, ["target"] = "panel" };

        var (status, body) = Run("open_session", InPanel(Live), actions: actions);
        Assert.Equal((200, "chat", Live, "worker"),
            (status, JsonRead.AsString(body["kind"]), JsonRead.AsString(body["sid"]), JsonRead.AsString(body["role"])));
        Assert.Empty(terminals.Opened);

        var resumed = Run("open_session", InPanel("p1"), actions: actions).Body;
        Assert.Equal(("t1", "resume", "p1"), (JsonRead.AsString(resumed["terminal"]), JsonRead.AsString(resumed["kind"]), JsonRead.AsString(resumed["sid"])));
        var opened = Assert.Single(terminals.Opened);
        Assert.Equal(["claude", "--settings", SessionTabs.SettingsArg(), "--resume", "uuid-p1"], opened.Command);
        Assert.Equal((Root, "a", Key), (opened.Cwd, opened.Task, opened.Project));
        Assert.Equal("1", opened.Environment!["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"]);
        Assert.Empty(Launched);

        // "external", or no target with session_open "terminal": the external terminal
        Assert.Equal(200, Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = Live, ["target"] = "external" }, actions: actions).Status);
        Assert.Null(GlobalSettings.Set(GlobalSettings.SessionOpen, "terminal"));
        Assert.Equal(200, Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = Live }, actions: actions).Status);
        Assert.Equal(2, Launched.Count);
        Assert.Single(terminals.Opened);

        // no target with session_open "panel" (the default): the panel
        Assert.Null(GlobalSettings.Set(GlobalSettings.SessionOpen, "panel"));
        var byDefault = Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = Live }, actions: actions).Body;
        Assert.Equal(("chat", 2), (JsonRead.AsString(byDefault["kind"]), Launched.Count));
    }

    [Fact]
    public void A_codex_session_opens_in_the_session_view_in_the_panel_and_outside()
    {
        const string Sid = "codex-1a2b3c4d";
        Add("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = Sessions("""{"worker": [{"id": "codex-1a2b3c4d", "session_id": "codex-1a2b3c4d", "tool": "codex"}]}"""),
        });
        Aiflow.Tools.Sessions.HostedSessions.Write(new JsonObject
        {
            ["sid"] = Sid,
            ["tool"] = "codex",
            ["thread_id"] = "0199-thread",
            ["root"] = Root,
            ["cwd"] = Root,
            ["status"] = "idle",
        });
        var terminals = new FakeTerminals();
        var actions = PanelActions(terminals);

        var (status, body) = Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = Sid, ["target"] = "panel" }, actions: actions);
        Assert.Equal((200, "attach"), (status, JsonRead.AsString(body["kind"])));
        var opened = Assert.Single(terminals.Opened);
        Assert.Equal(["session-view", Sid], opened.Command.TakeLast(2));
        Assert.Equal(Root, opened.Cwd);

        // outside the panel the command to type by hand is the same console, not a bare `codex resume <thread>`
        (status, body) = Run("open_session", new JsonObject { ["id"] = "a", ["sid"] = Sid, ["target"] = "external" }, actions: actions);
        Assert.Equal((200, $"aiflow session-view {Sid}"), (status, JsonRead.AsString(body["command"])));
        Assert.Single(Launched);
        Assert.Throws<AiflowError>(() => SessionTabs.HostedManual("w1"));
    }

    [Fact]
    public void A_holder_session_opens_as_a_chat_in_the_panel_and_its_rows_say_so()
    {
        const string Sid = "opencode-1a2b3c4d";
        Add("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = Sessions("""{"worker": [{"id": "opencode-1a2b3c4d", "session_id": "ses_1", "tool": "opencode", "started_at": "2026-03-01T09:00:00Z"}]}"""),
        });
        Aiflow.Tools.Sessions.HostedSessions.Write(new JsonObject
        {
            ["sid"] = Sid,
            ["tool"] = "opencode",
            ["runner"] = Aiflow.Tools.Sessions.HolderCli.Runner,
            ["format"] = Aiflow.Tools.Sessions.HolderEvents.Format,
            ["root"] = Root,
            ["cwd"] = Root,
            ["status"] = "stopped",
        });
        var terminals = new FakeTerminals();
        var actions = PanelActions(terminals);

        // chosen in the picker or the last session of the task: the chat, an ended one too; nothing is started
        foreach (var request in (JsonObject[])[new() { ["id"] = "a", ["sid"] = Sid, ["target"] = "panel" }, new() { ["id"] = "a", ["target"] = "panel" }])
        {
            var (status, body) = Run("open_session", request, actions: actions);
            Assert.Equal((200, "chat", Sid, "worker", "a"),
                (status, JsonRead.AsString(body["kind"]), JsonRead.AsString(body["sid"]), JsonRead.AsString(body["role"]), JsonRead.AsString(body["task"])));
        }

        Assert.Empty(terminals.Opened);
        Assert.Empty(Launched);

        var t = Store.Task("a")!;
        var step = Assert.Single(Aiflow.View.ViewState.SessionSteps(Store, t, null)["items"]!.AsArray());
        Assert.True((bool?)step!["chat"]);
        var row = Aiflow.View.ViewState.BuildState(Store)["tasks"]!.AsArray().Single(r => JsonRead.AsString(r!["id"]) == "a")!;
        Assert.True((bool?)Assert.Single(row["sessions"]!.AsArray())!["chat"]);
    }

    [Theory]
    [InlineData("opencode")]
    [InlineData("codex")]
    [InlineData("claude")]
    public void A_task_without_a_session_is_an_empty_chat_when_its_planner_runs_in_the_holder(string tool)
    {
        Add("b");
        var terminals = new FakeTerminals();
        Store.SetConfig("planner_tool", tool);

        var (status, body) = Run("open_session", new JsonObject { ["id"] = "b", ["target"] = "panel" }, actions: PanelActions(terminals));

        Assert.Equal((200, "chat", "planner", "b"), (status, JsonRead.AsString(body["kind"]), JsonRead.AsString(body["role"]), JsonRead.AsString(body["task"])));
        Assert.True(body.ContainsKey("sid"));
        Assert.Null(body["sid"]);
        Assert.Empty(terminals.Opened);

        // a CLI outside the holder keeps the terminal tab that waits for the session
        Store.SetConfig("planner_tool", "custom-gone");
        Assert.Equal("none", JsonRead.AsString(Run("open_session", new JsonObject { ["id"] = "b", ["target"] = "panel" }, actions: PanelActions(terminals)).Body["kind"]));
    }

    // an open holder chat of a coordinator: its record in the unified format, idle (alive, between turns)
    private static void HolderRecord(string sid, string root, string tool = "opencode") => Aiflow.Tools.Sessions.HostedSessions.Write(new JsonObject
    {
        ["sid"] = sid,
        ["tool"] = tool,
        ["runner"] = Aiflow.Tools.Sessions.HolderCli.Runner,
        ["format"] = Aiflow.Tools.Sessions.HolderEvents.Format,
        ["root"] = Aiflow.Tools.ClaudeEnv.NormCase(Path.GetFullPath(root)),
        ["cwd"] = root,
        ["status"] = "idle",
    });

    [Fact]
    public void Project_coordinator_in_the_holder_opens_as_a_coordinator_chat()
    {
        const string Sid = "opencode-5a6b7c8d";
        Store.SetConfig("coordinator_tool", "opencode");
        var cfg = Store.Config();
        string? Setting(string key) => string.IsNullOrWhiteSpace(JsonRead.AsString(cfg[key])) ? null : JsonRead.Str(cfg[key]).Trim();
        AiflowJson.Write(Path.Combine(Store.Runs, "orchestrator_chat.json"), new JsonObject
        {
            ["sid"] = Sid,
            ["session_id"] = Sid,
            ["rev"] = Aiflow.Queue.Coordinator.Rev,
            ["version"] = BuildInfo.Version,
            ["model"] = Setting("coordinator_model"),
            ["effort"] = Setting("coordinator_effort"),
            ["tool"] = "opencode",
        });
        HolderRecord(Sid, Root);
        var terminals = new FakeTerminals();

        var (status, body) = Run("open_orchestrator", new JsonObject { ["target"] = "panel" }, actions: PanelActions(terminals));

        Assert.True(status == 200, body.ToJsonString());
        Assert.Equal(("chat", Sid, "coordinator", (bool?)false),
            (JsonRead.AsString(body["kind"]), JsonRead.AsString(body["sid"]), JsonRead.AsString(body["role"]), (bool?)body["started"]));
        Assert.Empty(terminals.Opened);
    }

    [Fact]
    public void Home_coordinator_in_the_holder_opens_as_a_coordinator_chat()
    {
        const string Sid = "opencode-9e8d7c6b";
        var configPath = Path.Combine(Home, "config.json");
        var config = AiflowJson.Read(configPath) as JsonObject ?? [];
        config["coordinator_tool"] = "opencode";
        AiflowJson.Write(configPath, config);
        AiflowJson.Write(Path.Combine(Home, "coordinator_chat.json"), new JsonObject { ["sid"] = Sid, ["session_id"] = Sid });
        HolderRecord(Sid, Home);
        var terminals = new FakeTerminals();

        var (status, body) = Run("open_orchestrator", new JsonObject { ["home"] = true, ["target"] = "panel", ["project"] = null },
            actions: PanelActions(terminals));

        Assert.True(status == 200, body.ToJsonString());
        Assert.Equal(("chat", Sid, "coordinator", (bool?)false),
            (JsonRead.AsString(body["kind"]), JsonRead.AsString(body["sid"]), JsonRead.AsString(body["role"]), (bool?)body["started"]));
        Assert.Empty(terminals.Opened);
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void Open_session_without_target_follows_the_global_setting_only_where_there_are_terminals()
    {
        Add("a", new JsonObject { ["state"] = "in_review", ["sessions"] = Sessions("""{"worker": [{"id": "w1", "session_id": "uuid-w1"}]}""") });

        // the default is "panel", but this panel has no terminals: the external terminal
        var (status, body) = Run("open_session", new JsonObject { ["id"] = "a" });

        Assert.Equal((200, "claude --resume uuid-w1"), (status, JsonRead.AsString(body["command"])));
        Assert.Single(Launched);
    }

    [Fact]
    public void Open_session_in_the_panel_before_the_session_starts_answers_kind_none()
    {
        Add("b");
        Store.SetConfig("planner_tool", "custom-gone"); // a CLI that aiflow runs in no holder
        var terminals = new FakeTerminals();

        var (status, body) = Run("open_session", new JsonObject { ["id"] = "b", ["target"] = "panel" }, actions: PanelActions(terminals));

        Assert.Equal((200, "none"), (status, JsonRead.AsString(body["kind"])));
        Assert.True(body.ContainsKey("terminal"));
        Assert.Null(body["terminal"]);
        Assert.Empty(terminals.Opened);
        // no target: the default session_open "panel" waits the same way; "terminal" has nothing to open
        Assert.Equal("none", JsonRead.AsString(Run("open_session", new JsonObject { ["id"] = "b" }, actions: PanelActions(terminals)).Body["kind"]));
        Assert.Null(GlobalSettings.Set(GlobalSettings.SessionOpen, "terminal"));
        Assert.Equal(400, Run("open_session", new JsonObject { ["id"] = "b" }, actions: PanelActions(terminals)).Status);
    }

    [Fact]
    public void Panel_target_without_terminals_opens_nothing()
    {
        Add("a", new JsonObject { ["state"] = "in_review", ["sessions"] = Sessions("""{"worker": [{"id": "w1", "session_id": "uuid-w1"}]}""") });

        var (status, _) = Run("open_session", new JsonObject { ["id"] = "a", ["target"] = "panel" });

        Assert.NotEqual(200, status);
        Assert.Empty(Launched);
    }

    [Fact]
    public void Orchestrator_in_the_panel_opens_its_chat()
    {
        Claude.Added = sid => HolderRecord(sid, Root, "claude");
        var terminals = new FakeTerminals();
        var actions = PanelActions(terminals);
        var panel = new JsonObject { ["target"] = "panel" };

        var (status, body) = Run("open_orchestrator", (JsonObject)panel.DeepClone(), actions: actions);
        Assert.Equal((200, "chat", "coordinator", true),
            (status, JsonRead.AsString(body["kind"]), JsonRead.AsString(body["role"]), (bool)body["started"]!));
        var sid = JsonRead.Str(body["sid"]);
        Assert.Equal(sid, Assert.Single(Claude.Sessions).Key);

        var again = Run("open_orchestrator", (JsonObject)panel.DeepClone(), actions: actions).Body; // the running chat
        Assert.Equal((false, sid), ((bool)again["started"]!, JsonRead.Str(again["sid"])));
        Assert.Empty(terminals.Opened);
        Assert.Empty(Launched);
    }

    [Fact]
    public void A_fresh_coordinator_is_refused_during_a_turn_and_its_status_names_the_one_before()
    {
        Claude.Added = sid => HolderRecord(sid, Root, "claude");
        var actions = PanelActions(new FakeTerminals());
        (int Status, JsonObject Body) Open(bool fresh) =>
            Run("open_orchestrator", new JsonObject { ["target"] = "panel", ["fresh"] = fresh }, actions: actions);
        var first = JsonRead.Str(Open(false).Body["sid"]);
        Aiflow.Tools.Sessions.HostedSessions.Append(first, """{"kind":"user","id":"u1","text":"a task"}""");

        Assert.Equal(409, Open(true).Status); // the launched chat is in a turn
        Claude.FinishTurn(first);
        var (status, body) = Open(true);

        Assert.Equal((200, "chat", true), (status, JsonRead.AsString(body["kind"]), (bool)body["started"]!));
        var next = JsonRead.Str(body["sid"]);
        Assert.NotEqual(first, next);
        var feed = new Aiflow.Service.Sessions.SessionFeed().Status(next)!;
        Assert.Equal(first, JsonRead.AsString(feed["previous"]));
        Assert.True(feed.ContainsKey("started_at"));
    }

    [Fact]
    public void A_fresh_home_coordinator_is_refused_during_a_turn_and_its_status_names_the_one_before()
    {
        Claude.Added = sid => HolderRecord(sid, Home, "claude");
        var actions = PanelActions(new FakeTerminals());
        (int Status, JsonObject Body) Open(bool fresh) => Run("open_orchestrator",
            new JsonObject { ["home"] = true, ["target"] = "panel", ["project"] = null, ["fresh"] = fresh }, actions: actions);
        var first = JsonRead.Str(Open(false).Body["sid"]);
        Aiflow.Tools.Sessions.HostedSessions.Append(first, """{"kind":"user","id":"u1","text":"a task"}""");

        Assert.Equal(409, Open(true).Status); // the launched chat is in a turn
        Claude.FinishTurn(first);
        var (status, body) = Open(true);

        Assert.Equal((200, "chat", true), (status, JsonRead.AsString(body["kind"]), (bool)body["started"]!));
        var next = JsonRead.Str(body["sid"]);
        Assert.NotEqual(first, next);
        var feed = new Aiflow.Service.Sessions.SessionFeed().Status(next)!;
        Assert.Equal(first, JsonRead.AsString(feed["previous"]));
        Assert.True(feed.ContainsKey("started_at"));
    }

    [Fact]
    public void Home_coordinator_opens_in_the_home_folder_without_a_project()
    {
        var roots = new List<string>();
        Seams = Seams with { Sessions = root => { roots.Add(root); return Claude.With(root); } };
        Claude.Added = sid => HolderRecord(sid, Home, "claude");
        var terminals = new FakeTerminals();
        var actions = PanelActions(terminals);
        var home = new JsonObject { ["home"] = true, ["target"] = "panel", ["project"] = null };

        var (status, body) = Run("open_orchestrator", (JsonObject)home.DeepClone(), actions: actions);
        Assert.Equal((200, "chat", "coordinator", true),
            (status, JsonRead.AsString(body["kind"]), JsonRead.AsString(body["role"]), (bool)body["started"]!));
        var sid = JsonRead.Str(body["sid"]);
        Assert.Empty(terminals.Opened);
        var launch = Assert.Single(Claude.Launched);
        Assert.Equal(("aiflow-home", null), (JsonRead.AsString(launch["name"]), JsonRead.AsString(launch["agent"])));
        Assert.Equal([Home], roots.Distinct());

        // the chat runs: the same session, no second launch
        var again = Run("open_orchestrator", (JsonObject)home.DeepClone(), actions: actions).Body;
        Assert.Equal((false, sid), ((bool)again["started"]!, JsonRead.Str(again["sid"])));
        Assert.Single(Claude.Launched);
    }

    [Fact]
    public void Home_coordinator_opens_only_in_the_panel()
    {
        Assert.Null(GlobalSettings.Set(GlobalSettings.SessionOpen, "terminal")); // no target: the external terminal
        var (status, _) = Run("open_orchestrator", new JsonObject { ["home"] = true, ["project"] = null },
            actions: PanelActions(new FakeTerminals()));

        Assert.Equal(400, status);
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void Untrusted_home_opens_a_trust_terminal_with_interactive_claude()
    {
        Claude.FailLaunch = true;
        Claude.LaunchOutput = "Workspace not trusted. Run `claude` in the folder once and accept the trust prompt, then retry.";
        var terminals = new FakeTerminals();
        var actions = PanelActions(terminals);
        var home = new JsonObject { ["home"] = true, ["target"] = "panel", ["project"] = null };

        var (status, body) = Run("open_orchestrator", (JsonObject)home.DeepClone(), actions: actions);

        Assert.Equal((200, true, "t1", "trust", Home), (status, (bool)body["trust"]!, JsonRead.AsString(body["terminal"]),
            JsonRead.AsString(body["kind"]), JsonRead.AsString(body["home"])));
        var opened = Assert.Single(terminals.Opened);
        Assert.Equal(("trust", "~home", (string?)null, Home), (opened.Kind, opened.Project, opened.Task, opened.Cwd));
        Assert.Equal(["claude"], opened.Command);
        Assert.Equal("1", opened.Environment!["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"]);
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void Home_coordinator_waits_for_the_trust_answer_without_spawning_and_then_opens()
    {
        Claude.FailLaunch = true;
        Claude.LaunchOutput = "Workspace not trusted.";
        var terminals = new FakeTerminals();
        var actions = PanelActions(terminals);
        var home = new JsonObject { ["home"] = true, ["target"] = "panel", ["project"] = null };
        var config = Directory.CreateTempSubdirectory("aiflow-trust-config-").FullName;
        var old = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        var oldProfile = ClaudeTrust.ProfileDirectory;
        try
        {
            ClaudeTrust.ProfileDirectory = Directory.CreateDirectory(Path.Combine(config, "profile")).FullName;
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", config);
            Run("open_orchestrator", (JsonObject)home.DeepClone(), actions: actions);

            // still untrusted: the same trust terminal, no new terminal and no launch attempt
            var launches = Claude.LaunchCalls;
            var again = Run("open_orchestrator", (JsonObject)home.DeepClone(), actions: actions).Body;
            Assert.Equal((true, "t1"), ((bool)again["trust"]!, JsonRead.AsString(again["terminal"])));
            Assert.Single(terminals.Opened);
            Assert.Equal(launches, Claude.LaunchCalls);
            Assert.False((bool)Run("home_trusted", new JsonObject(), actions: actions).Body["trusted"]!);

            // the user accepted the prompt: the coordinator opens and the trust terminal is killed
            Claude.FailLaunch = false;
            Claude.Added = sid => HolderRecord(sid, Home, "claude");
            File.WriteAllText(Path.Combine(config, ".claude.json"),
                new JsonObject { ["projects"] = new JsonObject { [Home.Replace('\\', '/')] = new JsonObject { ["hasTrustDialogAccepted"] = true } } }.ToJsonString());
            Assert.True((bool)Run("home_trusted", new JsonObject(), actions: actions).Body["trusted"]!);
            var (status, body) = Run("open_orchestrator", (JsonObject)home.DeepClone(), actions: actions);

            Assert.Equal((200, "chat", true), (status, JsonRead.AsString(body["kind"]), (bool)body["started"]!));
            Assert.False(body.ContainsKey("trust"));
            Assert.Equal(["t1"], terminals.Killed);
            Assert.Equal(["trust"], terminals.Opened.Select(r => r.Kind));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", old);
            ClaudeTrust.ProfileDirectory = oldProfile;
            Directory.Delete(config, recursive: true);
        }
    }

    [Fact]
    public void Home_coordinator_launch_failure_that_is_not_about_trust_is_an_error()
    {
        Claude.FailLaunch = true;
        var terminals = new FakeTerminals();

        var (status, body) = Run("open_orchestrator", new JsonObject { ["home"] = true, ["target"] = "panel", ["project"] = null },
            actions: PanelActions(terminals));

        Assert.Equal(400, status);
        Assert.False(body.ContainsKey("trust"));
        Assert.Empty(terminals.Opened);
    }

    private LocalActions PanelActions(FakeTerminals terminals) =>
        PanelHost.ActionsOf(new LocalProjects(() => [Root], Clock), null, () => { }, Seams, terminals);

    /// <summary>A terminal host that records what it was asked to start; each start is a new terminal t1, t2, …</summary>
    private sealed class FakeTerminals : ITerminalHost
    {
        public List<TerminalRequest> Opened { get; } = [];

        public List<string> Killed { get; } = [];

        public TerminalInfo Open(TerminalRequest request)
        {
            Opened.Add(request);
            return new TerminalInfo("t" + Opened.Count, request.Kind, request.Task, request.Project, request.Sid,
                TerminalInfo.Running, null, DateTimeOffset.UnixEpoch);
        }

        public IReadOnlyList<TerminalInfo> List() => Opened
            .Select((r, i) => new TerminalInfo("t" + (i + 1), r.Kind, r.Task, r.Project, r.Sid, TerminalInfo.Running, null, DateTimeOffset.UnixEpoch))
            .Where(t => !Killed.Contains(t.Id))
            .ToList();

        public TerminalInfo? Get(string id) => null;

        public bool Kill(string id)
        {
            Killed.Add(id);
            return true;
        }

        public ITerminalView? View(string id) => null;
    }
}
