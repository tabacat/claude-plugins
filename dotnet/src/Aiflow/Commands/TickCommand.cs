using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;

namespace Aiflow.Commands;

/// <summary><c>aiflow tick</c> and the queue pass of the commands (<c>cmd_tick</c>, <c>run_tick_now</c>, <c>queue_or_apply</c>).</summary>
public static class TickCommand
{
    /// <summary><c>cmd_tick</c>: one pass; its events as <c>[aiflow] text</c>.</summary>
    public static int Run(CliContext c)
    {
        List<JsonObject> events;
        try
        {
            events = RunTickNow(c, c.Store(c.Root));
        }
        catch (TaskErrors e)
        {
            // the pass went through, some tasks failed: the events of the others are still shown
            foreach (var ev in e.Events)
            {
                c.Print($"[aiflow] {Py.Str(ev["text"])}");
            }

            throw;
        }

        foreach (var ev in events)
        {
            c.Print($"[aiflow] {Py.Str(ev["text"])}");
        }

        return 0;
    }

    /// <summary>
    /// <c>run_tick_now</c>: a queue pass under <c>tick.lock</c>; <see cref="TickBusy"/> when another one runs longer
    /// than <paramref name="wait"/> seconds (null: <see cref="CliSeams.TickWait"/>).
    /// </summary>
    public static List<JsonObject> RunTickNow(CliContext c, Store store, double? wait = null, Action<string>? log = null)
    {
        var tickLock = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, c.Clock);
        if (!tickLock.Acquire(wait ?? c.Seams.TickWait))
        {
            throw new TickBusy(Lang.L("tick уже выполняется", "a tick is already running"));
        }

        try
        {
            var s = c.Seams;
            var spawners = log is null ? s.Spawners : (s.Spawners ?? new DispatchSpawners()) with { Log = log };
            return new Dispatcher(store, s.Claude?.Invoke(store.Root), s.Gh?.Invoke(store.Root), spawners, c.Clock).Tick();
        }
        finally
        {
            tickLock.Release();
        }
    }

    /// <summary>
    /// <c>queue_or_apply</c>: writes the command into the queue; without the monitor runs a pass now and prints its
    /// events, otherwise asks the service to pass this project now.
    /// </summary>
    public static void QueueOrApply(CliContext c, Store store, JsonObject cmd)
    {
        store.Command(cmd);
        if (!CliContext.MonitorRuns(store))
        {
            foreach (var ev in RunTickNow(c, store))
            {
                c.Print(Py.Str(ev["text"]));
            }
        }
        else
        {
            c.Seams.Service.Poke(store.Root);
        }
    }
}
