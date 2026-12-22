using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Hooks;

/// <summary>
/// <c>prompt_hook.py</c>: the <c>aiflow hook prompt</c> hook (UserPromptSubmit). Keeps the user's messages from which
/// the coordinator queues a task in <c>&lt;project&gt;/.aiflow/user_prompts/&lt;session&gt;.json</c>; <c>aiflow enqueue</c>
/// attaches them to the task. Writes only for the coordinator chat of the project or a <c>/aiflow:intake</c> message.
/// </summary>
public static partial class PromptHook
{
    /// <summary>Messages of one session since its last queued task, at most.</summary>
    public const int Keep = 20;

    /// <summary><c>state_dir</c>: <c>.aiflow</c> or <c>runs</c> of the folder, the one that has a <c>config.json</c>.</summary>
    public static string? StateDir(string cwd)
    {
        foreach (var name in new[] { ".aiflow", "runs" })
        {
            var d = Path.Combine(cwd, name);
            if (File.Exists(Path.Combine(d, "config.json")))
            {
                return d;
            }
        }

        return null;
    }

    /// <summary><c>coordinator</c>: the session is the coordinator chat of the project or the session with the monitor.</summary>
    public static bool Coordinator(string dir, string sid)
    {
        foreach (var name in new[] { "orchestrator_chat.json", "orchestrator.json" })
        {
            try
            {
                if (HookIO.ReadJson(Path.Combine(dir, name)) is JsonObject o && JsonRead.AsString(HookIO.Get(o, "session_id")) == sid)
                {
                    return true;
                }
            }
            catch (Exception e) when (SearchGuard.IsReadError(e))
            {
            }
        }

        return false;
    }

    /// <summary>Records the message of one hook call; never answers (null).</summary>
    public static JsonObject? Record(JsonObject data, TimeProvider time)
    {
        // outside an aiflow project first: that is most calls
        var dir = StateDir(HookIO.StrOr(data, "cwd", "."));
        if (dir is null)
        {
            return null;
        }

        var sid = HookIO.StrOr(data, "session_id");
        var prompt = HookIO.StrOr(data, "prompt");
        if (sid.Length == 0 || sid.Contains('/') || sid.Contains('\\') || HookIO.Strip(prompt).Length == 0)
        {
            return null;
        }

        var intake = Intake().Match(prompt);
        if (!intake.Success && !Coordinator(dir, sid))
        {
            return null;
        }

        var text = Service().Replace(intake.Success ? prompt[intake.Length..] : prompt, string.Empty);
        if (HookIO.Strip(text).Length == 0)
        {
            return null;
        }

        var path = Path.Combine(dir, "user_prompts", $"{sid}.json");
        var items = new List<JsonNode?>();
        try
        {
            if (HookIO.ReadJson(path) is JsonObject old && HookIO.Get(old, "items") is JsonArray list)
            {
                items.AddRange(list.Select(x => x?.DeepClone()));
            }
        }
        catch (Exception e) when (SearchGuard.IsReadError(e))
        {
        }

        items.Add(new JsonObject { ["at"] = HookIO.UtcStamp(time), ["text"] = HookIO.Strip(text) });
        var kept = new JsonArray([.. items.Skip(Math.Max(0, items.Count - Keep))]);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = Path.ChangeExtension(path, ".tmp");
            File.WriteAllBytes(tmp, Encoding.UTF8.GetBytes(AiflowJson.Line(new JsonObject { ["items"] = kept })));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    [GeneratedRegex(@"\A\s*/(?:aiflow:)?intake\b\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Intake();

    // Claude Code adds service blocks to the message (a monitor event, a reminder): they are not the user's words
    [GeneratedRegex(@"<(task-notification|system-reminder)>.*?</\1>\s*", RegexOptions.Singleline)]
    private static partial Regex Service();
}
