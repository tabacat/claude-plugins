using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Service.Tests;

public sealed class TrayTests : ServiceCase
{
    private static readonly Regex Cyrillic = new("[А-Яа-яЁё]");

    [SkippableFact]
    public void Tray_command_names_the_panel_and_the_service()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");

        var cmd = Tray.TrayCommand("tray.ps1", "http://127.0.0.1:8765/", 42, "home", "br.exe", @"C:\bin dir\aiflow.exe");

        Assert.Equal("http://127.0.0.1:8765", cmd[cmd.IndexOf("-Url") + 1]);
        Assert.Equal("42", cmd[cmd.IndexOf("-ServicePid") + 1]);
        Assert.Equal("home", cmd[cmd.IndexOf("-HomeDir") + 1]);
        Assert.Equal("br.exe", cmd[cmd.IndexOf("-Browser") + 1]);
        Assert.Equal(@"C:\bin dir\aiflow.exe", cmd[cmd.IndexOf("-Exe") + 1]);
        Assert.DoesNotContain("-Python", cmd);
        Assert.Contains("/api/tray", Tray.TrayPs);
    }

    [Fact]
    public void Stop_item_runs_the_binary_of_the_service_with_down_hidden()
    {
        Assert.Contains("[string]$Exe)", Tray.TrayPs, StringComparison.Ordinal);
        Assert.Contains("Start-Process -FilePath $Exe -ArgumentList 'down' -WindowStyle Hidden", Tray.TrayPs, StringComparison.Ordinal);
        Assert.DoesNotContain("$Python", Tray.TrayPs, StringComparison.Ordinal);
        Assert.DoesNotContain("$Script", Tray.TrayPs, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_panel_goes_through_the_service_when_the_executable_is_known()
    {
        var open = Tray.TrayPs[Tray.TrayPs.IndexOf("function Open-Panel", StringComparison.Ordinal)..];
        var viaService = open.IndexOf("Start-Process -FilePath $Exe -ArgumentList 'desktop', 'open' -WindowStyle Hidden", StringComparison.Ordinal);
        Assert.True(viaService > 0);
        Assert.Contains("if ($Exe -and (Test-Path $Exe))", open, StringComparison.Ordinal);
        Assert.True(viaService < open.IndexOf("--app=$Url/", StringComparison.Ordinal)); // the PWA and the app window: without the executable
    }

    [SkippableFact]
    public void Starter_passes_the_executable_of_the_service()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");
        List<string>? command = null;

        Assert.True(Tray.Starter(@"C:\x\aiflow.exe", (c, _) =>
        {
            command = c;
            return true;
        })(8765));

        Assert.Equal(@"C:\x\aiflow.exe", command![command.IndexOf("-Exe") + 1]);
    }

    [Fact]
    public void Menu_and_tooltip_follow_the_language()
    {
        foreach (var en in new[]
                 {
                     "'Open panel'", "'Stop aiflow'", "'Coordinator chats'", "'Waiting for you'",
                     "'aiflow: queue is empty'", "\"aiflow: waiting for you: $n\"",
                 })
        {
            Assert.Contains(en, Tray.TrayPs);
        }

        Assert.Contains("function Get-Lang", Tray.TrayPs);
        Assert.Contains("$env:AIFLOW_LANG", Tray.TrayPs);
        foreach (var line in Tray.TrayPs.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (Cyrillic.IsMatch(line) && !line.TrimStart().StartsWith('#'))
            {
                Assert.Matches(@"\(?T ['""]", line);
            }
        }
    }

    [SkippableFact]
    public void Tray_follows_the_panel_port_of_its_own_service_from_service_json()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");
        // the functions of the script without its icon and loop: Sync-Url run against a written service.json
        var script = Tray.TrayPs;
        var start = script.IndexOf("function Sync-Url", StringComparison.Ordinal);
        var end = script.IndexOf("function Get-Tray", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "Sync-Url was not found in the tray script");
        var probe = Path.Combine(Home, "probe.ps1");
        File.WriteAllText(probe, "param([string]$Url, [int]$ServicePid, [string]$HomeDir)\n" + script[start..end]
            + "Sync-Url\n[Console]::Out.Write($Url)\n", new System.Text.UTF8Encoding(true));

        string Run(int pid, int port)
        {
            File.WriteAllText(Path.Combine(Home, "service.json"), $"{{\"pid\": {pid}, \"port\": {port}}}");
            var info = new System.Diagnostics.ProcessStartInfo(Tray.PowerShell()!) { RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", probe, "-Url", "http://127.0.0.1:8765", "-ServicePid", "42", "-HomeDir", Home })
            {
                info.ArgumentList.Add(a);
            }

            using var p = System.Diagnostics.Process.Start(info)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30000);
            return output.Trim();
        }

        Assert.Equal("http://127.0.0.1:9100", Run(42, 9100));
        Assert.Equal("http://127.0.0.1:8765", Run(7, 9100)); // service.json of another service
        Assert.Equal("http://127.0.0.1:8765", Run(42, 0)); // the panel is off: the old address stays
    }

    // runs the functions of the script (without its icon, mutex and loop) and then `tail`; → the lines that it prints
    private string[] RunFunctions(string tail, Func<string, string>? change = null)
    {
        var script = Tray.TrayPs.Replace("\r\n", "\n");
        var start = script.IndexOf("function Start-MenuLook", StringComparison.Ordinal);
        var end = script.IndexOf("$script:look = Start-MenuLook", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "the functions were not found in the tray script");
        var functions = script[start..end];
        var probe = Path.Combine(Home, "probe.ps1");
        File.WriteAllText(probe, """
            param([string]$HomeDir, [string]$Exe)
            [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
            Add-Type -AssemblyName System.Windows.Forms
            Add-Type -AssemblyName System.Drawing

            """ + (change?.Invoke(functions) ?? functions) + tail, new System.Text.UTF8Encoding(true));
        var info = new System.Diagnostics.ProcessStartInfo(Tray.PowerShell()!)
        {
            RedirectStandardOutput = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.Environment.Remove("AIFLOW_LANG");
        foreach (var a in new[] { "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", probe, "-HomeDir", Home, "-Exe", "aiflow.exe" })
        {
            info.ArgumentList.Add(a);
        }

        using var p = System.Diagnostics.Process.Start(info)!;
        var output = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(60000), "the script did not end");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    // the menu for an answer of /api/tray, each click written as the address it opens
    private static string ShowMenu(string? state) => $$"""
        $script:state = '{{state ?? "null"}}' | ConvertFrom-Json
        function Open-Address([string]$address) { "click $address" | Out-Host }
        $script:look = Start-MenuLook
        "look $script:look"
        $script:menu = New-Object System.Windows.Forms.ContextMenuStrip
        Build-Menu
        "renderer $($script:menu.Renderer.GetType().FullName)"
        foreach ($item in $script:menu.Items) {
          if ($item -is [System.Windows.Forms.ToolStripSeparator]) { '-'; continue }
          "$($item.Text)|$($item.Enabled)"
          if ($item.Tag) { $item.PerformClick() }
        }

        """;

    private const string BusyState =
        """{"waiting":[{"key":"p1","project":"R&D","id":"fix cart","needs":"approve the plan"}],"projects":[{"key":"p1","name":"R&D"},{"key":"p2","name":"webshop"}]}""";

    [SkippableTheory]
    [InlineData("en", "Open panel", "Waiting for you", "Coordinator chats", "Stop aiflow")]
    [InlineData("ru", "Открыть панель", "Ждут вас", "Чаты координаторов", "Остановить aiflow")]
    public void Menu_shows_what_waits_and_the_chats_and_opens_them_by_the_address_of_aiflow(string lang, string open, string waiting, string chats, string stop)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["lang"] = lang });

        var lines = RunFunctions(ShowMenu(BusyState));

        Assert.Equal(
            [
                "look True", "renderer Aiflow.MenuLook",
                $"{open}|True", "-",
                $"{waiting}|False", "R&&D · fix cart — approve the plan|True", "click aiflow://open?id=fix%20cart&project=p1", "-",
                $"{chats}|False", "R&&D|True", "click aiflow://chat?project=p1", "webshop|True", "click aiflow://chat?project=p2", "-",
                $"{stop}|True",
            ],
            lines);
    }

    [SkippableTheory]
    [InlineData(null)] // the service does not answer
    [InlineData("""{"waiting":[],"projects":[]}""")]
    public void Empty_sections_of_the_menu_are_left_out(string? state)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");

        Assert.Equal(["Open panel|True", "-", "Stop aiflow|True"], RunFunctions(ShowMenu(state))[2..]);
    }

    [SkippableFact]
    public void Menu_keeps_the_default_look_when_the_drawing_does_not_compile()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");

        var lines = RunFunctions(ShowMenu(BusyState), s => s.Replace("public sealed class MenuLook", "public sealed class MenuLook broken", StringComparison.Ordinal));

        Assert.Equal("look False", lines[0]);
        Assert.DoesNotContain("Aiflow", lines[1], StringComparison.Ordinal);
        Assert.Contains("webshop|True", lines);
    }

    [SkippableTheory]
    [InlineData("1800, 1050, 30, 30", "200, 300", "1715,736")] // in the taskbar: above it, not only above the icon
    [InlineData("1880, 1050, 30, 30", "200, 300", "1720,736")] // at the edge of the screen
    [InlineData("1800, 900, 30, 30", "200, 300", "1715,596")] // in the window of the hidden icons
    [InlineData("1800, 5, 30, 30", "200, 300", "1715,39")] // a taskbar at the top
    [InlineData("1800, 500, 30, 30", "200, 900", "1596,140")] // too high for above and below
    [InlineData("10, 500, 30, 30", "200, 900", "44,140")]
    public void Menu_never_covers_the_icon(string icon, string size, string place)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");

        var lines = RunFunctions($$"""
            $area = New-Object System.Drawing.Rectangle 0, 0, 1920, 1040
            $p = Get-MenuPlace (New-Object System.Drawing.Rectangle {{icon}}) (New-Object System.Drawing.Size {{size}}) $area
            "$($p.X),$($p.Y)"

            """);

        Assert.Equal([place], lines);
    }

    [SkippableFact]
    public void Menu_stands_above_the_icon_when_its_items_change()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");

        // opened as NotifyIcon opens it, with no opacity: the test shows nothing
        var lines = RunFunctions($$"""
            $script:look = Start-MenuLook
            $area = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
            $icon = New-Object System.Drawing.Rectangle ($area.Right - 200), ($area.Bottom - 40), 30, 30
            function Get-IconBox { return $icon }
            $script:menu = New-Object System.Windows.Forms.ContextMenuStrip
            $script:menu.Opacity = 0
            $opener = New-MenuOpener
            $show = [System.Windows.Forms.ContextMenuStrip].GetMethod('ShowInTaskbar', [System.Reflection.BindingFlags]'Instance, NonPublic')
            foreach ($state in $null, ('{{BusyState}}' | ConvertFrom-Json), $null) {
              $script:state = $state
              [void]$show.Invoke($opener, @(($icon.X + 15), ($icon.Y + 15)))
              "$($script:menu.Visible) $($opener.Visible) items $($script:menu.Items.Count) above $($icon.Top - $script:menu.Bottom)"
              $script:menu.Close()
            }

            """);

        Assert.Equal(["True False items 3 above 4", "True False items 10 above 4", "True False items 3 above 4"], lines);
    }

    // "Stop aiflow" with an answer to its question and a `down` that fails; the service is $ServicePid
    private static string ClickStop(string answer, string servicePid) => $$"""
        function Get-Tray { return $null }
        function Confirm-Stop { 'asked' | Out-Host; return {{answer}} }
        function Stop-Tray { 'icon gone' | Out-Host }
        function Show-Warning([string]$text) { "warning $text" | Out-Host }
        $Exe = "$env:SystemRoot\System32\where.exe"
        $ServicePid = $PID
        $script:timer = New-Object System.Windows.Forms.Timer
        $script:menu = New-Object System.Windows.Forms.ContextMenuStrip
        Build-Menu
        $script:menu.Items[$script:menu.Items.Count - 1].PerformClick()
        "started $([bool]$script:down)"
        if ($script:down) { $script:down.WaitForExit() }
        $ServicePid = {{servicePid}}
        Update-Tray 2>$null
        "waits $([bool]$script:down)"

        """;

    [SkippableTheory]
    [InlineData("$false", "$PID", "started False", "waits False")]
    [InlineData("$true", "$PID", "started True", "warning Could not stop aiflow: the service is still running.", "waits False")]
    [InlineData("$true", "-1", "started True", "icon gone", "waits True")]
    public void Stop_asks_first_and_the_icon_goes_only_with_the_service(string answer, string servicePid, params string[] then)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");

        Assert.Equal(["asked", .. then], RunFunctions(ClickStop(answer, servicePid)));
    }

    [SkippableFact]
    public void Tray_reads_the_state_with_the_panel_token()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");
        var script = Tray.TrayPs;
        var start = script.IndexOf("function Get-Tray", StringComparison.Ordinal);
        var end = script.IndexOf("function Open-Address", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "Get-Tray was not found in the tray script");
        var probe = Path.Combine(Home, "probe.ps1");
        // the function of the script with a request that only says what it was asked for, and is not complete at once
        File.WriteAllText(probe, "param([string]$Url, [string]$HomeDir)\nfunction Sync-Url { }\n"
            + "function Start-Web([string]$Uri, [string]$Token) { return New-Object psobject -Property @{ IsCompleted = $false; Result = (@{ asked = \"$Uri $Token\" } | ConvertTo-Json) } }\n"
            + script[start..end] + "$early = @(Get-Tray; Get-Tray) | Where-Object { $_ }\n$script:request.IsCompleted = $true\n"
            + "[Console]::Out.Write(\"$early\" + (Get-Tray).asked)\n", new System.Text.UTF8Encoding(true));
        var token = ServiceClient.PanelToken();
        var info = new System.Diagnostics.ProcessStartInfo(Tray.PowerShell()!) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", probe, "-Url", "http://127.0.0.1:8765", "-HomeDir", Home })
        {
            info.ArgumentList.Add(a);
        }

        using var p = System.Diagnostics.Process.Start(info)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(30000);

        Assert.Equal($"http://127.0.0.1:8765/api/tray {token}", output.Trim());
    }

    [Fact]
    public void Script_ends_with_one_newline_after_the_last_command()
    {
        var text = Tray.TrayPs.Replace("\r\n", "\n");

        Assert.EndsWith("$mutex.ReleaseMutex()\n", text);
        Assert.False(text.EndsWith("\n\n", StringComparison.Ordinal));
        Assert.StartsWith("param([string]$Url,", text);
    }

    [Fact]
    public void Own_shortcut_is_not_taken_for_the_installed_app()
    {
        File.WriteAllText(Path.Combine(Home, "aiflow.ico"), "x");

        Assert.Null(Tray.InstalledApp(Home, Path.Combine(Project.Tmp, "programs")));
    }

    [Fact]
    public void Start_without_an_address_shows_nothing()
    {
        var started = false;

        Assert.False(Tray.StartTray("", 1, Home, "", "aiflow.exe", (_, _) => started = true));
        Assert.False(started);
        Assert.False(File.Exists(Path.Combine(Home, "tray.ps1")));
    }

    [SkippableFact]
    public void Start_writes_the_script_with_a_BOM_and_runs_its_command_in_the_home()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");
        List<string>? command = null;
        string? cwd = null;

        var ok = Tray.StartTray("http://127.0.0.1:9/", 7, Home, "b", "aiflow.exe", (c, d) =>
        {
            command = c;
            cwd = d;
            return true;
        });

        Assert.True(ok);
        var bytes = File.ReadAllBytes(Path.Combine(Home, "tray.ps1"));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.Contains("Открыть панель", System.Text.Encoding.UTF8.GetString(bytes[3..]));
        Assert.Equal(Home, cwd);
        Assert.Equal(Path.Combine(Home, "tray.ps1"), command![command.IndexOf("-File") + 1]);
        Assert.Equal("http://127.0.0.1:9", command[command.IndexOf("-Url") + 1]);
    }

    [Fact]
    public void Stale_trays_are_the_scripts_of_another_service()
    {
        var script = @"C:\Users\x\.aiflow\tray.ps1";
        var lines = new[]
        {
            $@"10|powershell.exe -NoProfile -STA -File {script} -Url http://127.0.0.1:1 -ServicePid 100 -HomeDir h",
            $@"11|powershell.exe -NoProfile -File ""{script.ToUpperInvariant()}"" -Url u -ServicePid 300",
            $@"12|powershell.exe -File {script} -ServicePid 200 -Url u",
            @"13|powershell.exe -File C:\other\tray.ps1 -ServicePid 100",
            $@"14|powershell.exe -File {script} -Url u",
            "garbage",
            "|powershell.exe",
            $@"x|powershell.exe -File {script} -ServicePid 100",
        };

        Assert.Equal([10, 11], Tray.StaleTrays(lines, script, 200));
        Assert.Empty(Tray.StaleTrays([], script, 200));
    }

    [SkippableFact]
    public void Start_stops_the_stale_trays_before_it_starts_the_new_one()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        Skip.If(Tray.PowerShell() is null, "no PowerShell");
        var script = Path.Combine(Home, "tray.ps1");
        var order = new List<string>();

        var ok = Tray.StartTray("http://127.0.0.1:9/", 7, Home, "b", "aiflow.exe", (_, _) =>
            {
                order.Add("start");
                return true;
            },
            () => [$"50|powershell.exe -File {script} -ServicePid 6", $"51|powershell.exe -File {script} -ServicePid 7"],
            pid => order.Add($"kill {pid}"));

        Assert.True(ok);
        Assert.Equal(["kill 50", "start"], order);
    }

    [SkippableFact]
    public void Installed_app_is_the_first_shortcut_in_a_nested_programs_folder()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tray exists on Windows only");
        var programs = Path.Combine(Project.Tmp, "programs");
        Directory.CreateDirectory(Path.Combine(programs, "b", "Chrome Apps"));
        Directory.CreateDirectory(Path.Combine(programs, "a"));
        File.WriteAllText(Path.Combine(programs, "b", "Chrome Apps", "aiflow.lnk"), "");
        File.WriteAllText(Path.Combine(programs, "a", "aiflow.lnk"), "");

        Assert.Equal(Path.Combine(programs, "a", "aiflow.lnk"), Tray.InstalledApp(Home, programs));
        Assert.Null(Tray.InstalledApp(Home, Path.Combine(programs, "none")));
    }

    [Fact]
    public void Old_shortcut_goes_with_its_icon_and_only_when_the_icon_is_there()
    {
        var programs = Path.Combine(Project.Tmp, "programs");
        Directory.CreateDirectory(programs);
        var lnk = Path.Combine(programs, "aiflow.lnk");
        File.WriteAllText(lnk, "");

        Assert.False(Tray.DropOldShortcut(Home, programs));
        Assert.True(File.Exists(lnk));

        var ico = Path.Combine(Home, "aiflow.ico");
        File.WriteAllText(ico, "x");

        Assert.True(Tray.DropOldShortcut(Home, programs));
        Assert.False(File.Exists(lnk));
        Assert.False(File.Exists(ico));
    }

    [Fact]
    public void Starter_shows_nothing_without_a_panel_or_when_the_config_turns_it_off()
    {
        var started = false;
        var starter = Tray.Starter(null, (_, _) => started = true);

        Assert.False(starter(0));

        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["tray"] = false });

        Assert.False(starter(8765));
        Assert.False(started);
    }
}
