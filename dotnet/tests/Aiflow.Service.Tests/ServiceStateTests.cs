using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Testing;

namespace Aiflow.Service.Tests;

public sealed class ServiceStateTests : ServiceCase
{
    [Fact]
    public void Install_with_projects_keeps_russian()
    {
        new ServiceClient(clock: Clock).Register(Root);

        Assert.Equal("ru", new ServiceState(Seams).SettleLang());
        Assert.Equal("ru", JsonRead.Str(((JsonObject)AiflowJson.Read(Path.Combine(Home, "config.json"))!)["lang"]));
    }

    [Fact]
    public void New_install_gets_english_and_a_chosen_language_stays()
    {
        Assert.Equal("en", new ServiceState(Seams).SettleLang());

        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["lang"] = "ru" });
        new ServiceState(Seams).SettleLang();

        Assert.Equal("ru", JsonRead.Str(((JsonObject)AiflowJson.Read(Path.Combine(Home, "config.json"))!)["lang"]));
    }

    [Fact]
    public void Unknown_language_is_refused()
    {
        var e = Assert.Throws<AiflowError>(() => ServiceState.SetLang("de"));

        Assert.Equal("неизвестный язык 'de': en или ru", e.Message);
    }

    [Theory]
    [InlineData("1.2.0", "1.10.0", -1)]
    [InlineData("1.2", "1.2.0", -1)]
    [InlineData("2.0.0", "1.9.9", 1)]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData("x.1", "0", 0)]
    [InlineData("2.3.0-13.gabc1234", "2.3.0-12.gfff0000", 1)]
    [InlineData("2.3.0-9.gabc1234", "2.3.0-12.gabc1234", -1)]
    [InlineData("2.3.0", "2.3.0-99.gabc1234", 1)]
    [InlineData("2.3.0-1.gabc1234", "2.2.40", 1)]
    [InlineData("2.3.0-1.gabc1234", "2.3.0-1.gabc1234", 0)]
    [InlineData("2.3.0-1.gabc1234+meta", "2.3.0-1.gabc1234", 0)]
    [InlineData("1.0.0-1", "1.0.0-alpha", -1)]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-beta", "1.0.0-alpha", 1)]
    public void Versions_compare_as_numbers(string a, string b, int sign)
    {
        Assert.Equal(sign, Math.Sign(ServiceState.CompareVersions(a, b)));
    }

    [Fact]
    public void Service_compares_the_full_build_and_falls_back_to_the_numeric_version()
    {
        var own = "2.3.0-13.gabc1234";

        Assert.True(ServiceState.OlderService(new JsonObject { ["version"] = "2.3.0", ["build"] = "2.3.0-12.gabc1234" }, own));
        Assert.False(ServiceState.OlderService(new JsonObject { ["version"] = "2.3.0", ["build"] = "2.3.0-14.gabc1234" }, own));
        Assert.False(ServiceState.OlderService(new JsonObject { ["version"] = "2.3.0", ["build"] = "2.3.0" }, own));
        // an old service without build: its numeric version against the numeric part of this app
        Assert.True(ServiceState.OlderService(new JsonObject { ["version"] = "2.2.16" }, own));
        Assert.False(ServiceState.OlderService(new JsonObject { ["version"] = "2.3.0" }, own));
        Assert.False(ServiceState.OlderService(null, own));

        var state = new ServiceState(Seams with { OwnVersion = own });
        Assert.True(state.Outdated(new JsonObject { ["version"] = "2.3.0", ["build"] = "2.3.0-12.gabc1234" }));
    }

    [Fact]
    public void Service_older_than_this_app_is_outdated()
    {
        var state = new ServiceState(Seams with { OwnVersion = "1.3.0" });

        Assert.True(state.Outdated(new JsonObject { ["version"] = "1.2.0" }));
        Assert.False(state.Outdated(new JsonObject { ["version"] = "1.3.0" }));
        Assert.False(state.Outdated(new JsonObject { ["version"] = "1.4.0" }));
        Assert.False(state.Outdated(new JsonObject { ["pid"] = 1 }));
        Assert.False(state.Outdated(null));
    }

    [Theory]
    [InlineData("1.0.3", "1.0.4", true)]
    [InlineData("1.0.4", "1.0.4", false)]
    [InlineData("1.0.5", "1.0.4", false)]
    [InlineData("0.0.0", "1.0.4", false)]
    [InlineData("1.0.3", "0.0.0", false)]
    [InlineData("", "1.0.4", false)]
    public void A_development_build_never_replaces_and_is_never_replaced(string other, string own, bool older) =>
        Assert.Equal(older, ServiceState.Older(other, own));

    [Fact]
    public void Build_of_prefers_the_build_then_the_version()
    {
        Assert.Equal("abc1234", ServiceState.BuildOf(new JsonObject { ["build"] = "abc1234", ["version"] = "1.0.0" }));
        Assert.Equal("1.0.0", ServiceState.BuildOf(new JsonObject { ["version"] = "1.0.0" }));
        Assert.Equal("?", ServiceState.BuildOf(new JsonObject()));
    }

    [Fact]
    public void Stop_without_a_service_marks_it_down_and_answers_false()
    {
        var state = new ServiceState(Seams);

        Assert.False(state.Stop());
        Assert.True(ServiceState.StoppedByUser());
        Assert.Empty(Killed);
    }

    [Fact]
    public void Stop_by_the_user_kills_the_tree_and_removes_the_files()
    {
        FakeRunning();

        Assert.True(new ServiceState(Seams).Stop());

        Assert.Equal([(Environment.ProcessId, true)], Killed);
        Assert.False(File.Exists(Path.Combine(Home, "service.json")));
        Assert.False(File.Exists(Path.Combine(Home, "service.lock")));
    }

    [Fact]
    public void A_stop_that_failed_does_not_mark_the_running_service_as_stopped()
    {
        FakeRunning();

        Assert.False(new ServiceState(Seams with { Kill = (_, _) => false }).Stop());

        Assert.False(ServiceState.StoppedByUser());
        Assert.NotNull(ServiceState.Info());
    }

    [Fact]
    public void Ensure_starts_the_service_through_its_spawn_helper_and_waits_for_it()
    {
        File.WriteAllText(Path.Combine(Home, ServiceState.DownMarker), "x");
        OnStart = () => FakeRunning();

        var data = new ServiceState(Seams).Ensure();

        Assert.Equal(8765, JsonRead.Int(data["port"]));
        Assert.EndsWith(" service --spawn", Assert.Single(Started), StringComparison.Ordinal);
        Assert.False(ServiceState.StoppedByUser());
    }

    [Fact]
    public void Ensure_replaces_an_outdated_service_of_2_0_without_its_children()
    {
        FakeRunning(version: "1.2.0", piped: false);
        OnStart = () => FakeRunning(version: "1.3.0");

        var data = new ServiceState(Seams with { OwnVersion = "1.3.0" }).Ensure();

        Assert.Equal([(Environment.ProcessId, false)], Killed);
        Assert.Equal("1.3.0", JsonRead.Str(data["version"]));
        Assert.Single(Started);
    }

    [Fact]
    public void Ensure_leaves_an_outdated_service_with_the_guard_to_the_new_one()
    {
        FakeRunning(version: "1.2.0");
        OnStart = () => FakeRunning(version: "1.3.0");

        var data = new ServiceState(Seams with { OwnVersion = "1.3.0" }).Ensure();

        Assert.Empty(Killed); // the new service asks the older one to stop
        Assert.Equal("1.3.0", JsonRead.Str(data["version"]));
        Assert.Single(Started);
    }

    [Fact]
    public void Ensure_replaces_an_older_service_that_answers_late()
    {
        // the guard is held, the pipe answers only after the first wait, with an older version
        using var release = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            using var guard = ServiceInstance.Acquire(Home, TimeSpan.FromSeconds(10));
            held.Set();
            release.Wait();
            guard?.ReleaseMutex();
        })
        { IsBackground = true };
        holder.Start();
        held.Wait(TimeSpan.FromSeconds(10));
        ServiceChannel? older = null;
        try
        {
            Seams = Seams with
            {
                Sleep = _ =>
                {
                    Clock.Now += TimeSpan.FromMilliseconds(200);
                    if (older is null)
                    {
                        older = new ServiceChannel(ServiceInstance.PipeName(Home), _ => new JsonObject
                        {
                            ["ok"] = true,
                            ["pid"] = Environment.ProcessId,
                            ["version"] = "1.2.0",
                            ["session"] = ServiceInstance.Session(),
                            ["url"] = "http://127.0.0.1:8765/",
                        });
                        older.Start();
                    }
                },
            };
            OnStart = () =>
            {
                // the new service: the older one ends (its pipe, then its guard) and the new one answers
                older?.Dispose();
                release.Set();
                holder.Join(TimeSpan.FromSeconds(10));
                FakeRunning(version: "1.3.0");
            };

            var data = new ServiceState(Seams with { OwnVersion = "1.3.0" }).Ensure();

            Assert.Equal("1.3.0", JsonRead.Str(data["version"]));
            Assert.Single(Started);
            Assert.Empty(Killed);
        }
        finally
        {
            older?.Dispose();
            release.Set();
        }
    }

    [Fact]
    public void Ensure_of_a_running_service_starts_nothing()
    {
        FakeRunning();

        var data = new ServiceState(Seams).Ensure();

        Assert.Equal(8765, JsonRead.Int(data["port"]));
        Assert.Empty(Started);
        Assert.Contains("ping", Running!.Commands);
    }

    [Fact]
    public void Two_clients_at_once_start_one_service()
    {
        OnStart = () => FakeRunning();
        var errors = new List<Exception>();
        var clients = Enumerable.Range(0, 2).Select(_ => new Thread(() =>
        {
            try
            {
                new ServiceState(Seams).Ensure();
            }
            catch (AiflowError e)
            {
                lock (errors)
                {
                    errors.Add(e);
                }
            }
        })).ToList();

        clients.ForEach(t => t.Start());
        clients.ForEach(t => t.Join(TimeSpan.FromSeconds(30)));

        Assert.Empty(errors);
        Assert.Single(Started);
    }

    [Fact]
    public void Show_asks_the_running_service_to_open_the_window()
    {
        FakeRunning();
        var opened = new List<string>();
        var state = new ServiceState(Seams with { OpenWindow = url => { opened.Add(url); return "браузер"; } });

        var how = state.Show();

        Assert.Equal("окно aiflow", how);
        Assert.Equal(["http://127.0.0.1:8765/"], ShownUrls);
        Assert.Empty(opened);
    }

    [Fact]
    public void Show_with_a_service_of_2_0_opens_the_window_itself()
    {
        FakeRunning(piped: false);
        var opened = new List<string>();
        var state = new ServiceState(Seams with { OpenWindow = url => { opened.Add(url); return "браузер"; } });

        state.Show("http://127.0.0.1:8765/#task");

        Assert.Equal(["http://127.0.0.1:8765/#task"], opened);
    }

    [Fact]
    public void Show_running_needs_a_service_with_the_guard()
    {
        Assert.False(ServiceState.ShowRunning(Home, "1.0.0"));

        FakeRunning();

        Assert.True(ServiceState.ShowRunning(Home, "1.0.0"));
        Assert.False(ServiceState.ShowRunning(Home, "1.1.0")); // older than the caller: the long way replaces it
        Assert.Equal([string.Empty], ShownUrls);
    }

    [Fact]
    public void Command_line_quotes_every_argument_for_the_windows_start()
    {
        Assert.Equal(@"""C:\a b\x.exe"" ""--url=http://x/#a"" ""--home=C:\h\\""",
            ServiceState.CommandLine([@"C:\a b\x.exe", "--url=http://x/#a", @"--home=C:\h\"]));
        Assert.Equal(@"""say \""hi\"""" ""a\\\""b""", ServiceState.CommandLine(["say \"hi\"", "a\\\"b"]));
    }

    [Fact]
    public void Open_window_starts_the_shell_through_its_start_first()
    {
        var through = new List<List<string>>();
        var plain = new List<List<string>>();

        ServiceState.OpenWindow("http://x/", () => null, _ => true, desktop: () => @"C:\d\aiflow-desktop.exe",
            start: c => { plain.Add(c); return true; }, startShell: c => { through.Add(c); return true; });
        ServiceState.OpenWindow("http://x/", () => null, _ => true, desktop: () => @"C:\d\aiflow-desktop.exe",
            start: c => { plain.Add(c); return true; }, startShell: _ => false);

        Assert.Single(through);
        Assert.Single(plain); // the start that failed falls back to the plain one
    }

    [Fact]
    public void Ensure_that_never_sees_the_service_tells_where_the_log_is()
    {
        var e = Assert.Throws<AiflowError>(() => new ServiceState(Seams).Ensure(wait: 1));

        Assert.Equal($"служба aiflow не запустилась, см. {Path.Combine(Home, "service.log")}", e.Message);
    }

    [Fact]
    public void Forget_removes_a_registered_project_once()
    {
        var client = new ServiceClient(clock: Clock);
        client.Register(Root);

        Assert.True(client.Forget(Root));
        Assert.False(client.Forget(Root));
        Assert.Empty(client.Projects());
    }

    [Fact]
    public void A_newer_release_is_logged_once_and_never_applied()
    {
        var latest = "1.0.9";
        var applied = 0;
        var host = new ServiceHost(Seams with
        {
            CheckUpdate = () => Aiflow.Service.AppUpdate.Compare("1.0.4", latest),
            ApplyUpdate = _ =>
            {
                applied++;
                return string.Empty;
            },
        });

        host.CheckRelease();
        host.CheckRelease();
        latest = "1.0.4";
        host.CheckRelease();

        Assert.Single(LogText.ToString().Split('\n'), l => l.Contains("доступна версия aiflow 1.0.9", StringComparison.Ordinal));
        Assert.Null(host.NewerRelease);
        Assert.Equal(0, applied);
    }

    [Fact]
    public void A_failed_release_check_is_one_log_line()
    {
        var host = new ServiceHost(Seams with { CheckUpdate = () => throw new AiflowError("no network") });

        host.CheckRelease();

        Assert.Contains("проверка обновления не удалась: no network", LogText.ToString(), StringComparison.Ordinal);
    }
}
