using System.ComponentModel;
using System.Diagnostics;
using Aiflow.Core;

namespace Aiflow.Service.Desktop;

/// <summary>A desktop program to start and leave running (a terminal, a file manager): argv, folder, environment.</summary>
/// <param name="Args">The program and its arguments.</param>
/// <param name="Cwd">The working folder.</param>
/// <param name="Env">The whole environment of the program; null: this process's.</param>
public sealed record DesktopLaunch(IReadOnlyList<string> Args, string Cwd, IReadOnlyDictionary<string, string>? Env = null);

/// <summary>
/// How the panel starts desktop programs (<c>subprocess.Popen</c> and <c>os.startfile</c> of <c>aiflow_ui.py</c>). The
/// real ones; <see cref="ServiceSeams"/> lets tests record the command lines instead.
/// </summary>
public static class Launcher
{
    /// <summary>The operating system as the tab code tells it apart: <c>windows</c>, <c>macos</c> or <c>linux</c>.</summary>
    public static string CurrentPlatform =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    /// <summary>
    /// <c>subprocess.Popen</c>: starts the program and does not wait for it. A missing program throws, and so does a
    /// command line that would run a program <see cref="ProcessRunner.Refuse"/> refuses (a terminal that runs
    /// <c>claude attach</c> in the tests).
    /// </summary>
    public static void Start(DesktopLaunch launch)
    {
        if (ProcessRunner.Refuse is { } refuse && launch.Args.FirstOrDefault(refuse) is { } refused)
        {
            throw new FileNotFoundException($"refused: {refused}", refused);
        }

        var info = new ProcessStartInfo(launch.Args[0])
        {
            WorkingDirectory = launch.Cwd,
            UseShellExecute = false,
            CreateNoWindow = false, // a console program gets its own console window (CREATE_NEW_CONSOLE)
        };
        foreach (var arg in launch.Args.Skip(1))
        {
            info.ArgumentList.Add(arg);
        }

        if (launch.Env is not null)
        {
            info.Environment.Clear();
            foreach (var (key, value) in launch.Env)
            {
                info.Environment[key] = value;
            }
        }

        using var process = Process.Start(info);
    }

    /// <summary>
    /// <c>os.startfile</c> on Windows, <c>open</c> on macOS, <c>xdg-open</c> elsewhere: the handler the system chose for
    /// an address or a folder. The target does not pass through a shell. False when it cannot be started.
    /// </summary>
    public static bool ShellOpen(string target)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var p = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            else
            {
                var info = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open")
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                info.ArgumentList.Add(target);
                using var p = Process.Start(info);
            }
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Runs <paramref name="work"/> on a background thread (the waits for a window). A failure there is dropped: the
    /// window is a convenience, the tab is already open (a daemon thread of Python dies the same way).
    /// </summary>
    public static void Background(Action work) =>
        new Thread(() =>
        {
            try
            {
                work();
            }
#pragma warning disable CA1031 // a failure of a window wait must not end the service
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        })
        { IsBackground = true, Name = "aiflow-window" }.Start();
}
