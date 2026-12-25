using System.Runtime.CompilerServices;
using System.Text;
using Aiflow.Server;
using Aiflow.Service;
using Aiflow.Service.Desktop;
using Velopack;

namespace Aiflow;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].StartsWith("--veloapp-", StringComparison.Ordinal))
        {
            // the hooks of the installer (--veloapp-install, --veloapp-updated, --veloapp-uninstall) run here and exit;
            // every other command stays without Velopack: the hooks of Claude Code and --version stay fast, and the
            // stdout of `mcp` gets nothing but the protocol
            // (only the Windows installer runs them: Linux installs with install.sh, which has no hooks)
            if (OperatingSystem.IsWindows())
            {
                RunVelopack();
            }

            return 0; // Velopack exits after a hook; an argument it does not handle is not a command either
        }

        // a command of a session (`aiflow review` of a worker) starts its sessions without the cache lifetime of that one
        Aiflow.Tools.ClaudeEnv.DropInheritedCacheTtl();

        // A pipe gets UTF-8 whatever the console code page is.
        var stdout = Console.IsOutputRedirected ? Utf8(Console.OpenStandardOutput()) : Console.Out;
        var stderr = Console.IsErrorRedirected ? Utf8(Console.OpenStandardError()) : Console.Error;
        Console.SetOut(stdout); // also for the code that writes to Console itself: the service log
        Console.SetError(stderr);
        try
        {
            using var stdin = Console.OpenStandardInput();
            return Cli.Run(args, stdin, stdout, stderr, new CliSeams { RunHub = RunHub });
        }
        finally
        {
            stdout.Flush();
            stderr.Flush();
        }
    }

    private static StreamWriter Utf8(Stream stream) => new(stream, new UTF8Encoding(false)) { AutoFlush = true };

    // Its own method, never inlined: `--version` does not load the Velopack assembly.
    [MethodImpl(MethodImplOptions.NoInlining)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RunVelopack() =>
        VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnAfterInstallFastCallback(_ => AfterInstall(update: false))
            .OnAfterUpdateFastCallback(_ => AfterInstall(update: true))
            .OnBeforeUninstallFastCallback(_ => BeforeUninstall())
            .Run();

    // the install hook: the entries of the desktop, the cleanup of the old delivery, the service on a first install (after
    // an update Velopack restarts the app itself: a service started here would be killed); an update keeps the autostart
    // choice of the user
    private static void AfterInstall(bool update)
    {
        var places = new DesktopPlaces();
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("the aiflow executable is not found");
        var seams = new ServiceSeams { SpawnWmi = () => Autostart.SpawnWmi(places) };
        foreach (var line in InstallHooks.Install(places, exe, () => new ServiceState(seams).Ensure(), update))
        {
            Console.Out.WriteLine("aiflow install: " + line);
        }
    }

    private static void BeforeUninstall()
    {
        var places = new DesktopPlaces();
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("the aiflow executable is not found");
        foreach (var line in InstallHooks.Uninstall(places, exe, () => new ServiceState(new ServiceSeams()).Stop()))
        {
            Console.Out.WriteLine("aiflow uninstall: " + line);
        }
    }

    // Its own method, never inlined: `--version` does not load the hub assemblies (it is the startup benchmark).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunHub(string[] hostArgs)
    {
        HubHost.Run(hostArgs);
        return 0;
    }
}
