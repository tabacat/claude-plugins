using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service;

/// <summary>The session monitor: starts the service and retells the events of one project.</summary>
internal sealed class EventRelay(ServiceSeams seams, ServiceState state)
{
    private double Now => ToastQueue.Seconds(seams.Clock);

    /// <summary>
    /// <c>relay_events</c>: the session monitor. Starts the service and retells the events of its project to
    /// <paramref name="stdout"/>; decides nothing. A fallen service is started again; one stopped by the user
    /// (<c>aiflow down</c>) is reported and the monitor ends.
    /// </summary>
    public int RelayEvents(Store store, TextWriter stdout)
    {
        var events = Path.Combine(store.Runs, "events.jsonl");
        long pos = File.Exists(events) ? new FileInfo(events).Length : 0;
        long.TryParse(Environment.GetEnvironmentVariable("CLAUDE_PID"), out var owner);
        if (Environment.GetEnvironmentVariable("CLAUDE_CODE_SESSION_ID") is { Length: > 0 } session)
        {
            // this session is the coordinator of the project: "Give a task" in the panel opens it
            try
            {
                AiflowJson.Write(Path.Combine(store.Runs, "orchestrator.json"),
                    new JsonObject { ["session_id"] = session, ["pid"] = owner, ["at"] = Time.Iso(seams.Clock) });
            }
            catch (IOException)
            {
            }
        }

        state.Client.Register(store.Root);
        if (ServiceState.ForeignMonitor(store) is var other and not 0)
        {
            seams.Kill(other, true); // a monitor of an older session holds the project: the service needs it no more
        }

        void Say(string line)
        {
            stdout.Write(line + "\n");
            stdout.Flush();
        }

        JsonObject data;
        try
        {
            data = state.Ensure();
        }
        catch (AiflowError e)
        {
            Say($"[aiflow] {e.Message}");
            return 1;
        }

        if (Settings.NotifyStatus(store.Config()))
        {
            var url = ServiceState.PanelUrl(data);
            var note = url.Length > 0 ? Lang.L($"; панель: {url}", $"; panel: {url}")
                : JsonRead.Truthy(data["panel_error"]) ? Lang.L($"; панель недоступна: {JsonRead.Str(data["panel_error"])}", $"; panel unavailable: {JsonRead.Str(data["panel_error"])}")
                : string.Empty;
            Say(Lang.L($"[aiflow] монитор запущен{note}", $"[aiflow] monitor started{note}"));
        }

        var checkedAt = Now;
        while (true)
        {
            seams.Sleep(TimeSpan.FromSeconds(2));
            if (owner != 0 && !ProcessInfo.PidAlive(owner))
            {
                return 0;
            }

            if (Now - checkedAt > 60)
            {
                // the service runs but is older than this app (updated while this session ran): replace it
                checkedAt = Now;
                if (state.Outdated(ServiceState.Info()) && !ServiceState.StoppedByUser())
                {
                    try
                    {
                        state.Ensure();
                    }
                    catch (AiflowError)
                    {
                    }
                }
            }

            if (ServiceState.Info() is null)
            {
                if (ServiceState.StoppedByUser())
                {
                    if (Settings.NotifyStatus(store.Config()))
                    {
                        Say(Lang.L("[aiflow] служба остановлена командой aiflow down; продолжить — aiflow up или /aiflow:resume",
                            "[aiflow] the service was stopped with aiflow down; to go on: aiflow up or /aiflow:resume"));
                    }

                    return 0;
                }

                seams.Sleep(TimeSpan.FromSeconds(3)); // the service may be restarting with a new version
                if (ServiceState.Info() is null)
                {
                    try
                    {
                        state.Ensure();
                    }
                    catch (AiflowError e)
                    {
                        if (Settings.NotifyStatus(store.Config()))
                        {
                            Say(Lang.L($"[aiflow] монитор остановился: {e.Message}", $"[aiflow] monitor stopped: {e.Message}"));
                        }

                        return 1;
                    }
                }
            }

            if (!File.Exists(events))
            {
                continue;
            }

            var size = new FileInfo(events).Length;
            if (size < pos)
            {
                pos = 0; // the events file was made anew
            }

            if (size <= pos)
            {
                continue;
            }

            byte[] chunk;
            using (var f = new FileStream(events, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                f.Seek(pos, SeekOrigin.Begin);
                using var buffer = new MemoryStream();
                f.CopyTo(buffer);
                chunk = buffer.ToArray();
            }

            var end = Array.LastIndexOf(chunk, (byte)'\n') + 1;
            pos += end;
            var cfg = store.Config();
            foreach (var line in System.Text.Encoding.UTF8.GetString(chunk, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                JsonObject? ev;
                try
                {
                    ev = JsonNode.Parse(line) as JsonObject;
                }
                catch (System.Text.Json.JsonException)
                {
                    continue;
                }

                if (ev is not null && Settings.ShouldNotify(cfg, ev["kind"] is null ? string.Empty : JsonRead.Str(ev["kind"])))
                {
                    Say($"[aiflow] {(ev["text"] is null ? string.Empty : JsonRead.Str(ev["text"]))}");
                }
            }
        }
    }
}
