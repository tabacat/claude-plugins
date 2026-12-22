using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Queue;
using Aiflow.Tools;

namespace Aiflow.Hooks;

/// <summary>
/// The <c>aiflow hook message-guard</c> hook (PreToolUse of <c>SendMessage</c>). The home chat <c>aiflow-home</c> is the
/// user's own: no session writes to it. A session of aiflow (a task session, a project chat) writes only to its own
/// subagents. The sessions the user runs by hand write to any other session. Anything unclear lets the call through.
/// </summary>
public static partial class MessageGuard
{
    /// <summary>
    /// The answer to one call, or null when it says nothing. <paramref name="home"/> is the aiflow home.
    /// </summary>
    public static JsonObject? Answer(JsonObject data, string home)
    {
        if (Text(data, "tool_name") != "SendMessage")
        {
            return null;
        }

        var to = (HookIO.Get(data, "tool_input") is JsonObject input ? Text(input, "to") : null)?.Trim();
        if (string.IsNullOrEmpty(to))
        {
            return null;
        }

        var sid = HookIO.StrOr(data, "session_id");
        var mark = Read(Path.Combine(home, HomeCoordinator.MarkFile));
        var homeSession = Text(mark, "session_id");
        if (sid.Length > 0 && sid == homeSession)
        {
            return null; // the home chat itself: it must be able to answer other sessions
        }

        var address = Ref().Replace(to, string.Empty);
        var named = address.Equals(HomeCoordinator.Name, StringComparison.OrdinalIgnoreCase);
        if (!named && OwnSubagent(data, to))
        {
            return null;
        }

        if (named || IsHomeSession(address, homeSession) || IsHomeSession(address, Text(mark, "sid"))
            || IsHomeSocket(to, homeSession))
        {
            return SearchGuard.Deny(Reason($"`{to}` is the user's own chat aiflow-home: no session writes to it"));
        }

        return AiflowSession(data, sid, home)
            ? SearchGuard.Deny(Reason($"a message to `{to}` was refused: aiflow sessions do not write to other sessions"))
            : null;
    }

    /// <summary>The text of the refusal.</summary>
    public static string Reason(string what) =>
        $"aiflow: {what}. SendMessage is only for your own subagents. \"Coordinator\" and \"orchestrator\" mean the "
        + "orchestrator of this project. To give it work, queue the tasks yourself: read `aiflow status --intake-rules`, "
        + "then `aiflow enqueue` (JSON on stdin); to add to a task, `aiflow amend <id> --file <file>`. If that does not "
        + "fit, tell the user in your reply. Do not look for another way.";

    private static bool OwnSubagent(JsonObject data, string to)
    {
        if (to == "main" || AgentId().IsMatch(to))
        {
            return true;
        }

        var transcript = HookIO.StrOr(data, "transcript_path");
        if (!transcript.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var folder = Path.Combine(transcript[..^".jsonl".Length], "subagents");
        if (SafeName().IsMatch(to) && File.Exists(Path.Combine(folder, $"agent-{to}.meta.json")))
        {
            return true;
        }

        return Files(folder, "agent-*.meta.json").Any(f => Text(Read(f), "name") == to);
    }

    // the session id or the short id of the chat, also with a prefix such as `local_`
    private static bool IsHomeSession(string address, string? id) =>
        !string.IsNullOrEmpty(id)
        && (address.Equals(id, StringComparison.OrdinalIgnoreCase)
            || address.EndsWith("_" + id, StringComparison.OrdinalIgnoreCase));

    // `uds:<path>`: the socket of the running home chat, as Claude Code records it in <config>/sessions/*.json
    private static bool IsHomeSocket(string to, string? homeSession)
    {
        const string scheme = "uds:";
        if (string.IsNullOrEmpty(homeSession) || !to.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var path = to[scheme.Length..];
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Files(Path.Combine(Transcripts.ClaudeDir(), "sessions"), "*.json")
            .Select(Read)
            .Any(r => Text(r, "sessionId") == homeSession
                && Text(r, "messagingSocketPath") is { } socket && socket.Equals(path, comparison));
    }

    // a task session (guard file), an aiflow agent of the main session, or the chat of the project
    private static bool AiflowSession(JsonObject data, string sid, string home)
    {
        if (SearchGuard.IsSessionId(sid) && File.Exists(Path.Combine(home, "guard", $"{sid}.json")))
        {
            return true;
        }

        if (HookIO.StrOr(data, "agent_type").StartsWith("aiflow:", StringComparison.Ordinal)
            && !JsonRead.Truthy(HookIO.Get(data, "agent_id")))
        {
            return true;
        }

        return sid.Length > 0 && PromptHook.StateDir(HookIO.StrOr(data, "cwd", ".")) is { } dir
            && PromptHook.Coordinator(dir, sid);
    }

    private static string? Text(JsonObject? obj, string key) => JsonRead.AsString(HookIO.Get(obj, key));

    private static JsonObject? Read(string path)
    {
        try
        {
            return HookIO.ReadJson(path) as JsonObject;
        }
        catch (Exception e) when (SearchGuard.IsReadError(e))
        {
            return null; // an unreadable file matches nothing
        }
    }

    private static string[] Files(string folder, string pattern)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetFiles(folder, pattern) : [];
        }
        catch (Exception e) when (SearchGuard.IsReadError(e))
        {
            return [];
        }
    }

    // `name [3fa9c1]`: the mark that tells two sessions of one name apart
    [GeneratedRegex(@"\s*\[[^\[\]]*\]\z")]
    private static partial Regex Ref();

    [GeneratedRegex(@"\Aa[0-9a-f]{16}\z")]
    private static partial Regex AgentId();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]+\z")]
    private static partial Regex SafeName();
}
