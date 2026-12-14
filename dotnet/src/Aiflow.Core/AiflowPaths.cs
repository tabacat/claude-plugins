namespace Aiflow.Core;

/// <summary>Folders of aiflow on this machine (<c>aiflow_core.py</c>).</summary>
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
}
