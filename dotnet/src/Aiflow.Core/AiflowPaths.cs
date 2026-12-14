namespace Aiflow.Core;

/// <summary>Folders and files of aiflow on this machine and in the plugin (<c>aiflow_core.py</c>).</summary>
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

    /// <summary>The plugin root (<c>PLUGIN_ROOT</c>): <c>AIFLOW_PLUGIN_ROOT</c>, else the folder of the manifest above this executable.</summary>
    public static string? PluginRoot() =>
        BuildInfo.FindPluginRoot(Environment.GetEnvironmentVariable(BuildInfo.PluginRootVariable), AppContext.BaseDirectory);

    /// <summary><c>scripts/</c> of the plugin.</summary>
    public static string? Scripts() => InPlugin("scripts");

    /// <summary>The Python entry point <c>scripts/aiflow.py</c>.</summary>
    public static string? Entry() => InPlugin("scripts", "aiflow.py");

    /// <summary><c>templates/</c> of the plugin.</summary>
    public static string? Templates() => InPlugin("templates");

    /// <summary>The worker agent instructions (<c>WORKER_MD</c>).</summary>
    public static string? WorkerMd() => InPlugin("agents", "worker.md");

    /// <summary>The planner's instructions for a complex task (<c>PLANNER_PLAN_MD</c>).</summary>
    public static string? PlannerPlanMd() => InPlugin("prompts", "planner-plan.md");

    /// <summary>The planner's instructions for a question or an idea (<c>PLANNER_TALK_MD</c>).</summary>
    public static string? PlannerTalkMd() => InPlugin("prompts", "planner-talk.md");

    private static string? InPlugin(params string[] parts) =>
        PluginRoot() is { } root ? Path.Combine([root, .. parts]) : null;
}
