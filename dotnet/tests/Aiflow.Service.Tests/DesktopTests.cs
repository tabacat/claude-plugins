using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Desktop;

namespace Aiflow.Service.Tests;

/// <summary>
/// The autostart, the <c>aiflow://</c> registration, the MCP entry, the install hooks and the cleanup of the old
/// delivery, in temporary folders and under a test key of <c>HKCU</c>: the autostart of this machine is never touched.
/// </summary>
public sealed class DesktopTests : ServiceCase
{
    private readonly string _user;
    private readonly string _testKey = @"Software\aiflow-tests\" + Guid.NewGuid().ToString("N");
    private readonly List<IReadOnlyList<string>> _ran = [];
    private readonly List<IReadOnlyDictionary<string, string>> _envs = [];
    private readonly Dictionary<string, string> _variables = [];
    private int _broadcasts;

    public DesktopTests()
    {
        _user = Path.Combine(Project.Tmp, "user");
        Directory.CreateDirectory(_user);
    }

    private string Exe => Path.Combine(Project.Tmp, "app root", "current", "aiflow.exe");

    private string Conhost => Path.Combine(Project.Tmp, "System32", "conhost.exe");

    /// <summary>The places of an installed app that runs <see cref="Exe"/>.</summary>
    private DesktopPlaces Places(string platform = "linux", bool conhost = true) => new()
    {
        Platform = platform,
        Exe = () => Exe,
        Conhost = () => conhost ? Conhost : null,
        Home = () => Home,
        UserHome = _user,
        Programs = () => Path.Combine(_user, "Programs"),
        RunKey = _testKey + @"\Run",
        ProtocolKey = _testKey + @"\Classes\aiflow",
        AppIdKey = _testKey + @"\Classes\AppUserModelId\aiflow.desktop",
        EnvironmentKey = _testKey + @"\Environment",
        Which = name => name.StartsWith("powershell", StringComparison.Ordinal) ? "/bin/" + name : null,
        Run = (cmd, _, _, env) =>
        {
            _ran.Add(cmd);
            _envs.Add(env ?? new Dictionary<string, string>());
            return new ProcessResult(cmd, 0, string.Empty, string.Empty);
        },
        Variable = name => _variables.GetValueOrDefault(name),
        BroadcastEnvironment = () => _broadcasts++,
        WriteLink = link =>
        {
            _links.Add(link);
            File.WriteAllText(link.Lnk, "lnk");
        },
    };

    private readonly List<AppShortcut> _links = [];

    [Fact]
    public void Wmi_start_of_a_command_line_passes_it_as_it_is()
    {
        Assert.True(Autostart.StartWmi(Places("windows"), "\"C:\\a b\\x.exe\" \"--url=http://x/\"", @"C:\h"));

        Assert.Equal("\"C:\\a b\\x.exe\" \"--url=http://x/\"", Assert.Single(_envs)["AIFLOW_SPAWN_CMD"]);
        Assert.Equal(@"C:\h", _envs[0]["AIFLOW_SPAWN_CWD"]);

        _variables["AIFLOW_HOME"] = Home; // WMI passes no environment: the plain start keeps the home
        Assert.False(Autostart.StartWmi(Places("windows"), "x", @"C:\h"));
        Assert.Single(_ran);
    }

    [Fact]
    public void Install_hook_points_the_start_menu_shortcut_at_the_desktop_shell()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var shell = Path.Combine(Path.GetDirectoryName(Exe)!, "desktop", "aiflow-desktop.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(shell)!);
        File.WriteAllText(shell, "exe");
        var places = Places("windows");
        try
        {
            InstallHooks.Install(places, Exe, () => { });

            var link = Assert.Single(_links, l => l.AppId == InstallHooks.DesktopAppId); // the startup shortcut has no AppId
            Assert.Equal(Path.Combine(_user, "Programs", "aiflow", "aiflow.lnk"), link.Lnk);
            Assert.Equal(shell, link.Target);
            Assert.Equal(string.Empty, link.Arguments);
            Assert.Equal(InstallHooks.DesktopAppId, link.AppId);
            Assert.Empty(_ran); // no PowerShell for the shortcuts
        }
        finally
        {
            InstallHooks.Uninstall(places, Exe, () => { });
            DropTestKey();
        }
    }

    [Fact]
    public void Linux_autostart_is_a_desktop_file_and_the_choice_is_remembered()
    {
        var places = Places();

        var where = Autostart.Enable(places, true);

        Assert.Equal(Path.Combine(_user, ".config", "autostart", "aiflow.desktop"), where);
        Assert.Equal(
            $"[Desktop Entry]\nType=Application\nName=aiflow\nExec={Dq(Exe)} desktop service\n"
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
    public void Macos_has_no_desktop_entries_and_says_why()
    {
        var places = Places("macos");

        foreach (var write in new Action[]
                 {
                     () => Autostart.Enable(places, true),
                     () => Autostart.Enable(places, false),
                     () => Autostart.DesktopEntry(places),
                     () => AppProtocol.Register(places, true),
                 })
        {
            var e = Assert.Throws<AiflowError>(write);
            Assert.Contains("macOS", e.Message, StringComparison.Ordinal);
        }

        Assert.False(Autostart.Enabled(places));
        Assert.Equal(string.Empty, Autostart.Heal(places));
        Assert.Empty(Autostart.Stale(places));
        Assert.False(File.Exists(Path.Combine(Home, "config.json")));
    }

    [Fact]
    public void Autostart_without_the_executable_says_what_is_missing()
    {
        var e = Assert.Throws<AiflowError>(() => Autostart.Enable(Places() with { Exe = () => null }, true));

        Assert.Contains("aiflow", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("macOS", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Heal_brings_back_an_autostart_the_user_turned_on()
    {
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["autostart"] = true });

        Assert.Equal("автозапуск восстановлен, не было: autostart", Autostart.Heal(Places()));
        Assert.True(Autostart.Enabled(Places()));
        Assert.Equal(string.Empty, Autostart.Heal(Places()));
    }

    [Fact]
    public void Heal_leaves_an_autostart_that_was_never_chosen()
    {
        Assert.Equal(string.Empty, Autostart.Heal(Places()));
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["autostart"] = "yes" });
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
    public void Heal_rewrites_an_autostart_of_an_earlier_install()
    {
        var where = Autostart.Enable(Places(), true);
        File.WriteAllText(where, "[Desktop Entry]\nExec=/old/1/aiflow desktop service\n");

        Assert.Equal("автозапуск обновлён: " + where, Autostart.Heal(Places()));
        Assert.Contains($"{Dq(Exe)} desktop service", File.ReadAllText(where), StringComparison.Ordinal);
        Assert.Equal(string.Empty, Autostart.Heal(Places()));
    }

    [Fact]
    public void Heal_leaves_a_turned_off_autostart()
    {
        Autostart.Enable(Places(), true);
        Autostart.Enable(Places(), false);

        Assert.Equal(string.Empty, Autostart.Heal(Places()));
        Assert.False(Autostart.Enabled(Places()));
    }

    [Fact]
    public void Wmi_start_is_skipped_only_with_an_own_aiflow_home()
    {
        var places = Places("windows");

        _variables["AIFLOW_HOME"] = Home;
        Assert.False(Autostart.SpawnWmi(places));
        Assert.Empty(_ran);

        _variables.Clear();
        Assert.True(Autostart.SpawnWmi(places));
        Assert.Equal("/bin/powershell.exe", Assert.Single(_ran)[0]);
        Assert.Contains("Win32_Process", _ran[0][^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Wmi_start_runs_the_binary_through_conhost()
    {
        Assert.True(Autostart.SpawnWmi(Places("windows")));

        Assert.Equal($"\"{Conhost}\" --headless \"{Exe}\" desktop service", Assert.Single(_envs)["AIFLOW_SPAWN_CMD"]);
    }

    [Fact]
    public void Wmi_failure_or_no_binary_is_no_start()
    {
        Assert.False(Autostart.SpawnWmi(Places("windows") with { Run = (cmd, _, _, _) => new ProcessResult(cmd, 9, "", "") }));
        Assert.False(Autostart.SpawnWmi(Places("windows") with { Exe = () => null }));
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
            var plain = $"\"{Exe}\" desktop service";
            Assert.Equal($@"HKCU\{_testKey}\Run → aiflow; {lnk}", where);
            Assert.Equal($"\"{Conhost}\" --headless {plain}", Autostart.RunValue(places));
            var shortcut = Assert.Single(_links);
            Assert.Equal(lnk, shortcut.Lnk);
            Assert.Equal(Conhost, shortcut.Target);
            Assert.Equal("--headless " + plain, shortcut.Arguments);
            Assert.True(string.IsNullOrEmpty(shortcut.AppId));
            Assert.Empty(_ran); // no PowerShell for the shortcut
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
    public void Windows_autostart_without_conhost_runs_the_binary_itself()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var places = Places("windows", conhost: false);
            Autostart.Enable(places, true);

            Assert.Equal($"\"{Exe}\" desktop service", Autostart.RunValue(places));
            var lnk = Assert.Single(_links);
            Assert.Equal(Exe, lnk.Target);
            Assert.Equal("desktop service", lnk.Arguments);
            Assert.True(string.IsNullOrEmpty(lnk.AppId));
        }
        finally
        {
            DropTestKey();
        }
    }

    [Fact]
    public void Install_hook_registers_the_protocol_even_when_a_later_step_fails()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var places = Places("windows") with { WriteLink = _ => throw new IOException("slow shell") };
        try
        {
            Assert.Throws<IOException>(() => InstallHooks.Install(places, Exe, () => { }));

            Assert.Equal($"\"{Conhost}\" --headless \"{Exe}\" desktop url \"%1\"", PanelLinks.RegisteredCommand(places.ProtocolKey));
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
            Assert.Equal($"\"{Conhost}\" --headless \"{Exe}\" desktop url \"%1\"", PanelLinks.RegisteredCommand(places.ProtocolKey));
            Assert.False(AppProtocol.Register(places, true));

            // another binary: its command differs, so it neither sees the registration as its own nor removes it
            var other = places with { Exe = () => Path.Combine(Project.Tmp, "other", "aiflow.exe") };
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
    public void Desktop_entry_runs_the_binary_in_mcp_mode()
    {
        var entry = Autostart.DesktopEntry(Places());

        Assert.Equal(Exe, entry["command"]!.GetValue<string>());
        Assert.Equal(["mcp"], entry["args"]!.AsArray().Select(a => a!.GetValue<string>()));
    }

    [Fact]
    public void Legacy_cleanup_removes_the_old_delivery_and_keeps_the_settings()
    {
        var places = Places();
        foreach (var name in new[] { "launcher.py", "mcp_launcher.py" })
        {
            File.WriteAllText(Path.Combine(Home, name), "# old");
        }

        var bin = Path.Combine(Home, "bin", "1.2.3");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "aiflow"), "binary");
        var wrapper = Path.Combine(_user, ".local", "bin", "aiflow");
        Directory.CreateDirectory(Path.GetDirectoryName(wrapper)!);
        File.WriteAllText(wrapper, "#!/bin/sh\n# aiflow app: aiflow from the newest installed plugin version\nexec /old/aiflow cli \"$@\"\n");
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["lang"] = "ru" });
        AiflowJson.Write(Path.Combine(Home, "projects.json"), new JsonObject { ["projects"] = new JsonArray() });
        Directory.CreateDirectory(Path.Combine(Home, "node"));
        File.WriteAllText(Path.Combine(Home, "node", "key"), "secret");

        var done = LegacyCleanup.Run(places, rewriteEntries: false);

        Assert.Equal(
            [Path.Combine(Home, "launcher.py"), Path.Combine(Home, "mcp_launcher.py"), Path.Combine(Home, "bin"), wrapper],
            done);
        Assert.False(Directory.Exists(Path.Combine(Home, "bin")));
        Assert.False(File.Exists(wrapper));
        Assert.True(File.Exists(Path.Combine(Home, "config.json")));
        Assert.True(File.Exists(Path.Combine(Home, "projects.json")));
        Assert.Equal("secret", File.ReadAllText(Path.Combine(Home, "node", "key")));
        Assert.Empty(LegacyCleanup.Run(places, rewriteEntries: false));
    }

    [Fact]
    public void Legacy_cleanup_leaves_a_terminal_command_of_someone_else()
    {
        var path = Path.Combine(_user, ".local", "bin", "aiflow");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\necho mine\n");

        Assert.Empty(LegacyCleanup.Run(Places(), rewriteEntries: false));
        Assert.Equal("#!/bin/sh\necho mine\n", File.ReadAllText(path));
    }

    [Fact]
    public void Legacy_cleanup_rewrites_an_entry_of_the_old_delivery_only_when_asked()
    {
        var where = Autostart.Enable(Places(), true);
        const string old = "[Desktop Entry]\nExec=/old/1/aiflow desktop service\n";
        File.WriteAllText(where, old);

        Assert.Empty(LegacyCleanup.Run(Places(), rewriteEntries: false));
        Assert.Equal(old, File.ReadAllText(where));

        Assert.Equal([where], LegacyCleanup.Run(Places(), rewriteEntries: true));
        Assert.Contains($"{Dq(Exe)} desktop service", File.ReadAllText(where), StringComparison.Ordinal);
    }

    [Fact]
    public void Install_and_uninstall_hooks_write_and_take_back_the_windows_entries()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var places = Places("windows");
        var folder = Path.GetDirectoryName(Exe)!;
        var calls = new List<string>();
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["lang"] = "ru" });
        try
        {
            var done = InstallHooks.Install(places, Exe, () => calls.Add("start"));

            Assert.Contains("PATH: " + folder, done);
            Assert.Contains(folder, UserPath.Folders(places));
            Assert.Equal($"\"{Conhost}\" --headless \"{Exe}\" desktop service", Autostart.RunValue(places));
            Assert.Equal($"\"{Conhost}\" --headless \"{Exe}\" desktop url \"%1\"", PanelLinks.RegisteredCommand(places.ProtocolKey));
            var shortcut = Path.Combine(_user, "Programs", "aiflow", "aiflow.lnk");
            Assert.True(File.Exists(shortcut));
            var lnk = Assert.Single(_links, l => l.Lnk == shortcut); // no desktop shell: the conhost shortcut
            Assert.Equal(Conhost, lnk.Target);
            Assert.Equal($"--headless \"{Exe}\" desktop open", lnk.Arguments);
            Assert.Equal(Exe, lnk.Icon);
            Assert.True(string.IsNullOrEmpty(lnk.AppId));
            Assert.Empty(_ran); // the install hook runs no PowerShell for the shortcuts
            Assert.Equal(["start"], calls);
            Assert.Contains($@"HKCU\{places.AppIdKey}", done);
            Assert.Equal(("aiflow", ToastAppId.IconPath(places)), AppIdValues(places));
            Assert.True(new FileInfo(ToastAppId.IconPath(places)).Length > 0);
            Assert.True(ToastAppId.Registered(places));

            // an update runs the hook again: nothing is added twice
            InstallHooks.Install(places, Exe, () => calls.Add("start"), update: true);
            Assert.Single(UserPath.Folders(places), f => UserPath.Same(f, folder));
            Assert.NotNull(Autostart.RunValue(places));

            var removed = InstallHooks.Uninstall(places, Exe, () => calls.Add("stop"));

            Assert.Equal(["start", "stop"], calls); // the update hook does not start the service
            Assert.Contains("aiflow://", removed);
            Assert.Contains($@"HKCU\{places.AppIdKey}", removed);
            Assert.Equal((null, null), AppIdValues(places));
            Assert.Null(Microsoft.Win32.Registry.CurrentUser.OpenSubKey(places.AppIdKey));
            Assert.Null(Autostart.RunValue(places));
            Assert.Null(PanelLinks.RegisteredCommand(places.ProtocolKey));
            Assert.DoesNotContain(folder, UserPath.Folders(places));
            Assert.False(File.Exists(shortcut));
            Assert.False(Directory.Exists(Path.GetDirectoryName(shortcut)));
            Assert.False(File.Exists(Autostart.StartupLnk(places)));
            Assert.True(File.Exists(Path.Combine(Home, "config.json")));
        }
        finally
        {
            DropTestKey();
        }
    }

    [Fact]
    public void Update_hook_keeps_an_autostart_the_user_turned_off()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var places = Places("windows");
        try
        {
            InstallHooks.Install(places, Exe, () => { });
            Autostart.Enable(places, false);

            var done = InstallHooks.Install(places, Exe, () => { }, update: true);

            Assert.Null(Autostart.RunValue(places));
            Assert.False(File.Exists(Autostart.StartupLnk(places)));
            Assert.False(Config()["autostart"]!.GetValue<bool>());
            Assert.DoesNotContain(done, l => l.Contains("Startup", StringComparison.Ordinal));
        }
        finally
        {
            InstallHooks.Uninstall(places, Exe, () => { });
            DropTestKey();
        }
    }

    [Fact]
    public void Uninstall_goes_on_when_the_service_is_gone()
    {
        var where = Autostart.Enable(Places(), true);

        var removed = InstallHooks.Uninstall(Places(), Exe, () => throw new IOException("no service"));

        Assert.Equal([where], removed);
        Assert.False(File.Exists(where));
    }

    [Fact]
    public void Installed_app_skips_the_shortcut_of_the_installer()
    {
        var programs = Path.Combine(_user, "Programs");
        var root = Path.Combine(Project.Tmp, "LocalAppData", "aiflow");
        var installer = Path.Combine(programs, "aiflow", "aiflow.lnk");
        Directory.CreateDirectory(Path.GetDirectoryName(installer)!);
        File.WriteAllText(installer, "lnk");

        Assert.Null(Tray.InstalledApp(Home, programs, root, windows: true));

        // a shortcut elsewhere that runs the installed binary is the installer's too (the target in UTF-16)
        var moved = Path.Combine(programs, "Tools", "aiflow.lnk");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.WriteAllBytes(moved, System.Text.Encoding.Unicode.GetBytes("x" + Path.Combine(root, "current", "aiflow.exe")));
        Assert.Null(Tray.InstalledApp(Home, programs, root, windows: true));

        var pwa = Path.Combine(programs, "Chrome Apps", "aiflow.lnk");
        Directory.CreateDirectory(Path.GetDirectoryName(pwa)!);
        File.WriteAllText(pwa, @"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe --app-id=abc");
        Assert.Equal(pwa, Tray.InstalledApp(Home, programs, root, windows: true));
    }

    [Fact]
    public void Drop_old_shortcut_keeps_the_shortcut_of_the_installer()
    {
        var programs = Path.Combine(_user, "Programs");
        var installer = Path.Combine(programs, "aiflow", "aiflow.lnk");
        Directory.CreateDirectory(Path.GetDirectoryName(installer)!);
        File.WriteAllText(installer, "lnk");
        File.WriteAllText(Path.Combine(Home, "aiflow.ico"), "ico");

        Tray.DropOldShortcut(Home, programs);

        Assert.True(File.Exists(installer));
    }

    [Fact]
    public void Start_up_steps_log_one_line_per_step_and_per_failure()
    {
        Seams = Seams with
        {
            Platform = "windows",
            DropOldShortcut = () => throw new IOException("locked"),
            RegisterProtocol = enable => enable,
            CleanLegacy = () => throw new UnauthorizedAccessException("denied"),
            HealAutostart = () => "автозапуск восстановлен, не было: x",
        };

        new ServiceHost(Seams).StartUpSteps();

        var lines = LogText.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[(l.IndexOf(' ', StringComparison.Ordinal) + 1)..]);
        Assert.Equal(
            [
                "старый ярлык aiflow не удалён: locked",
                $@"адреса aiflow://… открывает эта служба (HKCU\{PanelLinks.ProtocolKey})",
                "следы старой поставки не убраны: denied",
                "автозапуск восстановлен, не было: x",
            ],
            lines);
    }

    [Fact]
    public void Toast_app_id_is_repaired_when_missing_or_stale_and_a_valid_one_is_left_alone()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var places = Places("windows");
        var hkcu = Microsoft.Win32.Registry.CurrentUser;
        try
        {
            Assert.False(ToastAppId.Registered(places));
            Assert.Equal(Notifier.PowerShellApp, ToastAppId.ForToasts(places));

            Assert.True(ToastAppId.Register(places)); // missing key
            Assert.Equal(("aiflow", ToastAppId.IconPath(places)), AppIdValues(places));
            Assert.Equal(ToastAppId.Id, ToastAppId.ForToasts(places));
            Assert.False(ToastAppId.Register(places)); // valid: left alone

            using (var key = hkcu.CreateSubKey(places.AppIdKey))
            {
                key.SetValue("DisplayName", "Windows PowerShell");
            }

            Assert.True(ToastAppId.Register(places)); // wrong name
            Assert.Equal("aiflow", AppIdValues(places).Name);

            File.Delete(ToastAppId.IconPath(places));
            Assert.False(ToastAppId.Registered(places));
            Assert.True(ToastAppId.Register(places)); // icon file gone
            Assert.True(File.Exists(ToastAppId.IconPath(places)));
            Assert.NotEqual("aiflow.ico", Path.GetFileName(ToastAppId.IconPath(places))); // the old-shortcut sign stays free

            Assert.True(ToastAppId.Remove(places));
            Assert.False(ToastAppId.Remove(places));
            Assert.True(ToastAppId.Register(places)); // key gone
        }
        finally
        {
            DropTestKey();
        }
    }

    [Fact]
    public void Toast_app_id_outside_windows_is_not_written()
    {
        Assert.False(ToastAppId.Register(Places()));
        Assert.False(ToastAppId.Registered(Places()));
        Assert.Equal(Notifier.PowerShellApp, ToastAppId.ForToasts(Places()));
        Assert.False(File.Exists(ToastAppId.IconPath(Places())));
    }

    [Fact]
    public void Start_up_step_registers_the_toast_app_id_on_windows_and_logs_a_failure()
    {
        Seams = Seams with { Platform = "windows", RegisterToastApp = () => true };
        new ServiceHost(Seams).StartUpSteps();
        Assert.Contains($@"уведомления показываются от имени aiflow (HKCU\{ToastAppId.Key})", LogText.ToString(), StringComparison.Ordinal);

        Seams = Seams with { RegisterToastApp = () => throw new UnauthorizedAccessException("denied") };
        new ServiceHost(Seams).StartUpSteps();
        Assert.Contains("отправитель уведомлений aiflow не зарегистрирован: denied", LogText.ToString(), StringComparison.Ordinal);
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
            RegisterToastApp = () => { calls.Add("toast app"); return true; },
            CleanLegacy = () => ["launcher.py"],
            HealAutostart = () => throw new AiflowError("no .NET build for macOS"),
        };

        new ServiceHost(Seams).StartUpSteps();

        Assert.Empty(calls);
        Assert.Contains("убраны следы старой поставки: launcher.py\n", LogText.ToString(), StringComparison.Ordinal);
        Assert.Contains("автозапуск не восстановлен: no .NET build for macOS\n", LogText.ToString(), StringComparison.Ordinal);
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
    public void Open_window_starts_the_desktop_shell_first_also_for_an_address_with_a_fragment()
    {
        const string shell = @"C:\app\current\desktop\aiflow-desktop.exe";
        const string exe = @"C:\app\current\aiflow.exe";
        var started = new List<List<string>>();
        var opened = new List<string>();
        bool Start(List<string> command)
        {
            started.Add(command);
            return true;
        }

        bool ShellOpen(string target)
        {
            opened.Add(target);
            return true;
        }

        foreach (var url in new[] { "http://127.0.0.1:8765/", "http://127.0.0.1:8765/#open=p/t" })
        {
            Assert.Equal("окно aiflow", ServiceState.OpenWindow(url, () => "aiflow.lnk", ShellOpen, () => ["msedge.exe"],
                desktop: () => shell, aiflowExe: exe, start: Start));
        }

        Assert.Equal(
        [
            [shell, "--url=http://127.0.0.1:8765/", $"--aiflow-exe={exe}", $"--home={Home}"],
            [shell, "--url=http://127.0.0.1:8765/#open=p/t", $"--aiflow-exe={exe}", $"--home={Home}"],
        ], started);
        Assert.Empty(opened); // neither the installed app nor the browser
    }

    [Fact]
    public void Open_window_without_the_desktop_shell_keeps_the_app_then_app_window_order()
    {
        var started = new List<List<string>>();
        var opened = new List<string>();
        bool Start(List<string> command)
        {
            started.Add(command);
            return true;
        }

        bool ShellOpen(string target)
        {
            opened.Add(target);
            return true;
        }

        Assert.Equal("приложение aiflow", ServiceState.OpenWindow("http://127.0.0.1:8765/", () => "aiflow.lnk", ShellOpen,
            () => ["msedge.exe"], desktop: () => null, aiflowExe: "aiflow.exe", start: Start));
        Assert.Equal("окно приложения", ServiceState.OpenWindow("http://127.0.0.1:8765/#open=a", () => "aiflow.lnk", ShellOpen,
            () => ["msedge.exe"], desktop: () => null, aiflowExe: "aiflow.exe", start: Start));
        Assert.Equal(["aiflow.lnk"], opened);
        Assert.Equal([["msedge.exe", "--app=http://127.0.0.1:8765/#open=a", "--window-size=1320,900"]], started);
    }

    [Fact]
    public void Open_window_gives_the_sign_in_link_to_a_browser_and_the_plain_address_to_the_shell()
    {
        const string url = "http://127.0.0.1:8765/#open=a";
        var started = new List<List<string>>();
        var opened = new List<string>();
        bool Start(List<string> command)
        {
            started.Add(command);
            return true;
        }

        bool ShellOpen(string target)
        {
            opened.Add(target);
            return true;
        }

        static string SignIn(string address) => "link of " + address;

        ServiceState.OpenWindow(url, () => null, ShellOpen, () => ["msedge.exe"], desktop: () => "shell.exe", start: Start, signIn: SignIn);
        ServiceState.OpenWindow(url, () => null, ShellOpen, () => ["msedge.exe"], start: Start, signIn: SignIn);
        ServiceState.OpenWindow(url, () => null, ShellOpen, () => null, start: Start, signIn: SignIn);

        Assert.Equal("--url=" + url, started[0][1]);
        Assert.Equal("--app=link of " + url, started[1][1]);
        Assert.Equal(["link of " + url], opened);
    }

    [Fact]
    public void Open_window_passes_a_ready_sign_in_link_on_unchanged_and_not_to_the_installed_app()
    {
        const string link = "http://127.0.0.1:9100/signin?code=1.a.b";
        var started = new List<List<string>>();
        var opened = new List<string>();
        bool Start(List<string> command)
        {
            started.Add(command);
            return true;
        }

        bool ShellOpen(string target)
        {
            opened.Add(target);
            return true;
        }

        ServiceState.OpenWindow(link, () => "aiflow.lnk", ShellOpen, () => ["msedge.exe"], desktop: () => "shell.exe", start: Start, signIn: ServiceState.SignInLink);
        ServiceState.OpenWindow(link, () => "aiflow.lnk", ShellOpen, () => ["msedge.exe"], start: Start, signIn: ServiceState.SignInLink);
        ServiceState.OpenWindow(link, () => "aiflow.lnk", ShellOpen, () => null, start: Start, signIn: ServiceState.SignInLink);

        Assert.Equal("--url=" + link, started[0][1]);
        Assert.Equal("--app=" + link, started[1][1]);
        Assert.Equal([link], opened);
    }

    [Fact]
    public void Open_window_falls_back_without_a_word_when_the_desktop_shell_does_not_start()
    {
        var started = new List<string>();
        var opened = new List<string>();
        bool Start(List<string> command)
        {
            started.Add(command[0]);
            return command[0] != "aiflow-desktop.exe";
        }

        bool ShellOpen(string target)
        {
            opened.Add(target);
            return true;
        }

        Assert.Equal("приложение aiflow", ServiceState.OpenWindow("http://x/", () => "aiflow.lnk", ShellOpen, () => null,
            desktop: () => "aiflow-desktop.exe", start: Start));
        Assert.Equal("окно приложения", ServiceState.OpenWindow("http://x/#open=a", () => "aiflow.lnk", ShellOpen,
            () => ["chrome"], desktop: () => "aiflow-desktop.exe", start: Start));
        Assert.Equal(["aiflow-desktop.exe", "aiflow-desktop.exe", "chrome"], started);
        Assert.Equal(["aiflow.lnk"], opened);
    }

    [Fact]
    public void Open_window_desktop_shell_is_found_next_to_the_executable()
    {
        var dir = Path.Combine(Project.Tmp, "current");
        Assert.Null(ServiceState.DesktopShell(dir));

        var shell = Path.Combine(dir, "desktop", "aiflow-desktop.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(shell)!);
        File.WriteAllText(shell, string.Empty);

        Assert.Equal(shell, ServiceState.DesktopShell(dir));
    }

    private static string Dq(string s) => "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"";

    public override void Dispose()
    {
        DropTestKey();
        base.Dispose();
    }

    // DisplayName and IconUri of the test key of the notifications; nulls without the key (Windows)
    private static (string? Name, string? Icon) AppIdValues(DesktopPlaces places)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (null, null);
        }

        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(places.AppIdKey);
        return (key?.GetValue("DisplayName") as string, key?.GetValue("IconUri") as string);
    }

    private JsonObject Config() => (JsonObject)AiflowJson.Read(Path.Combine(Home, "config.json"))!;

    private void DropTestKey()
    {
        if (OperatingSystem.IsWindows())
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(_testKey, throwOnMissingSubKey: false);
        }
    }
}
