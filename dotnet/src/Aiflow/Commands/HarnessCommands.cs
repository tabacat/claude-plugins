using Aiflow.Service.Harness;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow plugin install|update --harness &lt;name&gt;</c> and <c>aiflow mcp install --harness &lt;name&gt;</c>: the
/// plugin and the MCP entry of aiflow in a harness that the user names; nothing assumes one. All names are checked,
/// with the operation, before anything runs; exit 1 when a check or a step failed.
/// </summary>
public static class HarnessCommands
{
    public static int Plugin(CliContext c) => c.Args.Str("plugin_cmd") switch
    {
        "update" => Steps(c, Resolve(c, Harnesses.PluginUpdate), h => h.UpdatePlugin()),
        "install" => Steps(c, Resolve(c, Harnesses.PluginInstall), h => h.InstallPlugin()),
        var other => Cli.NoHandler($"aiflow plugin {other}", c.Stderr),
    };

    public static int Mcp(CliContext c) => c.Args.Str("mcp_cmd") switch
    {
        "install" => Steps(c, Resolve(c, Harnesses.McpInstall), h => h.InstallMcp()),
        var other => Cli.NoHandler($"aiflow mcp {other}", c.Stderr),
    };

    private static IReadOnlyList<IHarness> Resolve(CliContext c, string operation) =>
        new Harnesses(c.Seams.HarnessEnv).Resolve(c.Args.List("harness"), operation);

    /// <summary>
    /// Runs <paramref name="step"/> for every harness in order; a failure does not stop the next ones. → the exit code.
    /// </summary>
    public static int Steps(CliContext c, IReadOnlyList<IHarness> harnesses, Func<IHarness, HarnessStep> step)
    {
        var code = 0;
        foreach (var harness in harnesses)
        {
            var result = step(harness);
            var text = $"{harness.Name}: " + result.Text();
            if (result.Ok)
            {
                c.Print(text);
            }
            else
            {
                c.Stderr.Write($"aiflow: {text}\n");
                code = 1;
            }
        }

        return code;
    }
}
