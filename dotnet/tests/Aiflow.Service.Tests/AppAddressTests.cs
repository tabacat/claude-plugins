using System.Text.Json.Nodes;

namespace Aiflow.Service.Tests;

/// <summary>An <c>aiflow://</c> address of a notification: the click, the buttons, the token and the result told by a notification.</summary>
public abstract class AddressCase : ServiceCase
{
    protected readonly List<string> _windows = [];
    protected readonly List<(string Base, string Action, string Tid, string Project, string? Extra)> _actions = [];
    protected (bool Ok, string Error, JsonObject Data) _answer = (true, string.Empty, new JsonObject());

    /// <summary>The desktop windows: the foreground grants of the address.</summary>
    protected readonly FakeWindows _desktop = new();

    /// <summary>The grants made before each panel action.</summary>
    protected readonly List<int> _grantsAtAction = [];

    /// <summary>The pid of the running service (null: none).</summary>
    protected int? _servicePid = 4242;

    protected AddressCase(string lang) : base(lang)
    {
        Seams = Seams with
        {
            OpenWindow = url =>
            {
                _windows.Add(url);
                return "браузер";
            },
            Windows = _desktop,
        };
    }

    protected AppAddress Address(string panel = "http://127.0.0.1:8765/") => new(Seams, () => panel,
        (b, action, tid, project, extra) =>
        {
            _grantsAtAction.Add(_desktop.Grants.Count);
            _actions.Add((b, action, tid, project, extra?.ToJsonString()));
            return _answer;
        }, () => "tok", servicePid: () => _servicePid);

    protected ToastItem OnlyToast() => Assert.Single(Assert.Single(Shown));
}

/// <summary><see cref="AppAddress"/> in Russian, also the buttons of a red base branch.</summary>
public sealed class AppAddressTests() : AddressCase("ru")
{

    [Fact]
    public void Click_on_the_notification_opens_the_panel()
    {
        Assert.Equal(0, Address().Open("aiflow://panel"));
        Assert.Equal(0, Address().Open("aiflow:"));

        Assert.Equal(["http://127.0.0.1:8765/", "http://127.0.0.1:8765/"], _windows);
        Assert.Empty(_actions);
    }

    [Fact]
    public void The_window_opens_through_the_show_of_the_service_when_given()
    {
        var shown = new List<string>();
        var address = new AppAddress(Seams, () => "http://127.0.0.1:8765/", (_, _, _, _, _) => _answer, () => "tok",
            url =>
            {
                shown.Add(url);
                return "окно aiflow";
            });

        Assert.Equal(0, address.Open("aiflow://panel"));

        Assert.Equal(["http://127.0.0.1:8765/"], shown);
        Assert.Empty(_windows);
    }

    [Fact]
    public void Without_a_panel_nothing_is_done()
    {
        Assert.Equal(1, Address("").Open("aiflow://panel"));
        Assert.Empty(_windows);
    }

    [Fact]
    public void Address_is_written_to_the_service_log_without_the_token()
    {
        Address().Open("aiflow://approve?id=a&project=p1&k=tok");

        Assert.Contains("адрес из уведомления: approve a", LogText.ToString());
        Assert.DoesNotContain("tok", LogText.ToString());
    }

    [Fact]
    public void Approve_is_done_by_the_service_and_the_result_is_said()
    {
        _answer = (true, string.Empty, new JsonObject { ["ok"] = true, ["undo"] = "c1" });

        var code = Address().Open("aiflow://approve?id=a&project=p1&k=tok");

        Assert.Equal(0, code);
        Assert.Equal([("http://127.0.0.1:8765/", "approve", "a", "p1", "{\"later\":true}")], _actions);
        var toast = OnlyToast();
        Assert.Equal("aiflow", toast.Title);
        Assert.Equal("a: план будет одобрен на ближайшем проходе очереди", toast.Text);
        Assert.Equal("aiflow://panel", toast.Link);
        Assert.Equal([("Отменить", "aiflow://undo?id=a&project=p1&cid=c1&k=tok")], toast.Actions);
    }

    [Fact]
    public void Retry_is_queued_and_has_no_cancel_button_without_an_undo_id()
    {
        Assert.Equal(0, Address().Open("aiflow://retry?id=a&project=p1&k=tok"));

        Assert.Equal([("http://127.0.0.1:8765/", "retry", "a", "p1", null)], _actions);
        Assert.Equal("a: повтор поставлен в очередь", OnlyToast().Text);
        Assert.Empty(OnlyToast().Actions!);
    }

    [Fact]
    public void Values_of_the_cancel_button_are_escaped()
    {
        _answer = (true, string.Empty, new JsonObject { ["undo"] = "c 1&x" });

        Address().Open("aiflow://approve?id=a%20b&project=p%261&k=tok");

        Assert.Equal("aiflow://undo?id=a%20b&project=p%261&cid=c%201%26x&k=tok", OnlyToast().Actions![0].Url);
    }

    [Fact]
    public void Undo_button_takes_the_action_back()
    {
        _answer = (true, string.Empty, new JsonObject { ["ok"] = true, ["cmd"] = "approve" });

        var code = Address().Open("aiflow://undo?id=a&project=p1&cid=c1&k=tok");

        Assert.Equal(0, code);
        Assert.Equal([("http://127.0.0.1:8765/", "undo", "a", "p1", "{\"value\":\"c1\"}")], _actions);
        Assert.Equal("a: одобрение плана отменено", OnlyToast().Text);
    }

    [Fact]
    public void Undo_of_an_unknown_command_says_cancelled()
    {
        _answer = (true, string.Empty, new JsonObject { ["cmd"] = "other" });

        Address().Open("aiflow://undo?id=a&project=p1&cid=c1&k=tok");

        Assert.Equal("a: отменено", OnlyToast().Text);
    }

    [Fact]
    public void Failed_undo_says_why()
    {
        _answer = (false, "очередь уже выполнила", new JsonObject());

        var code = Address().Open("aiflow://undo?id=a&project=p1&cid=c1&k=tok");

        Assert.Equal(1, code);
        Assert.Contains("отменить не получилось — очередь уже выполнила", OnlyToast().Text);
    }

    [Theory]
    [InlineData("aiflow://undo?id=a&project=p1&cid=c1&k=bad")]
    [InlineData("aiflow://approve?id=a&project=p1")]
    [InlineData("aiflow://retry?id=a&project=p1&k=to")]
    [InlineData("aiflow://retry?id=a&project=p1&k=tokk")]
    public void Address_without_the_panel_token_does_nothing(string url)
    {
        Assert.Equal(1, Address().Open(url));

        Assert.Empty(_actions);
        Assert.Contains("устарела", OnlyToast().Text);
    }

    [Fact]
    public void Open_chat_needs_no_token_and_says_nothing()
    {
        Assert.Equal(0, Address().Open("aiflow://open?id=a&project=p1"));

        Assert.Equal([("http://127.0.0.1:8765/", "open_session", "a", "p1", null)], _actions);
        Assert.Empty(Shown);
        Assert.Empty(_windows);
    }

    [Fact]
    public void Open_chat_passes_the_foreground_to_the_service_before_the_panel_action()
    {
        Address().Open("aiflow://open?id=a&project=p1");

        Assert.Equal(["4242"], _desktop.Grants);
        Assert.Equal([1], _grantsAtAction);
    }

    [Fact]
    public void Without_a_running_service_pid_there_is_no_grant_and_the_action_still_runs()
    {
        _servicePid = null;

        Assert.Equal(0, Address().Open("aiflow://open?id=a&project=p1"));

        Assert.Empty(_desktop.Grants);
        Assert.Single(_actions);
    }

    [Fact]
    public void Open_chat_in_a_panel_terminal_shows_the_panel_at_the_task()
    {
        _answer = (true, string.Empty, new JsonObject { ["ok"] = true, ["terminal"] = "t1" });

        Assert.Equal(0, Address().Open("aiflow://open?id=a&project=p1"));

        Assert.Equal(["http://127.0.0.1:8765/#open=a&project=p1"], _windows);
        Assert.Empty(Shown);
    }

    [Fact]
    public void Open_chat_in_the_panel_without_a_terminal_still_shows_the_panel_at_the_task()
    {
        _answer = (true, string.Empty, new JsonObject { ["ok"] = true, ["terminal"] = null, ["kind"] = "none" });

        Assert.Equal(0, Address().Open("aiflow://open?id=a&project=p1"));

        Assert.Equal(["http://127.0.0.1:8765/#open=a&project=p1"], _windows);
    }

    [Fact]
    public void Open_of_a_hosted_chat_shows_the_panel_at_the_task()
    {
        _answer = (true, string.Empty, new JsonObject { ["ok"] = true, ["kind"] = "chat", ["sid"] = "s1", ["role"] = "worker" });

        Assert.Equal(0, Address().Open("aiflow://open?id=a&project=p1"));

        Assert.Equal(["http://127.0.0.1:8765/#open=a&project=p1"], _windows);
    }

    [Theory]
    [InlineData("""{"kind": "chat", "sid": "s1", "role": "coordinator", "started": true}""")]
    [InlineData("""{"kind": "coordinator", "sid": "s1", "terminal": "t1", "started": false}""")]
    public void Chat_of_a_project_in_the_panel_shows_the_panel_at_the_chat(string answer)
    {
        _answer = (true, string.Empty, (JsonObject)JsonNode.Parse(answer)!);

        Assert.Equal(0, Address().Open("aiflow://chat?project=p1"));

        Assert.Equal([("http://127.0.0.1:8765/", "open_orchestrator", "", "p1", null)], _actions);
        Assert.Equal([1], _grantsAtAction);
        Assert.Equal(["http://127.0.0.1:8765/#chat=1&project=p1"], _windows);
        Assert.Empty(Shown);
    }

    [Fact]
    public void Chat_of_a_project_in_an_external_terminal_shows_no_panel()
    {
        _answer = (true, string.Empty, new JsonObject { ["where"] = "Windows Terminal", ["command"] = "aiflow chat", ["started"] = true });

        Assert.Equal(0, Address().Open("aiflow://chat?project=p1"));

        Assert.Single(_actions);
        Assert.Empty(_windows);
        Assert.Empty(Shown);
    }

    [Fact]
    public void Chat_that_does_not_open_is_said_with_the_reason()
    {
        _answer = (false, "нет проекта", new JsonObject());

        Assert.Equal(1, Address().Open("aiflow://chat?project=p1"));

        Assert.Equal("чат не открылся — нет проекта", OnlyToast().Text);
        Assert.Empty(_windows);
    }

    [Fact]
    public void Open_chat_in_an_external_terminal_shows_no_panel()
    {
        _answer = (true, string.Empty, new JsonObject { ["ok"] = true, ["where"] = "Windows Terminal", ["command"] = "claude" });

        Assert.Equal(0, Address().Open("aiflow://open?id=a&project=p1"));

        Assert.Empty(_windows);
    }

    [Fact]
    public void Open_chat_without_a_session_opens_the_panel_that_waits_for_it()
    {
        _answer = (false, "у задачи нет сессии", new JsonObject());

        Assert.Equal(0, Address().Open("aiflow://open?id=a&project=p1"));

        Assert.Equal(["http://127.0.0.1:8765/#open=a&project=p1"], _windows);
        Assert.Empty(Shown);
    }

    [Fact]
    public void Failure_is_said_with_the_reason()
    {
        _answer = (false, "у задачи есть открытые вопросы планировщика", new JsonObject());

        var code = Address().Open("aiflow://approve?id=a&project=p1&k=tok");

        Assert.Equal(1, code);
        var toast = OnlyToast();
        Assert.Equal("a: не получилось — у задачи есть открытые вопросы планировщика", toast.Text);
        Assert.Equal("aiflow://panel", toast.Link);
        Assert.Empty(toast.Actions!);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8765/#approve=a")]
    [InlineData("aiflow://delete?id=a&k=tok")]
    [InlineData("aiflow://chat")]
    [InlineData("aiflow://approve?k=tok")]
    [InlineData("aiflow://approve?id=&k=tok")]
    [InlineData("file:///c:/x")]
    [InlineData("not an address")]
    public void Other_addresses_are_ignored(string url)
    {
        Assert.Equal(2, Address().Open(url));

        Assert.Empty(_actions);
        Assert.Empty(Shown);
        Assert.Empty(_windows);
    }

    [Fact]
    public void Address_is_read_in_any_case_and_with_surrounding_spaces()
    {
        Assert.Equal(0, Address().Open("  AIFLOW://Open?id=a&project=p1  "));

        Assert.Equal("open_session", _actions[0].Action);
    }

    [Fact]
    public void The_first_value_of_a_repeated_name_wins_and_plus_is_a_space()
    {
        Address().Open("aiflow://open?id=a+b&id=c&project=p1");

        Assert.Equal("a b", _actions[0].Tid);
    }

    [Fact]
    public void Action_may_be_in_the_path()
    {
        Assert.Equal(0, Address().Open("aiflow:///open?id=a&project=p1"));

        Assert.Equal("open_session", _actions[0].Action);
    }

    [Fact]
    public void Red_base_answer_accept_and_fix_are_done_on_the_project()
    {
        Assert.Equal(0, Address().Open("aiflow://acceptred?project=p1&k=tok"));
        Assert.Equal(0, Address().Open("aiflow://fixbase?project=p1&k=tok"));

        Assert.Equal([("accept_red", "", "p1"), ("fix_base", "", "p1")], _actions.Select(a => (a.Action, a.Tid, a.Project)));
        Assert.Contains("ревью и мерж продолжают", Shown[0][0].Text);
        Assert.Contains("задача на починку", Shown[1][0].Text);
        Assert.DoesNotContain(":", Shown[0][0].Text.Split(' ')[0]);
    }

    [Fact]
    public void Red_base_answer_with_a_bad_token_does_nothing()
    {
        Assert.Equal(1, Address().Open("aiflow://acceptred?project=p1&k=bad"));

        Assert.Empty(_actions);
        Assert.Contains("устарела", OnlyToast().Text);
    }

    [Fact]
    public void Red_base_failure_is_said()
    {
        _answer = (false, "нет проекта", new JsonObject());

        Assert.Equal(1, Address().Open("aiflow://fixbase?project=p1&k=tok"));

        Assert.Contains("не получилось", OnlyToast().Text);
    }
}

/// <summary>The same notifications in English.</summary>
public sealed class AppAddressEnglishTests() : AddressCase("en")
{
    [Fact]
    public void Results_are_in_english()
    {
        Assert.Equal(0, Open("aiflow://approve?id=a&project=p1&k=tok"));
        Assert.Equal(0, Open("aiflow://retry?id=a&project=p1&k=tok"));

        Assert.Equal("a: the plan will be approved on the next queue pass", Shown[0][0].Text);
        Assert.Equal("a: retry queued", Shown[1][0].Text);
    }

    [Fact]
    public void Cancel_button_stale_button_and_failure_are_in_english()
    {
        Assert.Equal(1, Open("aiflow://approve?id=a&project=p1&k=bad"));
        Assert.Contains("out of date", Shown[0][0].Text);

        Assert.Equal(1, new AppAddress(Seams, () => "http://127.0.0.1:8765/",
            (_, _, _, _, _) => (false, "no such task", new JsonObject()), () => "tok").Open("aiflow://approve?id=a&project=p1&k=tok"));
        Assert.Equal("a: failed: no such task", Shown[1][0].Text);
    }

    [Fact]
    public void Cancel_button_is_labelled_in_english()
    {
        new AppAddress(Seams, () => "http://127.0.0.1:8765/",
            (_, _, _, _, _) => (true, string.Empty, new JsonObject { ["undo"] = "c1" }), () => "tok")
            .Open("aiflow://approve?id=a&project=p1&k=tok");

        Assert.Equal("Cancel", Shown[0][0].Actions![0].Label);
    }

    private sealed class Refusing : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("refused");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("refused");
    }

    [Fact]
    public void Panel_not_answering_is_told_in_english()
    {
        var (ok, error, _) = new ServiceClient(new Refusing()).PanelAction("http://127.0.0.1:1/", "retry", "a", "p");

        Assert.Equal((false, "the panel does not answer: refused"), (ok, error));
    }

    [Fact]
    public void New_settings_event_is_in_english()
    {
        var path = Path.Combine(Root, ".aiflow", "config.json");
        var cfg = (JsonObject)Aiflow.Core.AiflowJson.Read(path)!;
        cfg["base_fix"] = "auto";
        Aiflow.Core.AiflowJson.Write(path, cfg);

        new ServiceHost(Seams).MigrateConfig(Root);

        var texts = LoggedEvents().Where(e => (string?)e["kind"] == "config").Select(e => (string)e["text"]!).ToList();
        Assert.Contains(texts, t => t.Contains("a setting from an earlier version", StringComparison.Ordinal));
        Assert.DoesNotContain(texts, t => System.Text.RegularExpressions.Regex.IsMatch(t.Split(':')[0], "[А-Яа-яЁё]"));
    }

    [Fact]
    public void Russian_stays_when_the_language_is_set_to_russian()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "ru");
        Aiflow.Core.Lang.Forget();

        Open("aiflow://retry?id=a&project=p1&k=tok");

        Assert.Equal("a: повтор поставлен в очередь", Shown[0][0].Text);
    }

    private int Open(string url) => new AppAddress(Seams, () => "http://127.0.0.1:8765/",
        (_, _, _, _, _) => (true, string.Empty, new JsonObject()), () => "tok").Open(url);
}
