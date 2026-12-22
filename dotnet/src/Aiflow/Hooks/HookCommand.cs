using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Hooks;

/// <summary>
/// <c>aiflow hook &lt;name&gt;</c>: the hooks of Claude Code that the plugin's <c>hooks.json</c> runs. Each reads one JSON
/// object on stdin and writes one JSON object (or nothing) on stdout, as UTF-8 without a final newline. A hook never
/// breaks the session: the exit code is always 0, and input it cannot read gives no output.
/// </summary>
public static class HookCommand
{
    /// <summary>The names of the hooks.</summary>
    public static readonly string[] Names = ["search-guard", "message-guard", "prompt", "inbox", "statusline", "session-end"];

    // the CLIs of `--cli` whose payload this command reads
    private static readonly string[] Adapted = ["codex", "qwen", "antigravity"];

    /// <summary>Runs the hook named by the first argument.</summary>
    public static int Run(IReadOnlyList<string> args, Stream stdin, TextWriter stdout, TextWriter stderr, CliSeams seams)
    {
        var name = args.Count > 0 ? args[0] : string.Empty;
        if (!Names.Contains(name))
        {
            stderr.Write($"aiflow hook: unknown hook `{name}`; known: {string.Join(", ", Names)}\n");
            return 0;
        }

        // `--cli <tool>`: a hook of another CLI; `--plugin`: a hook of the aiflow plugin of that CLI, for manual work.
        // An aiflow session of that CLI has its own hooks per launch (AIFLOW_SESSION is set): the plugin hook steps
        // aside, so a prompt is not recorded and an amendment not delivered twice. A CLI without an adapter of its
        // payload gets no answer.
        var at = args.ToList().IndexOf("--cli");
        var cli = at > 0 && at + 1 < args.Count ? args[at + 1] : null;
        var skip = (args.Contains("--plugin") && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(CodexHook.SessionVariable)))
            || (cli is not null && !Adapted.Contains(cli));

        // Fast exit: most calls of a hook have nothing to do. Claude Code still waits for the input to be read, so the
        // input is drained, and nothing else (no JSON, no settings) is touched.
        if (skip || NothingToDo(name, AiflowPaths.Home()))
        {
            Drain(stdin);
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

        // a hook of another CLI (`--cli codex|qwen|antigravity`): its payload in the shape of Claude Code, the answer in
        // the shape of the CLI; the first refusal wins
        var payloads = AgentCliHooks.Payloads(cli, data, Environment.GetEnvironmentVariable(CodexHook.SessionVariable));
        JsonObject? answer = null;
        try
        {
            foreach (var one in payloads)
            {
                answer = name switch
                {
                    "search-guard" => SearchGuard.Answer(one, AiflowPaths.Home()),
                    "message-guard" => MessageGuard.Answer(one, AiflowPaths.Home()),
                    "prompt" => PromptHook.Record(one, seams.Time),
                    "session-end" => SessionEndHook.Poke(one, seams),
                    _ => InboxHook.Deliver(one, AiflowPaths.Home(), seams.Time),
                };
                if (answer is not null || name != "search-guard")
                {
                    break;
                }
            }
        }
        catch (Exception)
        {
            answer = null; // a hook must not break the work: no answer, exit 0
        }

        answer = AgentCliHooks.Answer(cli, answer);
        if (answer is not null)
        {
            stdout.Write(AiflowJson.Line(answer));
            stdout.Flush();
        }

        return 0;
    }

    /// <summary>
    /// The hook has nothing to do whatever its input is: <c>search-guard</c> without a guarded session
    /// (<c>&lt;home&gt;/guard/</c> empty or missing), <c>inbox</c> without an amendment (<c>&lt;home&gt;/inbox/</c> empty or
    /// missing). <c>prompt</c> needs the folder of its input: <see cref="PromptHook.Record"/> checks it first, before
    /// it reads anything else.
    /// </summary>
    public static bool NothingToDo(string name, string home) => name switch
    {
        "search-guard" => Empty(Path.Combine(home, "guard")),
        "inbox" => Empty(Path.Combine(home, "inbox")),
        // only the sessions of an older version still call it; the limits come from the holder
        "statusline" => true,
        _ => false,
    };

    private static bool Empty(string folder)
    {
        try
        {
            return !Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false; // cannot tell: the full hook decides
        }
    }

    private static void Drain(Stream stdin)
    {
        try
        {
            stdin.CopyTo(Stream.Null);
        }
        catch (Exception e) when (SearchGuard.IsReadError(e))
        {
        }
    }
}
