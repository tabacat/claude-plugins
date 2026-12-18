using System.Runtime.InteropServices;
using Aiflow.Service.Terminal;

namespace Aiflow.Service.Tests;

/// <summary>Which console host the terminals get on Windows: the out-of-band one needs both files next to the program.</summary>
public sealed class ConsoleHostTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("aiflow-conpty").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Both_files_next_to_the_program_name_the_out_of_band_host()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // ConPTY is Windows only
        }

        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        Directory.CreateDirectory(Path.Combine(_dir, arch));
        File.WriteAllText(Path.Combine(_dir, "conpty.dll"), "");
        File.WriteAllText(Path.Combine(_dir, arch, "OpenConsole.exe"), "");

        Assert.StartsWith("out-of-band", TerminalHost.ConsoleHost(_dir), StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_OpenConsole_names_the_inbox_host()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // ConPTY is Windows only
        }

        File.WriteAllText(Path.Combine(_dir, "conpty.dll"), "");

        Assert.StartsWith("inbox", TerminalHost.ConsoleHost(_dir), StringComparison.Ordinal);
    }
}
