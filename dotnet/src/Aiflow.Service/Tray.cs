using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Aiflow.Core;

namespace Aiflow.Service;

/// <summary>
/// The aiflow icon in the Windows notification area and the Start menu shortcut (<c>aiflow_tray.py</c>). Windows
/// PowerShell draws and holds the icon: the service starts its script next to itself, the script asks the panel every
/// few seconds how many tasks wait for a human, and exits with the service.
/// </summary>
public static class Tray
{
    /// <summary><c>TRAY_PS</c>: the PowerShell script of the icon, word for word.</summary>
    public const string TrayPs = """
param([string]$Url, [int]$ServicePid, [string]$HomeDir, [string]$Browser, [string]$Exe)
$ErrorActionPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

# один значок на пользователя: новый ждёт, пока значок прежней службы уйдёт вместе с ней
$mutex = New-Object System.Threading.Mutex($false, 'Local\aiflow-tray')
try { if (-not $mutex.WaitOne(20000)) { exit } } catch [System.Threading.AbandonedMutexException] { }

function New-AiflowIcon([int]$count) {
  $bmp = New-Object System.Drawing.Bitmap 32, 32
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
  $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
  if ($count -gt 0) { $color = [System.Drawing.Color]::FromArgb(217, 89, 38) } else { $color = [System.Drawing.Color]::FromArgb(42, 120, 214) }
  $brush = New-Object System.Drawing.SolidBrush $color
  $g.FillEllipse($brush, 1, 1, 30, 30)
  if ($count -gt 9) { $text = '9+' } elseif ($count -gt 0) { $text = "$count" } else { $text = 'a' }
  if ($text.Length -gt 1) { $size = 15 } else { $size = 20 }
  $font = New-Object System.Drawing.Font('Segoe UI', $size, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
  $fmt = New-Object System.Drawing.StringFormat
  $fmt.Alignment = [System.Drawing.StringAlignment]::Center
  $fmt.LineAlignment = [System.Drawing.StringAlignment]::Center
  $g.DrawString($text, $font, [System.Drawing.Brushes]::White, (New-Object System.Drawing.RectangleF 0, 0, 32, 31), $fmt)
  $g.Dispose(); $font.Dispose(); $brush.Dispose()
  return [System.Drawing.Icon]::FromHandle($bmp.GetHicon())
}

# язык интерфейса: AIFLOW_LANG (служба передаёт своё окружение), иначе "lang" в config.json; по умолчанию английский
function Get-Lang {
  if ($env:AIFLOW_LANG -in @('en', 'ru')) { return $env:AIFLOW_LANG }
  try {
    $cfg = Get-Content -Raw -Encoding UTF8 (Join-Path $HomeDir 'config.json') | ConvertFrom-Json
    if ($cfg.lang -eq 'ru') { return 'ru' }
  } catch { }
  return 'en'
}
$script:lang = Get-Lang
function T([string]$ru, [string]$en) { if ($script:lang -eq 'ru') { return $ru } return $en }

function Get-Tray {
  try {
    $wc = New-Object System.Net.WebClient
    $wc.Encoding = [System.Text.Encoding]::UTF8
    return ($wc.DownloadString("$Url/api/tray") | ConvertFrom-Json)
  } catch { return $null }
}

function Send-Action($body) {
  try {
    $token = (Get-Content -Raw -Encoding UTF8 (Join-Path $HomeDir 'panel.token')).Trim()
    $wc = New-Object System.Net.WebClient
    $wc.Encoding = [System.Text.Encoding]::UTF8
    $wc.Headers.Add('X-Aiflow-Token', $token)
    $wc.Headers.Add('Content-Type', 'application/json')
    [void]$wc.UploadString("$Url/api/action", ($body | ConvertTo-Json -Compress))
  } catch {
    $script:ni.ShowBalloonTip(5000, 'aiflow', (T 'Не получилось: ' 'Failed: ') + $_.Exception.Message, [System.Windows.Forms.ToolTipIcon]::Warning)
  }
}

function Open-Panel {
  # окно оболочки aiflow (desktop\aiflow-desktop.exe рядом с aiflow.exe): его открывает сам aiflow
  if ($Exe -and (Test-Path (Join-Path (Split-Path -Parent $Exe) 'desktop\aiflow-desktop.exe'))) {
    Start-Process -FilePath $Exe -ArgumentList 'desktop', 'open' -WindowStyle Hidden
    return
  }
  # установленное приложение (PWA): его ярлык в меню «Пуск» создаёт сам браузер; ярлык установщика aiflow
  # (папка Programs\aiflow, запуск из %LOCALAPPDATA%\aiflow) — не приложение
  $programs = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
  $installer = Join-Path $programs 'aiflow'
  $appRoot = (Join-Path $env:LOCALAPPDATA 'aiflow') + '\'
  $shell = New-Object -ComObject WScript.Shell
  $app = Get-ChildItem -Path $programs -Recurse -Filter 'aiflow.lnk' | Where-Object {
    $lnk = $shell.CreateShortcut($_.FullName)
    $_.DirectoryName -ne $installer -and -not ("$($lnk.TargetPath) $($lnk.Arguments)".ToLowerInvariant().Contains($appRoot.ToLowerInvariant()))
  } | Select-Object -First 1
  if ($app) { Start-Process -FilePath $app.FullName; return }
  if ($Browser -and (Test-Path $Browser)) { Start-Process -FilePath $Browser -ArgumentList "--app=$Url/", '--window-size=1320,900' }
  else { Start-Process "$Url/" }
}

function Stop-Tray {
  $script:timer.Stop()
  $script:ni.Visible = $false
  $script:ni.Dispose()
  [System.Windows.Forms.Application]::Exit()
}

function Short([string]$s, [int]$n) { if ($s.Length -gt $n) { return $s.Substring(0, $n - 1) + '…' } return $s }

function Build-Menu {
  $menu = $script:menu
  $menu.Items.Clear()
  $script:lang = Get-Lang
  $open = $menu.Items.Add((T 'Открыть панель' 'Open panel'))
  $open.Font = New-Object System.Drawing.Font($open.Font, [System.Drawing.FontStyle]::Bold)
  $open.add_Click({ Open-Panel })
  $state = Get-Tray
  if ($state -and $state.waiting -and @($state.waiting).Count) {
    [void]$menu.Items.Add('-')
    $head = $menu.Items.Add((T 'Ждут вас — открыть чат задачи:' 'Waiting for you: open the task chat'))
    $head.Enabled = $false
    foreach ($w in @($state.waiting)) {
      $item = $menu.Items.Add((Short ("$($w.project) · $($w.id) — $($w.needs)") 90))
      $item.Tag = @{ action = 'open_session'; project = $w.key; id = $w.id }
      $item.add_Click({ Send-Action $this.Tag })
    }
  }
  if ($state -and $state.projects -and @($state.projects).Count) {
    [void]$menu.Items.Add('-')
    foreach ($p in @($state.projects)) {
      $item = $menu.Items.Add((T "Дать задачу: $($p.name)" "Give a task: $($p.name)"))
      $item.Tag = @{ action = 'open_orchestrator'; project = $p.key }
      $item.add_Click({ Send-Action $this.Tag })
    }
  }
  [void]$menu.Items.Add('-')
  $stop = $menu.Items.Add((T 'Остановить aiflow' 'Stop aiflow'))
  $stop.add_Click({
    Start-Process -FilePath $Exe -ArgumentList 'down' -WindowStyle Hidden
    Stop-Tray
  })
}

$script:count = -1
function Update-Tray {
  if (-not (Get-Process -Id $ServicePid)) { Stop-Tray; return }
  $state = Get-Tray
  if (-not $state) { return }
  $script:lang = Get-Lang
  $n = @($state.waiting).Count
  if ($n -ne $script:count) {
    $script:count = $n
    $script:ni.Icon = New-AiflowIcon $n
  }
  if ($n -gt 0) { $tip = T "aiflow: ждут вас — $n" "aiflow: waiting for you: $n" }
  elseif ($state.active -gt 0) { $tip = T "aiflow: в работе — $($state.active)" "aiflow: in progress: $($state.active)" }
  else { $tip = T 'aiflow: очередь пуста' 'aiflow: queue is empty' }
  if ($state.paused) { $tip += (T ' (пауза)' ' (paused)') }
  $script:ni.Text = $tip
}

$script:ni = New-Object System.Windows.Forms.NotifyIcon
$script:ni.Icon = New-AiflowIcon 0
$script:ni.Text = 'aiflow'
$script:menu = New-Object System.Windows.Forms.ContextMenuStrip
$script:menu.add_Opening({ Build-Menu })
[void]$script:menu.Items.Add((T 'Открыть панель' 'Open panel'))
$script:ni.ContextMenuStrip = $script:menu
$script:ni.add_MouseClick({ if ($_.Button -eq [System.Windows.Forms.MouseButtons]::Left) { Open-Panel } })
$script:ni.Visible = $true
$script:timer = New-Object System.Windows.Forms.Timer
$script:timer.Interval = 5000
$script:timer.add_Tick({ Update-Tray })
$script:timer.Start()
Update-Tray
[System.Windows.Forms.Application]::Run()
$mutex.ReleaseMutex()

""";

    /// <summary><c>_powershell</c>: Windows PowerShell on the path, or null.</summary>
    public static string? PowerShell() => ProcessRunner.Which("powershell.exe") ?? ProcessRunner.Which("powershell");

    /// <summary><c>tray_command</c>: the command line that runs the icon script.</summary>
    public static List<string> TrayCommand(string script, string url, int pid, string home, string browser, string exe) =>
    [
        PowerShell() ?? "powershell.exe", "-NoProfile", "-STA", "-WindowStyle", "Hidden", "-ExecutionPolicy", "Bypass",
        "-File", script, "-Url", url.TrimEnd('/'), "-ServicePid", pid.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "-HomeDir", home, "-Browser", browser, "-Exe", exe,
    ];

    /// <summary>
    /// <c>start_tray</c>: starts the icon next to the service. Windows only; false: nothing to show it with. <paramref name="start"/>
    /// starts the command in a folder (a test gives its own); the default starts it hidden and detached.
    /// </summary>
    public static bool StartTray(string url, int pid, string home, string browser, string exe,
        Func<List<string>, string, bool>? start = null)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(url) || PowerShell() is null) return false;
        var script = Path.Combine(home, "tray.ps1");
        try
        {
            // BOM: Windows PowerShell 5.1 reads a file without it as ANSI and breaks Cyrillic
            File.WriteAllText(script, TrayPs, new UTF8Encoding(true));
            return (start ?? StartDetached)(TrayCommand(script, url, pid, home, browser, exe), home);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// <c>_start_tray</c> of the service: the icon of the panel at <c>port</c>. False: not Windows, no panel (port 0), or
    /// <c>"tray": false</c> in the global config. The menu item "Stop aiflow" runs <paramref name="executable"/> (the
    /// binary of this service) with <c>down</c>, hidden; <c>down</c> reads only <c>service.json</c>, no Python.
    /// </summary>
    public static Func<int, bool> Starter(string? executable, Func<List<string>, string, bool>? start = null) => port =>
    {
        if (!OperatingSystem.IsWindows() || port <= 0) return false;
        if (ServiceClient.GlobalConfig().TryGetPropertyValue("tray", out var tray) && tray is System.Text.Json.Nodes.JsonValue v
            && v.TryGetValue<bool>(out var on) && !on)
        {
            return false;
        }

        return StartTray($"http://127.0.0.1:{port}", Environment.ProcessId, ServiceClient.Home(),
            ServiceState.Browser()?[0] ?? "", executable ?? "", start);
    };

    private static bool StartDetached(List<string> command, string cwd)
    {
        var info = new ProcessStartInfo(command[0])
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in command.Skip(1)) info.ArgumentList.Add(a);
        // not disposed: the async readers keep draining the pipes until the tray exits
        var process = Process.Start(info);
        if (process is null) return false;
        process.StandardInput.Close();
        // nobody reads the pipes: drain them so the icon never blocks on a full buffer
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return true;
    }

    /// <summary><c>_programs</c>: the Start menu programs folder of the user.</summary>
    public static string Programs()
    {
        var appData = Environment.GetEnvironmentVariable("APPDATA");
        var baseDir = string.IsNullOrEmpty(appData)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Roaming")
            : appData;
        return Path.Combine(baseDir, "Microsoft", "Windows", "Start Menu", "Programs");
    }

    /// <summary>
    /// <c>drop_old_shortcut</c>: the shortcut that aiflow before 0.2.91 put into the Start menu itself (its sign is the
    /// icon <c>aiflow.ico</c> next to the service). The browser makes the shortcut now, with the same name, when the app
    /// is installed. The shortcut of the installer (<c>Programs\aiflow\aiflow.lnk</c>) stays.
    /// </summary>
    public static bool DropOldShortcut(string home, string? programs = null)
    {
        var ico = Path.Combine(home, "aiflow.ico");
        if (!File.Exists(ico)) return false;
        File.Delete(Path.Combine(programs ?? Programs(), "aiflow.lnk"));
        File.Delete(ico);
        return true;
    }

    /// <summary>The root of the app installed by <c>Setup.exe</c>: <c>%LocalAppData%\aiflow</c>.</summary>
    public static string InstallRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "aiflow");

    /// <summary>
    /// <c>installed_app</c>: the shortcut of the installed aiflow app (a PWA) in the Start menu; null: not installed.
    /// The shortcut of the installer is not the app: the one in <c>Programs\aiflow\</c> and any that runs something
    /// under <paramref name="installRoot"/> (default <see cref="InstallRoot"/>). Windows only (<paramref name="windows"/>).
    /// </summary>
    public static string? InstalledApp(string home, string? programs = null, string? installRoot = null, bool? windows = null)
    {
        if (!(windows ?? OperatingSystem.IsWindows()) || File.Exists(Path.Combine(home, "aiflow.ico"))) return null;
        programs ??= Programs();
        var installerFolder = Path.Combine(programs, "aiflow");
        var root = Path.TrimEndingDirectorySeparator(installRoot ?? InstallRoot()) + Path.DirectorySeparatorChar;
        try
        {
            return Directory.EnumerateFiles(programs, "aiflow.lnk", SearchOption.AllDirectories)
                .Where(f => !Desktop.UserPath.Same(Path.GetDirectoryName(f)!, installerFolder) && !Names(f, root))
                .OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // the shortcut names the folder (its target or arguments): the text of a .lnk is ANSI and UTF-16
    private static bool Names(string lnk, string folder)
    {
        try
        {
            var bytes = File.ReadAllBytes(lnk);
            return Encoding.Latin1.GetString(bytes).Contains(folder, StringComparison.OrdinalIgnoreCase)
                || Encoding.Unicode.GetString(bytes).Contains(folder, StringComparison.OrdinalIgnoreCase)
                || (bytes.Length > 1 && Encoding.Unicode.GetString(bytes, 1, bytes.Length - 1).Contains(folder, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
