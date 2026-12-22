using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Hooks;

/// <summary>
/// <c>inbox_hook.py</c>: the <c>aiflow hook inbox</c> hook (PostToolUse and Stop). Gives a working session the user's
/// amendment of its task. The monitor puts <c>&lt;home&gt;/inbox/&lt;session&gt;.json</c>; the hook takes it atomically (a move
/// into <c>inbox-delivered</c>, by which the monitor marks the delivery) and returns the text: after a tool call as
/// <c>additionalContext</c>, before the end of the turn as the reason to go on. Without a file it says nothing.
/// </summary>
public static class InboxHook
{
    /// <summary>The answer of the hook to one call, or null when there is nothing to deliver.</summary>
    public static JsonObject? Deliver(JsonObject data, string home, TimeProvider time)
    {
        var sid = HookIO.StrOr(data, "session_id");
        var evt = HookIO.StrOr(data, "hook_event_name");
        if (sid.Length == 0 || sid.Contains('/') || sid.Contains('\\'))
        {
            return null;
        }

        var src = Path.Combine(home, "inbox", $"{sid}.json");
        if (!File.Exists(src))
        {
            return null;
        }

        var done = Path.Combine(home, "inbox-delivered");
        Directory.CreateDirectory(done);
        var dst = Path.Combine(done, $"{sid}-{time.GetUtcNow().ToUnixTimeMilliseconds()}.json");
        JsonObject item;
        try
        {
            File.Move(src, dst, overwrite: true); // taken exactly once, even when hooks run in parallel
            if (HookIO.ReadJson(dst) is not JsonObject read)
            {
                return null;
            }

            item = read;
        }
        catch (Exception e) when (SearchGuard.IsReadError(e))
        {
            return null;
        }

        item["at"] = HookIO.UtcStamp(time);
        File.WriteAllBytes(dst, Encoding.UTF8.GetBytes(AiflowJson.Line(item)));
        var text = "[aiflow] " + HookIO.StrOr(item, "text");
        if (evt == "Stop")
        {
            return new JsonObject { ["decision"] = "block", ["reason"] = text };
        }

        return new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject
            {
                ["hookEventName"] = evt.Length > 0 ? evt : "PostToolUse",
                ["additionalContext"] = text,
            },
        };
    }
}
