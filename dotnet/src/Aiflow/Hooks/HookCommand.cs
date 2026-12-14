using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Hooks;

/// <summary>
/// <c>aiflow hook &lt;name&gt;</c>: the hooks of Claude Code that the wrappers in <c>bin/</c> run. Each reads one JSON
/// object on stdin and writes one JSON object (or nothing) on stdout, as UTF-8 without a final newline. A hook never
/// breaks the session: the exit code is always 0, and input it cannot read gives no output.
/// </summary>
public static class HookCommand
{
    /// <summary>The names of the hooks.</summary>
    public static readonly string[] Names = ["search-guard", "prompt", "inbox"];

    /// <summary>Runs the hook named by the first argument.</summary>
    public static int Run(IReadOnlyList<string> args, Stream stdin, TextWriter stdout, TextWriter stderr, CliSeams seams)
    {
        var name = args.Count > 0 ? args[0] : string.Empty;
        if (!Names.Contains(name))
        {
            stderr.Write($"aiflow hook: unknown hook `{name}`; known: {string.Join(", ", Names)}\n");
            return 0;
        }

        JsonObject data;
        try
        {
            using var buffer = new MemoryStream();
            stdin.CopyTo(buffer);
            if (HookIO.ParseText(HookIO.Utf8Text(buffer.ToArray())) is not JsonObject read)
            {
                return 0;
            }

            data = read;
        }
        catch (Exception e) when (SearchGuard.IsReadError(e))
        {
            return 0;
        }

        JsonObject? answer;
        try
        {
            answer = name switch
            {
                "search-guard" => SearchGuard.Answer(data, AiflowPaths.Home()),
                "prompt" => PromptHook.Record(data, seams.Time),
                _ => InboxHook.Deliver(data, AiflowPaths.Home(), seams.Time),
            };
        }
        catch (Exception)
        {
            answer = null; // a hook must not break the work: no answer, exit 0
        }

        if (answer is not null)
        {
            stdout.Write(PyJson.Line(answer));
            stdout.Flush();
        }

        return 0;
    }
}
