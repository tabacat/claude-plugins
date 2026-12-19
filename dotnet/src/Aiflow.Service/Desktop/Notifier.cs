using System.ComponentModel;
using System.Diagnostics;
using Aiflow.Core;

namespace Aiflow.Service.Desktop;

/// <summary>A program that shows or clears a notification: argv and the variables added to the environment of this process.</summary>
/// <param name="Args">The program and its arguments.</param>
/// <param name="Env">The <c>AIFLOW_TOAST_*</c> variables the program reads (values travel in the environment, not in the command).</param>
public sealed record ToastCommand(IReadOnlyList<string> Args, IReadOnlyDictionary<string, string> Env);

/// <summary>
/// System notifications (<c>_toast</c>, <c>show_toasts</c>, <c>clear_toasts</c> of <c>aiflow.py</c>): Windows through
/// Windows PowerShell and WinRT under the own AppUserModelId of aiflow (<see cref="ToastAppId"/>), macOS through <c>osascript</c>, Linux through <c>notify-send</c>. Nothing happens, and
/// nothing is said, when there is no program to show them with. The start of the program is a seam, so that tests read
/// the command line and the environment without showing anything.
/// </summary>
/// <param name="platform"><c>windows</c>, <c>macos</c> or <c>linux</c> (<see cref="Launcher.CurrentPlatform"/>).</param>
/// <param name="which"><c>shutil.which</c>.</param>
/// <param name="start">Starts the program and does not wait for it.</param>
/// <param name="app">
/// The AppUserModelId the notifications are shown and cleared under (Windows), asked for each notification; null: the
/// one of Windows PowerShell (<see cref="PowerShellApp"/>).
/// </param>
public sealed class Notifier(string platform, Func<string, string?> which, Action<ToastCommand> start, Func<string>? app = null)
{
    /// <summary>
    /// <c>TOAST_APP</c>: the application id of Windows PowerShell; notifications fall back to it when the own id of
    /// aiflow (<see cref="ToastAppId"/>) is not registered.
    /// </summary>
    public const string PowerShellApp = "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe";

    private const string Head = "$ErrorActionPreference='Stop';"
        + "[void][Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime];";

    /// <summary>
    /// The script that shows a notification from <c>AIFLOW_TOAST_XML</c>, <c>AIFLOW_TOAST_TAG</c>,
    /// <c>AIFLOW_TOAST_GROUP</c> under the application id <paramref name="appId"/>.
    /// </summary>
    public static string ShowScript(string appId) => Head
        + "[void][Windows.Data.Xml.Dom.XmlDocument,Windows.Data.Xml.Dom.XmlDocument,ContentType=WindowsRuntime];"
        + "$x=New-Object Windows.Data.Xml.Dom.XmlDocument;"
        + "$x.LoadXml($env:AIFLOW_TOAST_XML);"
        + "$n=[Windows.UI.Notifications.ToastNotification]::new($x);"
        + "if($env:AIFLOW_TOAST_TAG){$n.Tag=$env:AIFLOW_TOAST_TAG;$n.Group=$env:AIFLOW_TOAST_GROUP};"
        + "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier(" + Quote(appId) + ").Show($n)";

    /// <summary>
    /// The script that removes the notifications of <c>AIFLOW_TOAST_TAG</c> and <c>AIFLOW_TOAST_GROUP</c> shown under
    /// the application id <paramref name="appId"/>.
    /// </summary>
    public static string ClearScript(string appId) => Head
        + "[Windows.UI.Notifications.ToastNotificationManager]::History.Remove("
        + "$env:AIFLOW_TOAST_TAG,$env:AIFLOW_TOAST_GROUP," + Quote(appId) + ")";

    private const string MacScript = "display notification (system attribute \"AIFLOW_TOAST_TEXT\") "
        + "with title (system attribute \"AIFLOW_TOAST_TITLE\")";

    /// <summary>The notifier of this machine: the real programs, the own id of aiflow when it is registered.</summary>
    public static Notifier Real()
    {
        var places = new DesktopPlaces();
        return new(Launcher.CurrentPlatform, ProcessRunner.Which, StartHidden, () => ToastAppId.ForToasts(places));
    }

    // the id of this notification: a registry that cannot be read is the PowerShell id, the notification is still shown
    private string AppId()
    {
        if (app is null)
        {
            return PowerShellApp;
        }

        try
        {
            return app() is { Length: > 0 } id ? id : PowerShellApp;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or InvalidOperationException)
        {
            return PowerShellApp;
        }
    }

    // a PowerShell string in single quotes
    private static string Quote(string s) => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>
    /// <c>_toast</c>: one notification. <paramref name="link"/> and <paramref name="actions"/> (the click and the buttons)
    /// work only on Windows; <paramref name="loud"/> gives a sound there, on macOS a notification has none; with
    /// <paramref name="tag"/> <see cref="Clear"/> removes it later (Windows).
    /// </summary>
    public void Toast(string title, string text, string? link = null, IReadOnlyList<(string Label, string Url)>? actions = null,
        bool loud = false, (string Tag, string Group)? tag = null)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AIFLOW_TOAST_TITLE"] = title,
            ["AIFLOW_TOAST_TEXT"] = text,
            ["AIFLOW_TOAST_XML"] = ToastTexts.Xml(title, text, link, actions, loud),
            ["AIFLOW_TOAST_TAG"] = tag?.Tag ?? string.Empty,
            ["AIFLOW_TOAST_GROUP"] = tag?.Group ?? string.Empty,
        };
        switch (platform)
        {
            case "windows":
                if (PowerShell() is { } exe)
                {
                    Run(new ToastCommand([exe, .. HiddenArgs(ShowScript(AppId()))], env));
                }

                break;
            case "macos":
                Run(new ToastCommand(["osascript", "-e", MacScript], env));
                break;
            default:
                if (which("notify-send") is { } send)
                {
                    Run(new ToastCommand([send, title, text], env));
                }

                break;
        }
    }

    /// <summary>
    /// <c>show_toasts</c>: shows the notifications; more than <see cref="ToastTexts.AtOnce"/> become one
    /// (<see cref="ToastTexts.Batch"/>).
    /// </summary>
    public void Show(IReadOnlyList<ToastItem> items)
    {
        foreach (var it in ToastTexts.Batch(items))
        {
            Toast(it.Title, it.Text, it.Link, it.Actions, it.Loud, it.Tag);
        }
    }

    /// <summary><c>clear_toasts</c>: removes the notifications of the tag from the Windows action center. Elsewhere nothing.</summary>
    public void Clear((string Tag, string Group) tag)
    {
        if (platform != "windows" || PowerShell() is not { } exe)
        {
            return;
        }

        Run(new ToastCommand([exe, .. HiddenArgs(ClearScript(AppId()))],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["AIFLOW_TOAST_TAG"] = tag.Tag, ["AIFLOW_TOAST_GROUP"] = tag.Group }));
    }

    // WinRT is only in Windows PowerShell 5.1: powershell.exe, not pwsh
    private string? PowerShell() => which("powershell.exe") ?? which("powershell");

    private static string[] HiddenArgs(string script) =>
        ["-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", script];

    // a program that cannot be started is a notification that is not shown, as in Python
    private void Run(ToastCommand command)
    {
        try
        {
            start(command);
        }
        catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException)
        {
        }
    }

    /// <summary><c>subprocess.Popen</c> with the input and the output sent to nowhere and no window; the program is not waited for.</summary>
    public static void StartHidden(ToastCommand command)
    {
        if (ProcessRunner.Refuse is { } refuse && command.Args.FirstOrDefault(refuse) is { } refused)
        {
            throw new FileNotFoundException($"refused: {refused}", refused);
        }

        var info = new ProcessStartInfo(command.Args[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in command.Args.Skip(1))
        {
            info.ArgumentList.Add(arg);
        }

        foreach (var (key, value) in command.Env)
        {
            info.Environment[key] = value;
        }

        // the output is read and dropped (the pipe must not fill up); the process object goes away with the program
        var process = Process.Start(info);
        if (process is null)
        {
            return;
        }

        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => process.Dispose();
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }
}
