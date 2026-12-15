using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Desktop;

namespace Aiflow.Service.Tests;

/// <summary>
/// The launchers, the autostart, the <c>aiflow://</c> registration and the terminal command, in temporary folders and
/// under a test key of <c>HKCU</c>: the autostart of this machine is never touched.
/// </summary>
public sealed class DesktopTests : ServiceCase
{
    private readonly string _user;
    private readonly string _python;
    private readonly string _testKey = @"Software\aiflow-tests\" + Guid.NewGuid().ToString("N");
    private readonly List<IReadOnlyList<string>> _ran = [];
    private readonly List<IReadOnlyDictionary<string, string>> _envs = [];
    private int _broadcasts;

    public DesktopTests()
    {
        _user = Path.Combine(Project.Tmp, "user");
        Directory.CreateDirectory(_user);
        _python = Path.Combine(Project.Tmp, "py", "python.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(_python)!);
        File.WriteAllText(_python, string.Empty);
    }

    private string CacheRoot => Path.Combine(Project.Tmp, "claude", "plugins", "cache", "mkt", "aiflow", "1.2.3");

    private string Exe => Path.Combine(Project.Tmp, "aiflow home", "bin", "1.2.3", "aiflow.exe");

    private string Conhost => Path.Combine(Project.Tmp, "System32", "conhost.exe");

    private string Cache => Path.GetDirectoryName(CacheRoot)!;

    /// <summary>The binary shape: the dotnet engine (no config) and this test binary as the running one.</summary>
    private DesktopPlaces Binary(string platform = "linux", bool conhost = true) =>
        Places(platform) with { Exe = () => Exe, Conhost = () => conhost ? Conhost : null };

    /// <summary>
    /// The Python shape: no running binary, so the launchers stay those of <c>launcher.py</c> whatever the engine.
    /// </summary>
    private DesktopPlaces Places(string platform = "linux") => new()
    {
        Platform = platform,
        Exe = () => null,
        Conhost = () => null,
        Home = () => Home,
        UserHome = _user,
        Programs = () => Path.Combine(_user, "Programs"),
        RunKey = _testKey + @"\Run",
        ProtocolKey = _testKey + @"\Classes\aiflow",
        EnvironmentKey = _testKey + @"\Environment",
        Python = () => _python,
        PluginRoot = CacheRoot,
        Which = name => name.StartsWith("powershell", StringComparison.Ordinal) ? "/bin/" + name : null,
        Run = (cmd, _, _, env) =>
        {
            _ran.Add(cmd);
            _envs.Add(env ?? new Dictionary<string, string>());
            if (env is not null && env.TryGetValue("AIFLOW_LNK", out var lnk))
            {
                File.WriteAllText(lnk, "lnk");
            }

            return new ProcessResult(cmd, 0, string.Empty, string.Empty);
        },
        LauncherEnv = () => new Dictionary<string, string> { ["Path"] = "/a" + Path.PathSeparator + "/a" + Path.PathSeparator + "/b" },
        PathVariable = () => Path.Combine(_user, ".local", "bin"),
        BroadcastEnvironment = () => _broadcasts++,
    };

    [Fact]
    public void Launcher_is_the_template_with_the_install_folders_and_lf_line_ends()
    {
        var path = Autostart.WriteLauncher(Places());

        var text = File.ReadAllText(path);
        Assert.Equal(Path.Combine(Home, "launcher.py"), path);
        Assert.DoesNotContain('\r', text);
        Assert.Contains($"CACHE = Path({PythonLauncher.Repr(Path.GetDirectoryName(CacheRoot)!)})", text, StringComparison.Ordinal);
        Assert.Contains($"FALLBACK = {PythonLauncher.Repr(Path.Combine(CacheRoot, "scripts", "aiflow.py"))}", text, StringComparison.Ordinal);
        Assert.Contains($"clean_path({PythonLauncher.Repr("/a" + Path.PathSeparator + "/b")} + os.pathsep", text, StringComparison.Ordinal);
        Assert.Contains("log.write(f\"{stamp} {label}: {script} ({name})\\n\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Mcp_launcher_and_desktop_entry_use_the_console_python()
    {
        var entry = Autostart.DesktopEntry(Places());

        Assert.Equal(_python, entry["command"]!.GetValue<string>());
        Assert.Equal(["-X", "utf8", Path.Combine(Home, "mcp_launcher.py")], entry["args"]!.AsArray().Select(a => a!.GetValue<string>()));
        var text = File.ReadAllText(Path.Combine(Home, "mcp_launcher.py"));
        Assert.DoesNotContain('\r', text);
        Assert.Contains(PythonLauncher.Repr(Path.Combine(CacheRoot, "scripts", "aiflow_mcp.py")), text, StringComparison.Ordinal);
    }

    [Fact]
    public void Linux_autostart_is_a_desktop_file_and_the_choice_is_remembered()
    {
        var places = Places();

        var where = Autostart.Enable(places, true);

        Assert.Equal(Path.Combine(_user, ".config", "autostart", "aiflow.desktop"), where);
        Assert.Equal(
            $"[Desktop Entry]\nType=Application\nName=aiflow\nExec=\"{_python.Replace("\\", "\\\\", StringComparison.Ordinal)}\" "
            + $"\"{Path.Combine(Home, "launcher.py").Replace("\\", "\\\\", StringComparison.Ordinal)}\"\n"
            + "X-GNOME-Autostart-enabled=true\nNoDisplay=true\n",
            File.ReadAllText(where));
        Assert.True(Autostart.Enabled(places));
        Assert.Empty(Autostart.Missing(places));
        Assert.True(Config()["autostart"]!.GetValue<bool>());

        Autostart.Enable(places, false);

        Assert.False(File.Exists(where));
        Assert.Equal(["autostart"], Autostart.Missing(places));
        Assert.False(Config()["autostart"]!.GetValue<bool>());
    }

    [Fact]
    public void Macos_autostart_is_a_launch_agent_with_escaped_paths()
    {
        var where = Autostart.Enable(Places("macos") with { Python = () => "/opt/a&b<c>/python3" }, true);

        Assert.Equal(Path.Combine(_user, "Library", "LaunchAgents", "dev.aiflow.service.plist"), where);
        var text = File.ReadAllText(where);
        Assert.Contains("<string>/opt/a&amp;b&lt;c&gt;/python3</string>", text, StringComparison.Ordinal);
        Assert.Contains("<key>RunAtLoad</key><true/>", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Autostart_without_python_says_what_is_missing()
    {
        var e = Assert.Throws<AiflowError>(() => Autostart.Enable(Places() with { Python = () => null }, true));

        Assert.Contains("Python 3.9", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Heal_brings_back_an_autostart_the_user_turned_on()
    {
        PyJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["autostart"] = true });

        Assert.Equal("автозапуск восстановлен, не было: autostart", Autostart.Heal(Places()));
        Assert.True(Autostart.Enabled(Places()));
        Assert.Equal(string.Empty, Autostart.Heal(Places()));
    }

    [Fact]
    public void Heal_leaves_an_autostart_that_was_never_chosen()
    {
        Assert.Equal(string.Empty, Autostart.Heal(Places()));
        PyJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["autostart"] = "yes" });
        Assert.Equal(string.Empty, Autostart.Heal(Places()));
        Assert.False(Autostart.Enabled(Places()));
    }

    [Fact]
    public void Heal_remembers_an_autostart_from_before_the_choice_was_written()
    {
        var places = Places();
        Autostart.Enable(places, true);
        File.Delete(Path.Combine(Home, "config.json"));

        Assert.Equal(string.Empty, Autostart.Heal(places));
        Assert.True(Config()["autostart"]!.GetValue<bool>());
    }

    [Fact]
    public void Refresh_rewrites_only_existing_launchers_that_changed()
    {
        var places = Places();
        File.WriteAllText(Path.Combine(Home, "launcher.py"), "old");

        Assert.Equal(["launcher.py"], Autostart.RefreshLaunchers(places));
        Assert.False(File.Exists(Path.Combine(Home, "mcp_launcher.py")));
        Assert.Empty(Autostart.RefreshLaunchers(places));
    }

    [Fact]
    public void Refresh_outside_the_plugin_cache_does_nothing()
    {
        File.WriteAllText(Path.Combine(Home, "launcher.py"), "old");

        Assert.Empty(Autostart.RefreshLaunchers(Places() with { PluginRoot = Path.Combine(Project.Tmp, "repo", "plugins", "aiflow") }));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Home, "launcher.py")));
    }

    [Fact]
    public void Wmi_start_is_blocked_only_by_an_explicit_python_engine_in_the_config()
    {
        var places = Places("windows");

        PyJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["engine"] = "python" });
        Assert.False(Autostart.SpawnWmi(places));
        Assert.Empty(_ran);

        File.Delete(Path.Combine(Home, "config.json"));
        Assert.True(Autostart.SpawnWmi(places));
        Assert.Equal("/bin/powershell.exe", Assert.Single(_ran)[0]);
        Assert.Contains("Win32_Process", _ran[0][^1], StringComparison.Ordinal);

        foreach (var engine in new[] { "dotnet", "java" })
        {
            _ran.Clear();
            PyJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["engine"] = engine });
            Assert.True(Autostart.SpawnWmi(places), engine);
            Assert.Single(_ran);
        }
    }

    [Fact]
    public void Wmi_failure_is_no_start()
    {
        PyJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["engine"] = "dotnet" });

        Assert.False(Autostart.SpawnWmi(Places("windows") with { Run = (cmd, _, _, _) => new ProcessResult(cmd, 9, "", "") }));
    }

    [Fact]
    public void Windows_autostart_writes_the_run_value_and_the_startup_shortcut()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var places = Places("windows");
        try
        {
            var where = Autostart.Enable(places, true);

            var lnk = Path.Combine(_user, "Programs", "Startup", "aiflow service.lnk");
            Assert.Equal($@"HKCU\{_testKey}\Run → aiflow; {lnk}", where);
            Assert.Equal($"\"{_python}\" \"{Path.Combine(Home, "launcher.py")}\"", Autostart.RunValue(places));
            Assert.True(File.Exists(lnk));
            Assert.Empty(Autostart.Missing(places));

            File.Delete(lnk);
            Assert.Equal([lnk], Autostart.Missing(places));

            Autostart.Enable(places, false);
            Assert.Null(Autostart.RunValue(places));
            Assert.False(Autostart.Enabled(places));
        }
        finally
        {
            DropTestKey();
        }
    }

    [Fact]
    public void Protocol_is_registered_once_and_removed_only_when_it_is_ours()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var places = Places("windows");
        try
        {
            Assert.True(AppProtocol.Register(places, true));
            Assert.True(AppProtocol.Registered(places));
            Assert.Equal(PanelLinks.ProtocolCommand(_python, Home), PanelLinks.RegisteredCommand(places.ProtocolKey));
            Assert.False(AppProtocol.Register(places, true));

            // another home: its command differs, so it neither sees the registration as its own nor removes it
            var other = places with { Home = () => Path.Combine(Project.Tmp, "other-home") };
            Assert.False(AppProtocol.Registered(other));
            Assert.False(AppProtocol.Register(other, false));
            Assert.NotNull(PanelLinks.RegisteredCommand(places.ProtocolKey));

            Assert.True(AppProtocol.Register(places, false));
            Assert.Null(PanelLinks.RegisteredCommand(places.ProtocolKey));
        }
        finally
        {
            DropTestKey();
        }
    }

    [Fact]
    public void Protocol_outside_windows_is_not_registered()
    {
        Assert.False(AppProtocol.Register(Places(), true));
        Assert.False(AppProtocol.Registered(Places()));
    }

    [Fact]
    public void Terminal_command_on_linux_is_a_marked_shell_wrapper()
    {
        var places = Places();
        var path = Path.Combine(_user, ".local", "bin", "aiflow");

        Assert.Equal(path, TerminalCommand.Install(places, true));
        Assert.Equal(
            $"#!/bin/sh\n# aiflow app: aiflow from the newest installed plugin version\nexec '{_python}' '{Path.Combine(Home, "launcher.py")}' cli \"$@\"\n",
            File.ReadAllText(path));
        Assert.Null(TerminalCommand.Install(places, true));
        Assert.True(TerminalCommand.CliOnPath(places));

        Assert.Equal(path, TerminalCommand.Install(places, false));
        Assert.False(File.Exists(path));
        Assert.Null(TerminalCommand.Install(places, false));
    }

    [Fact]
    public void Terminal_command_of_someone_else_stays()
    {
        var places = Places();
        var path = TerminalCommand.CliPath(places);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\necho mine\n");

        Assert.Null(TerminalCommand.Install(places, true));
        Assert.Null(TerminalCommand.Install(places, false));
        Assert.Equal("#!/bin/sh\necho mine\n", File.ReadAllText(path));
        Assert.False(TerminalCommand.CliOnPath(places with { PathVariable = () => "/usr/bin" }));
    }

    [Fact]
    public void Terminal_command_on_windows_is_a_cmd_file_on_the_user_path()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var places = Places("windows");
        try
        {
            var path = Path.Combine(Home, "bin", "aiflow.cmd");

            Assert.Equal(path, TerminalCommand.Install(places, true));
            Assert.Equal(
                $"@echo off\r\nrem aiflow app: aiflow from the newest installed plugin version\r\n\"{_python}\" \"{Path.Combine(Home, "launcher.py")}\" cli %*\r\nexit /b %ERRORLEVEL%\r\n",
                File.ReadAllText(path));
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(places.EnvironmentKey)!)
            {
                Assert.Equal(Path.GetDirectoryName(path), key.GetValue("Path"));
                Assert.Equal(Microsoft.Win32.RegistryValueKind.ExpandString, key.GetValueKind("Path"));
            }

            Assert.Equal(1, _broadcasts);
            Assert.Null(TerminalCommand.Install(places, true));

            Assert.Equal(path, TerminalCommand.Install(places, false));
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(places.EnvironmentKey)!)
            {
                Assert.Equal(string.Empty, key.GetValue("Path"));
            }

            Assert.Equal(2, _broadcasts);
        }
        finally
        {
            DropTestKey();
        }
    }

    [Fact]
    public void Start_up_steps_log_one_line_per_step_and_per_failure()
    {
        Seams = Seams with
        {
            Platform = "windows",
            DropOldShortcut = () => throw new IOException("locked"),
            RegisterProtocol = enable => enable,
            RefreshLaunchers = () => throw new UnauthorizedAccessException("denied"),
            HealAutostart = () => "автозапуск восстановлен, не было: x",
        };

        new ServiceHost(Seams).StartUpSteps();

        var lines = LogText.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[(l.IndexOf(' ', StringComparison.Ordinal) + 1)..]);
        Assert.Equal(
            [
                "старый ярлык aiflow не удалён: locked",
                $@"адреса aiflow://… открывает эта служба (HKCU\{PanelLinks.ProtocolKey})",
                "запускалки не обновлены: denied",
                "автозапуск восстановлен, не было: x",
            ],
            lines);
    }

    [Fact]
    public void Start_up_steps_outside_windows_skip_the_registry()
    {
        var calls = new List<string>();
        Seams = Seams with
        {
            Platform = "linux",
            DropOldShortcut = () => { calls.Add("drop"); return true; },
            RegisterProtocol = _ => { calls.Add("register"); return true; },
            RefreshLaunchers = () => ["launcher.py", "mcp_launcher.py"],
            HealAutostart = () => throw new AiflowError("no python"),
        };

        new ServiceHost(Seams).StartUpSteps();

        Assert.Empty(calls);
        Assert.Contains("запускалки обновлены: launcher.py, mcp_launcher.py\n", LogText.ToString(), StringComparison.Ordinal);
        Assert.Contains("автозапуск не восстановлен: no python\n", LogText.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Spawn_through_wmi_starts_nothing_else()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Seams = Seams with { SpawnWmi = () => true };
        new ServiceState(Seams).Spawn();
        Assert.Empty(Started);

        new ServiceState(Seams).Spawn(viaHelper: false);
        Assert.Single(Started);
    }

    [Fact]
    public void Open_window_prefers_the_installed_app_unless_the_address_has_a_fragment()
    {
        var opened = new List<string>();
        bool ShellOpen(string target)
        {
            opened.Add(target);
            return true;
        }

        Assert.Equal("приложение aiflow", ServiceState.OpenWindow("http://127.0.0.1:8765/", () => "aiflow.lnk", ShellOpen, () => null));
        Assert.Equal("браузер", ServiceState.OpenWindow("http://127.0.0.1:8765/#open=a", () => "aiflow.lnk", ShellOpen, () => null));
        Assert.Equal("браузер", ServiceState.OpenWindow("http://127.0.0.1:8765/", () => null, ShellOpen, () => null));
        Assert.Equal(["aiflow.lnk", "http://127.0.0.1:8765/#open=a", "http://127.0.0.1:8765/"], opened);
    }

    [Fact]
    public void Open_window_falls_back_when_the_app_does_not_open()
    {
        var opened = new List<string>();

        var how = ServiceState.OpenWindow("http://x/", () => "aiflow.lnk", target =>
        {
            opened.Add(target);
            return target != "aiflow.lnk";
        }, () => null);

        Assert.Equal("браузер", how);
        Assert.Equal(["aiflow.lnk", "http://x/"], opened);
    }

    [Fact]
    public void Dotnet_desktop_file_runs_the_binary_with_the_desktop_verb()
    {
        var where = Autostart.Enable(Binary(), true);

        Assert.Equal(
            $"[Desktop Entry]\nType=Application\nName=aiflow\nExec={Dq(Exe)} desktop --cache {Dq(Cache)} --root {Dq(CacheRoot)} service\n"
            + "X-GNOME-Autostart-enabled=true\nNoDisplay=true\n",
            File.ReadAllText(where));
        Assert.False(File.Exists(Path.Combine(Home, "launcher.py")));
    }

    [Fact]
    public void Dotnet_launchers_need_no_python()
    {
        var places = Binary() with { Python = () => null };

        Assert.True(File.Exists(Autostart.Enable(places, true)));
        Assert.NotNull(TerminalCommand.Install(places, true));
        Assert.Equal(Exe, Autostart.DesktopEntry(places)["command"]!.GetValue<string>());
    }

    [Fact]
    public void Python_engine_in_the_config_keeps_the_python_launchers()
    {
        PyJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["engine"] = "python" });

        var entry = Autostart.DesktopEntry(Binary());

        Assert.Equal(_python, entry["command"]!.GetValue<string>());
        Assert.Contains("launcher.py", File.ReadAllText(Autostart.Enable(Binary(), true)), StringComparison.Ordinal);
    }

    [Fact]
    public void Macos_keeps_the_python_launch_agent_with_the_dotnet_engine()
    {
        var text = File.ReadAllText(Autostart.Enable(Binary("macos"), true));

        Assert.Contains($"<string>{_python}</string>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("desktop", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Dotnet_desktop_entry_runs_the_binary_in_mcp_mode()
    {
        var entry = Autostart.DesktopEntry(Binary());

        Assert.Equal(Exe, entry["command"]!.GetValue<string>());
        Assert.Equal(["desktop", "--cache", Cache, "--root", CacheRoot, "mcp"], entry["args"]!.AsArray().Select(a => a!.GetValue<string>()));
        Assert.False(File.Exists(Path.Combine(Home, "mcp_launcher.py")));
    }

    [Fact]
    public void Dotnet_terminal_command_on_linux_runs_the_binary_in_cli_mode()
    {
        var path = TerminalCommand.Install(Binary(), true)!;

        Assert.Equal(
            $"#!/bin/sh\n# aiflow app: aiflow from the newest installed plugin version\nexec '{Exe}' desktop --cache '{Cache}' --root '{CacheRoot}' cli \"$@\"\n",
            File.ReadAllText(path));
    }

    [Fact]
    public void Dotnet_wmi_start_runs_the_binary_through_conhost()
    {
        Assert.True(Autostart.SpawnWmi(Binary("windows") with { Python = () => null }));

        Assert.Equal(
            $"\"{Conhost}\" --headless \"{Exe}\" desktop --cache \"{Cache}\" --root \"{CacheRoot}\" service",
            Assert.Single(_envs)["AIFLOW_SPAWN_CMD"]);
    }

    [Fact]
    public void Dotnet_windows_autostart_runs_the_binary_through_conhost()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            Autostart.Enable(Binary("windows"), true);

            var plain = $"\"{Exe}\" desktop --cache \"{Cache}\" --root \"{CacheRoot}\" service";
            Assert.Equal($"\"{Conhost}\" --headless {plain}", Autostart.RunValue(Binary("windows")));
            var lnk = Assert.Single(_envs, e => e.ContainsKey("AIFLOW_LNK"));
            Assert.Equal(Conhost, lnk["AIFLOW_LNK_TARGET"]);
            Assert.Equal("--headless " + plain, lnk["AIFLOW_LNK_ARGS"]);
            Assert.False(File.Exists(Path.Combine(Home, "launcher.py")));
        }
        finally
        {
            DropTestKey();
        }
    }

    [Fact]
    public void Dotnet_windows_autostart_without_conhost_runs_the_binary_itself()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var places = Binary("windows", conhost: false);
            Autostart.Enable(places, true);

            Assert.Equal($"\"{Exe}\" desktop --cache \"{Cache}\" --root \"{CacheRoot}\" service", Autostart.RunValue(places));
            var lnk = Assert.Single(_envs, e => e.ContainsKey("AIFLOW_LNK"));
            Assert.Equal(Exe, lnk["AIFLOW_LNK_TARGET"]);
            Assert.Equal($"desktop --cache \"{Cache}\" --root \"{CacheRoot}\" service", lnk["AIFLOW_LNK_ARGS"]);
        }
        finally
        {
            DropTestKey();
        }
    }

    [Fact]
    public void Dotnet_protocol_replaces_the_python_command()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            Assert.True(AppProtocol.Register(Places("windows"), true));
            var places = Binary("windows") with { Python = () => null };

            Assert.False(AppProtocol.Registered(places));
            Assert.True(AppProtocol.Register(places, true));
            Assert.Equal(
                $"\"{Conhost}\" --headless \"{Exe}\" desktop --cache \"{Cache}\" --root \"{CacheRoot}\" url \"%1\"",
                PanelLinks.RegisteredCommand(places.ProtocolKey));
            Assert.False(AppProtocol.Register(places, true));
        }
        finally
        {
            DropTestKey();
        }
    }

    [Fact]
    public void Dotnet_terminal_command_on_windows_runs_the_binary_without_conhost()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var path = TerminalCommand.Install(Binary("windows"), true)!;

            Assert.Equal(
                $"@echo off\r\nrem aiflow app: aiflow from the newest installed plugin version\r\n\"{Exe}\" desktop --cache \"{Cache}\" --root \"{CacheRoot}\" cli %*\r\nexit /b %ERRORLEVEL%\r\n",
                File.ReadAllText(path));
        }
        finally
        {
            DropTestKey();
        }
    }

    [Fact]
    public void Heal_rewrites_a_python_autostart_for_the_binary()
    {
        var where = Autostart.Enable(Places(), true);

        Assert.Equal("автозапуск обновлён: " + where, Autostart.Heal(Binary()));
        Assert.Contains("desktop --cache", File.ReadAllText(where), StringComparison.Ordinal);
        Assert.Equal(string.Empty, Autostart.Heal(Binary()));
    }

    [Fact]
    public void Heal_leaves_a_turned_off_autostart()
    {
        Autostart.Enable(Places(), true);
        Autostart.Enable(Places(), false);

        Assert.Equal(string.Empty, Autostart.Heal(Binary()));
        Assert.False(Autostart.Enabled(Binary()));
    }

    [Fact]
    public void Refresh_rewrites_an_existing_python_wrapper_for_the_binary()
    {
        var path = TerminalCommand.Install(Places(), true)!;

        Assert.Equal(["aiflow"], Autostart.RefreshLaunchers(Binary()));
        Assert.Contains("desktop --cache", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Empty(Autostart.RefreshLaunchers(Binary()));
    }

    [Fact]
    public void Refresh_never_creates_the_wrapper_and_leaves_one_of_someone_else()
    {
        var places = Binary();
        var path = TerminalCommand.CliPath(places);

        Assert.Empty(Autostart.RefreshLaunchers(places));
        Assert.False(File.Exists(path));

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\necho mine\n");
        Assert.Empty(Autostart.RefreshLaunchers(places));
        Assert.Equal("#!/bin/sh\necho mine\n", File.ReadAllText(path));
    }

    [Fact]
    public void Refresh_of_the_wrapper_outside_the_plugin_cache_does_nothing()
    {
        var path = TerminalCommand.Install(Places(), true)!;
        var before = File.ReadAllText(path);

        Assert.Empty(Autostart.RefreshLaunchers(Binary() with { PluginRoot = Path.Combine(Project.Tmp, "repo", "plugins", "aiflow") }));
        Assert.Equal(before, File.ReadAllText(path));
    }

    private static string Dq(string s) => "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"";

    public override void Dispose()
    {
        DropTestKey();
        base.Dispose();
    }

    private JsonObject Config() => (JsonObject)PyJson.Read(Path.Combine(Home, "config.json"))!;

    private void DropTestKey()
    {
        if (OperatingSystem.IsWindows())
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(_testKey, throwOnMissingSubKey: false);
        }
    }
}
