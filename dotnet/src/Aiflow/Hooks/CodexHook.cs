using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Hooks;

/// <summary>
/// The payload of a Codex hook in the shape of a Claude Code hook (<c>aiflow hook &lt;name&gt; --cli codex</c>): the
/// session is the aiflow one (<c>AIFLOW_SESSION</c>, the hosted short id, not the thread of Codex); the shell becomes
/// <c>Bash</c> with the command as one string; a patch becomes one <c>Edit</c> for each file it touches.
/// </summary>
public static partial class CodexHook
{
    /// <summary>The variable with the aiflow session id that the host sets for the CLI.</summary>
    public const string SessionVariable = "AIFLOW_SESSION";

    private static readonly HashSet<string> Shells = new(StringComparer.Ordinal)
    {
        "Bash", "shell", "local_shell", "exec_command", "container.exec", "unified_exec",
    };

    private static readonly HashSet<string> ShellPrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "bash", "sh", "zsh", "dash", "pwsh", "powershell", "cmd", "bash.exe", "sh.exe", "pwsh.exe", "powershell.exe", "cmd.exe",
    };

    /// <summary>The payloads of one Codex call: usually one; a patch of several files gives one per file.</summary>
    public static List<JsonObject> Payloads(JsonObject data, string? session)
    {
        var copy = (JsonObject)data.DeepClone();
        if (!string.IsNullOrEmpty(session))
        {
            copy["session_id"] = session;
        }

        var tool = JsonRead.AsString(copy["tool_name"]);
        var input = copy["tool_input"] as JsonObject ?? [];
        if (tool is not null && Shells.Contains(tool))
        {
            var command = Command(input);
            if (command is not null && PatchText(command) is { } inlinePatch)
            {
                return Edits(copy, inlinePatch);
            }

            copy["tool_name"] = "Bash";
            copy["tool_input"] = new JsonObject { ["command"] = command ?? string.Empty };
            return [copy];
        }

        if (tool == "apply_patch")
        {
            var patch = JsonRead.AsString(input["input"]) ?? JsonRead.AsString(input["patch"])
                ?? (input["command"] is JsonArray arr && arr.Count > 1 ? JsonRead.AsString(arr[^1]) : JsonRead.AsString(input["command"]))
                ?? string.Empty;
            return Edits(copy, patch);
        }

        return [copy];
    }

    /// <summary>
    /// The command of a shell call as one line: a string as it is, an array <c>[bash, -lc, X]</c> as <c>X</c>, any other
    /// array joined by spaces.
    /// </summary>
    public static string? Command(JsonObject input)
    {
        var node = input["command"] ?? input["cmd"];
        if (node is JsonArray list)
        {
            var words = list.Select(JsonRead.AsString).OfType<string>().ToList();
            if (words.Count >= 3 && ShellPrograms.Contains(Path.GetFileName(words[0]))
                && words[1] is "-c" or "-lc" or "-Command" or "/c" or "-NoProfile")
            {
                return words[^1];
            }

            return string.Join(' ', words);
        }

        return JsonRead.AsString(node);
    }

    /// <summary>The files a patch of Codex adds, changes, deletes or moves to.</summary>
    public static List<string> PatchFiles(string patch) =>
        [.. PatchFileRegex().Matches(patch).Select(m => m.Groups[1].Value.Trim()).Where(p => p.Length > 0).Distinct()];

    // a shell call that runs apply_patch with the patch inline
    private static string? PatchText(string command) =>
        command.Contains("*** Begin Patch", StringComparison.Ordinal) && command.TrimStart().StartsWith("apply_patch", StringComparison.Ordinal)
            ? command
            : null;

    private static List<JsonObject> Edits(JsonObject data, string patch)
    {
        var files = PatchFiles(patch);
        if (files.Count == 0)
        {
            return [];
        }

        var list = new List<JsonObject>();
        foreach (var file in files)
        {
            var one = (JsonObject)data.DeepClone();
            one["tool_name"] = "Edit";
            one["tool_input"] = new JsonObject { ["file_path"] = file };
            list.Add(one);
        }

        return list;
    }

    [GeneratedRegex(@"^\*\*\* (?:Add File|Update File|Delete File|Move to): (.+)$", RegexOptions.Multiline)]
    private static partial Regex PatchFileRegex();
}
