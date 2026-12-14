using System.Runtime.CompilerServices;
using System.Text;
using Aiflow.Server;

namespace Aiflow;

public static class Program
{
    public static int Main(string[] args)
    {
        // As Python (`reconfigure(encoding="utf-8")`): a pipe gets UTF-8 whatever the console code page is.
        var stdout = Console.IsOutputRedirected ? Utf8(Console.OpenStandardOutput()) : Console.Out;
        var stderr = Console.IsErrorRedirected ? Utf8(Console.OpenStandardError()) : Console.Error;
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

    // Its own method, never inlined: `--version` does not load the hub assemblies (it is the startup benchmark).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunHub(string[] hostArgs)
    {
        HubHost.Run(hostArgs);
        return 0;
    }
}
