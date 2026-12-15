namespace Aiflow.Core;

/// <summary>Folders and files of aiflow on this machine (<c>aiflow_core.py</c>).</summary>
public static class AiflowPaths
{
    /// <summary>The aiflow home: <c>AIFLOW_HOME</c>, else <c>~/.aiflow</c> (<c>aiflow_home()</c>).</summary>
    public static string Home()
    {
        var configured = Environment.GetEnvironmentVariable("AIFLOW_HOME");
        return string.IsNullOrEmpty(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".aiflow")
            : configured;
    }

    /// <summary>
    /// <c>inbox_dirs()</c>: inboxes of running sessions. The plugin hook takes the file <c>&lt;session_id&gt;.json</c>
    /// and moves it to <c>inbox-delivered</c>, where the monitor sees the delivery.
    /// </summary>
    public static (string Inbox, string Delivered) InboxDirs()
    {
        var home = Home();
        return (Path.Combine(home, "inbox"), Path.Combine(home, "inbox-delivered"));
    }

    /// <summary>The worker agent instructions, as a file of this app version (<see cref="AppFiles.FilePath"/>).</summary>
    public static string WorkerMd() => AppFiles.FilePath(AppFiles.Worker);

    /// <summary>The planner's instructions for a complex task, as a file of this app version.</summary>
    public static string PlannerPlanMd() => AppFiles.FilePath(AppFiles.PlannerPlan);

    /// <summary>The planner's instructions for a question or an idea, as a file of this app version.</summary>
    public static string PlannerTalkMd() => AppFiles.FilePath(AppFiles.PlannerTalk);
}
