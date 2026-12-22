using System.ComponentModel;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

public partial class Dispatcher
{
    /// <summary>
    /// <c>check_serves</c>: the long-running processes of the task (<c>aiflow serve</c>): a dead one is restarted, those
    /// of a finished task are stopped. Stopped before the worktree is removed: the server holds its files.
    /// </summary>
    internal void CheckServes(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        try
        {
            var finished = TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty);
            foreach (var (kind, text) in ServeProcesses.Check(Store, id, finished))
            {
                Emit(t, kind, text);
            }
        }
        catch (Exception e) when (e is AiflowError or IOException or UnauthorizedAccessException or Win32Exception)
        {
            Store.Log(id, new JsonObject { ["serve_error"] = e.Message });
        }
    }
}
