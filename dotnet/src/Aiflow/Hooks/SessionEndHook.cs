using System.Text.Json.Nodes;
using Aiflow.Commands;
using Aiflow.Core;

namespace Aiflow.Hooks;

/// <summary>
/// The <c>aiflow hook session-end</c> hook (<c>Stop</c> and <c>SessionEnd</c>): a Claude session of a queue task ended its
/// turn or ended, so the service passes the project at once instead of in its turn. Reads only the queue files: no
/// <c>claude agents</c>, no <c>gh</c>. A session outside the queue (the user's chat, the coordinator) changes nothing.
/// Never prints anything: the answer is always null.
/// </summary>
public static class SessionEndHook
{
    /// <summary>Pokes the service when the session belongs to a non-terminal task of its project; always null.</summary>
    public static JsonObject? Poke(JsonObject data, CliSeams seams)
    {
        var cwd = HookIO.StrOr(data, "cwd");
        var sid = HookIO.StrOr(data, "session_id");
        if (cwd.Length == 0)
        {
            return null;
        }

        string root;
        try
        {
            root = seams.RepoRootOf(cwd);
        }
        catch (AiflowError)
        {
            return null; // not a repository
        }

        var store = new Store(root, seams.Time);
        if (!store.Initialized || !CliContext.MonitorRuns(store))
        {
            return null;
        }

        if (store.Tasks().Any(t => Belongs(t, root, cwd, sid)))
        {
            seams.Service.Poke(store.Root);
        }

        return null;
    }

    // a non-terminal task whose worktree holds the folder of the session, or that has the session in its sessions: the
    // folder covers a session whose full id is not written yet (only the short id is until a later pass)
    private static bool Belongs(JsonObject t, string root, string cwd, string sid)
    {
        if (Py.AsString(t["state"]) is { } state && TaskStates.Terminal.Contains(state))
        {
            return false;
        }

        var id = Py.Str(t["id"]);
        if (id.Length > 0 && Inside(Path.Combine(root, ".claude", "worktrees", id), cwd))
        {
            return true;
        }

        if (sid.Length == 0)
        {
            return false;
        }

        foreach (var (_, list) in t["sessions"] as JsonObject ?? [])
        {
            if ((list as JsonArray ?? []).OfType<JsonObject>().Any(e => Py.AsString(e["session_id"]) == sid))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Inside(string folder, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var head = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full.Equals(head, comparison)
            || full.StartsWith(head + Path.DirectorySeparatorChar, comparison);
    }
}
