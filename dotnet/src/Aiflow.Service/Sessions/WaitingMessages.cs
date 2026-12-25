using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools.Sessions;

namespace Aiflow.Service.Sessions;

/// <summary>
/// Sends the messages that wait in the records of the sessions for the end of the usage limit
/// (<see cref="HolderStart.SendAt"/>): the holder of such a session has ended, and only the service starts the next one by
/// itself. The records keep all of the state, so a restart of the service or of the computer loses nothing. While the
/// subscription of the session waits for the permission of the user (<see cref="LimitGate"/>), they go on waiting and no
/// attempt is counted.
/// </summary>
public static class WaitingMessages
{
    /// <summary>One look at all sessions: starts a holder for each whose time has come.</summary>
    public static void Send(HostedSeams? seams, DateTimeOffset now, Action<string> log)
    {
        LimitGate? gate = null;
        foreach (var record in HostedSessions.All(seams?.Home))
        {
            if (record["limit_wait"] is not JsonObject || !Due(record, now, seams?.Home))
            {
                continue;
            }

            var sid = JsonRead.Str(record["sid"]);
            gate ??= LimitGate.Read(seams?.Home);
            if (gate.Of(HostedSessions.ToolOf(sid), JsonRead.AsString(record["model"])) is not null)
            {
                continue;
            }

            var root = JsonRead.AsString(record["root"]) ?? JsonRead.AsString(record["cwd"]) ?? seams?.Home ?? AiflowPaths.Home();
            if (SessionClis.OwnerOf(sid, root, seams) is not HolderCli cli || cli.Live(record) || cli.Starting(record))
            {
                continue;
            }

            string? error;
            try
            {
                error = cli.Continue(sid, refuseRunning: false) is (null, var output) ? output : null;
            }
            catch (AiflowError e)
            {
                error = e.Message;
            }

            if (error is null)
            {
                log($"{sid}: лимит сброшен, ждавшие сообщения отправлены");
                continue;
            }

            log($"{sid}: ждавшие сообщения не отправлены: {error}");
            // a start that did not get to the record would be tried again in each round
            HostedSessions.TryUpdate(sid, r =>
            {
                if (Due(r, now, seams?.Home) && !cli.Live(r) && !cli.Starting(r))
                {
                    HolderStart.Attempt(r);
                }
            }, seams?.Home);
        }
    }

    private static bool Due(JsonObject record, DateTimeOffset now, string? home) =>
        HolderStart.AnyWaits(record)
        && JsonRead.AsString(record["status"]) != HostedSessions.Stopped
        && !HolderCli.FixedLaunch(record)
        && !HolderStart.GaveUp(record)
        && HolderStart.SendAt(record, home) <= now;
}
