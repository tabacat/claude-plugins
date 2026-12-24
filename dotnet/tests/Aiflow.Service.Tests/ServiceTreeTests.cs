using System.Diagnostics;
using Aiflow.Core;

namespace Aiflow.Service.Tests;

public sealed class ServiceTreeTests
{
    private const int Service = 10;

    // pid → (parent, start time)
    private static List<int> Below(int self, int[] sessions, params (int Pid, int Parent, double? Start)[] processes)
    {
        var all = processes.ToList();
        if (all.TrueForAll(p => p.Pid != Service)) all.Add((Service, 1, 100));
        return ServiceTree.Below(Service, self, all.ToDictionary(p => p.Pid, p => p.Parent), sessions.ToHashSet(),
            pid => all.FirstOrDefault(p => p.Pid == pid).Start);
    }

    [Fact]
    public void Everything_below_the_service_goes_and_nothing_else() =>
        Assert.Equal([20, 21], Below(90, [], (20, Service, 110), (21, 20, 120), (30, 1, 110), (90, 30, 130)));

    [Fact]
    public void A_down_of_the_tray_icon_spares_itself_and_the_icon() =>
        Assert.Equal([22, 23], Below(21, [], (20, Service, 110), (21, 20, 200), (22, Service, 110), (23, 20, 120)));

    [Fact]
    public void Sessions_of_the_service_stay_with_their_children_and_a_holder_of_a_reviewer_goes_with_it() =>
        Assert.Equal([30, 31], Below(90, [20, 31], (20, Service, 110), (21, 20, 120), (30, Service, 110), (31, 30, 120), (90, 1, 130)));

    [Fact]
    public void A_process_older_than_its_parent_belongs_to_an_earlier_owner_of_the_pid() =>
        Assert.Empty(Below(90, [], (20, Service, 50), (21, 20, 120), (22, Service, null), (90, 1, 130)));

    [Fact]
    public void A_loop_of_reused_pids_ends() =>
        Assert.Equal([20], Below(40, [], (20, Service, 100), (Service, 20, 100), (40, 41, 100), (41, 40, 100)));

    [SkippableFact]
    public void Kill_with_the_tree_stops_the_process_and_its_child()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the tree of ServiceTree is of Windows");
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        using var parent = Process.Start(new ProcessStartInfo(Path.Combine(system, "cmd.exe"), $"/c \"{Path.Combine(system, "PING.EXE")}\" -n 60 127.0.0.1")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        // by the process and not by the text of ping: the text is in the language of Windows
        var child = 0;
        Assert.True(SpinWait.SpinUntil(() => (child = Ping(parent.Id)) != 0, TimeSpan.FromSeconds(10)), "ping did not start");

        Assert.True(ServiceState.KillProcess(parent.Id, tree: true));

        Assert.True(SpinWait.SpinUntil(() => !ProcessInfo.PidAlive(child), TimeSpan.FromSeconds(10)));
    }

    // the ping that the process started, or 0
    private static int Ping(int parent)
    {
        var parents = Aiflow.Queue.Dispatch.ServeProcesses.ParentPids();
        var found = 0;
        foreach (var process in Process.GetProcessesByName("PING"))
        {
            using (process)
            {
                if (parents.GetValueOrDefault(process.Id) == parent) found = process.Id;
            }
        }

        return found;
    }
}
