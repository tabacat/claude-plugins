using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Hooks;

/// <summary>
/// The hooks of the CLIs aiflow hosts (<c>aiflow hook &lt;name&gt; --cli &lt;tool&gt;</c>): the payload of the CLI in the
/// shape of Claude Code's, and the answer back in the shape the CLI takes. One row per CLI: the dispatch stays a table.
/// </summary>
public static class AgentCliHooks
{
    /// <summary>The payloads of a hook call of <paramref name="cli"/> (null: Claude Code itself).</summary>
    public static List<JsonObject> Payloads(string? cli, JsonObject data, string? session) => cli switch
    {
        CliCatalog.Codex => CodexHook.Payloads(data, session),
        CliCatalog.Qwen => QwenHook.Payloads(data, session),
        CliCatalog.Antigravity => AntigravityHook.Payloads(data, session),
        _ => [data],
    };

    /// <summary>The answer of a hook (in the shape of Claude Code's) for <paramref name="cli"/>.</summary>
    public static JsonObject? Answer(string? cli, JsonObject? answer) =>
        cli == CliCatalog.Antigravity ? AntigravityHook.Answer(answer) : answer;
}

/// <summary>
/// The payload of a Qwen Code hook (<c>--cli qwen</c>). Qwen Code sends the shape of Claude Code (<c>hook_event_name</c>,
/// <c>tool_name</c>, <c>tool_input</c>) and takes its answers; only its tools have other names: the shell
/// (<c>run_shell_command</c>) becomes <c>Bash</c>, <c>write_file</c> <c>Write</c>, <c>edit</c> and <c>replace</c>
/// <c>Edit</c>. The session is the aiflow one (<c>AIFLOW_SESSION</c>).
/// </summary>
public static class QwenHook
{
    public static List<JsonObject> Payloads(JsonObject data, string? session)
    {
        var copy = (JsonObject)data.DeepClone();
        if (!string.IsNullOrEmpty(session))
        {
            copy["session_id"] = session;
        }

        var input = copy["tool_input"] as JsonObject ?? [];
        switch (JsonRead.AsString(copy["tool_name"]))
        {
            case "run_shell_command" or "shell":
                copy["tool_name"] = "Bash";
                copy["tool_input"] = new JsonObject { ["command"] = CodexHook.Command(input) ?? string.Empty };
                break;
            case "write_file":
                copy["tool_name"] = "Write";
                copy["tool_input"] = new JsonObject { ["file_path"] = FilePath(input) };
                break;
            case "edit" or "replace":
                copy["tool_name"] = "Edit";
                copy["tool_input"] = new JsonObject { ["file_path"] = FilePath(input) };
                break;
        }

        return [copy];
    }

    private static string FilePath(JsonObject input) =>
        JsonRead.AsString(input["file_path"]) ?? JsonRead.AsString(input["absolute_path"]) ?? JsonRead.AsString(input["path"]) ?? string.Empty;
}

/// <summary>
/// The payload of an Antigravity CLI hook (<c>--cli antigravity</c>): camelCase (<c>conversationId</c>, <c>cwd</c>,
/// <c>hookEventName</c>, <c>toolCall{name,args}</c>). <c>run_command</c> (<c>CommandLine</c>) becomes <c>Bash</c>,
/// <c>write_file</c> and <c>edit_file</c> (<c>Path</c>) <c>Write</c> and <c>Edit</c>, <c>PreInvocation</c> the
/// <c>UserPromptSubmit</c> of the prompt hook. The hooks live in the project's <c>.agents/hooks.json</c>, which the
/// user's own <c>agy</c> runs read too: without <c>AIFLOW_SESSION</c> there is no payload, so no opinion.
/// </summary>
public static class AntigravityHook
{
    public static List<JsonObject> Payloads(JsonObject data, string? session)
    {
        if (string.IsNullOrEmpty(session))
        {
            return [];
        }

        var evt = JsonRead.AsString(data["hookEventName"]) ?? JsonRead.AsString(data["hook_event_name"]) ?? string.Empty;
        var payload = new JsonObject
        {
            ["session_id"] = session,
            ["cwd"] = data["cwd"]?.DeepClone() ?? data["workspace"]?.DeepClone(),
            ["hook_event_name"] = evt switch
            {
                "PreInvocation" => "UserPromptSubmit",
                "PostInvocation" => "Stop",
                _ => evt,
            },
        };
        if (First(data, "prompt", "userPrompt", "input") is { } prompt)
        {
            payload["prompt"] = prompt;
        }

        if (data["toolCall"] is JsonObject call)
        {
            var name = JsonRead.AsString(call["name"]) ?? string.Empty;
            var args = call["args"] as JsonObject ?? call["parameters"] as JsonObject ?? [];
            (payload["tool_name"], payload["tool_input"]) = name switch
            {
                "run_command" => ((JsonNode?)"Bash", (JsonNode?)new JsonObject { ["command"] = First(args, "CommandLine", "commandLine", "command") ?? string.Empty }),
                "write_file" => ("Write", new JsonObject { ["file_path"] = First(args, "Path", "path", "TargetFile") ?? string.Empty }),
                "edit_file" => ("Edit", new JsonObject { ["file_path"] = First(args, "Path", "path", "TargetFile") ?? string.Empty }),
                _ => (name, args.DeepClone()),
            };
        }

        return [payload];
    }

    /// <summary>
    /// The answer for Antigravity: a refusal (<c>permissionDecision: deny</c>) becomes <c>{"decision":"deny","reason"}</c>
    /// (the CLI blocks only on exit 0 with that answer); the others go as they are.
    /// </summary>
    public static JsonObject? Answer(JsonObject? answer)
    {
        if (answer?["hookSpecificOutput"] is JsonObject specific && JsonRead.AsString(specific["permissionDecision"]) == "deny")
        {
            return new JsonObject
            {
                ["decision"] = "deny",
                ["reason"] = specific["permissionDecisionReason"]?.DeepClone() ?? "aiflow",
            };
        }

        return answer;
    }

    private static string? First(JsonObject o, params string[] keys) =>
        keys.Select(k => JsonRead.AsString(o[k])).FirstOrDefault(v => !string.IsNullOrEmpty(v));
}
