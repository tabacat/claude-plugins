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
        Assert.Equal("ru", Py.Str(((JsonObject)PyJson.Read(Path.Combine(Home, "config.json"))!)["lang"]));
    }

    [Fact]
    public void New_install_gets_english_and_a_chosen_language_stays()
    {
        Assert.Equal("en", new ServiceState(Seams).SettleLang());

        PyJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["lang"] = "ru" });
        new ServiceState(Seams).SettleLang();

        Assert.Equal("ru", Py.Str(((JsonObject)PyJson.Read(Path.Combine(Home, "config.json"))!)["lang"]));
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
    public void Versions_compare_as_numbers(string a, string b, int sign)
    {
        Assert.Equal(sign, Math.Sign(ServiceState.CompareVersions(a, b)));
    }

    [Fact]
    public void Service_older_than_the_newest_install_is_outdated()
    {
        var own = Install("1.2.0");
        Install("1.3.0");
        var state = new ServiceState(Seams with { PluginRoot = own });

        Assert.True(state.Outdated(new JsonObject { ["version"] = "1.2.0" }));
        Assert.False(state.Outdated(new JsonObject { ["version"] = "1.3.0" }));
        Assert.False(state.Outdated(new JsonObject { ["pid"] = 1 }));
        Assert.False(state.Outdated(null));
    }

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
    public void Ensure_starts_the_service_through_the_newest_wrapper_and_waits_for_it()
    {
        File.WriteAllText(Path.Combine(Home, ServiceState.DownMarker), "x");
        OnStart = () => FakeRunning();

        var data = new ServiceState(Seams).Ensure();

        Assert.Equal(8765, Py.Int(data["port"]));
        Assert.EndsWith(" service --spawn", Assert.Single(Started), StringComparison.Ordinal);
        Assert.False(ServiceState.StoppedByUser());
    }

    [Fact]
    public void Ensure_replaces_an_outdated_service_without_its_children()
    {
        var own = Install("1.3.0");
        FakeRunning(version: "1.2.0");
        OnStart = () => FakeRunning(version: "1.3.0");

        var data = new ServiceState(Seams with { PluginRoot = own }).Ensure();

        Assert.Equal([(Environment.ProcessId, false)], Killed);
        Assert.Equal("1.3.0", Py.Str(data["version"]));
        Assert.Single(Started);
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
    public void Newer_install_is_taken_at_the_second_sighting_and_started_once()
    {
        var own = Install("0.0.1");
        Install("999.0.0");
        var host = new ServiceHost(Seams with { PluginRoot = own });
        var seen = new Dictionary<string, string>();

        Assert.Null(host.NewerInstall(seen));
        Assert.Equal("999.0.0", host.NewerInstall(seen));
        Assert.Null(host.NewerInstall(seen));
    }

    // a plugin install <tmp>/installs/<version>/ as a real one: its manifest, scripts/aiflow.py and the wrapper
    private string Install(string version)
    {
        var dir = Path.Combine(Project.Tmp, "installs", version);
        Directory.CreateDirectory(Path.Combine(dir, ".claude-plugin"));
        Directory.CreateDirectory(Path.Combine(dir, "bin"));
        Directory.CreateDirectory(Path.Combine(dir, "scripts"));
        File.WriteAllText(Path.Combine(dir, "scripts", "aiflow.py"), "");
        PyJson.Write(Path.Combine(dir, ".claude-plugin", "plugin.json"), new JsonObject { ["name"] = "aiflow", ["version"] = version });
        File.WriteAllText(Path.Combine(dir, "bin", OperatingSystem.IsWindows() ? "aiflow.cmd" : "aiflow"), "");
        return dir;
    }
}
