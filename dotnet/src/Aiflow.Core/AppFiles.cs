using System.Text;

namespace Aiflow.Core;

/// <summary>
/// The texts that are built into the app: the planner rules (<c>prompts/</c>), the project templates
/// (<c>templates/</c>), the worker instructions (<c>agents/worker.md</c>) and the intake rules
/// (<c>skills/intake/SKILL.md</c>). The app never reads the plugin folder. A session reads a text from a file, so
/// <see cref="FilePath"/> writes the text under <c>~/.aiflow/app/&lt;version&gt;/</c> on first need.
/// </summary>
public static class AppFiles
{
    /// <summary>The planner's instructions for a complex task.</summary>
    public const string PlannerPlan = "prompts/planner-plan.md";

    /// <summary>The planner's instructions for a question or an idea.</summary>
    public const string PlannerTalk = "prompts/planner-talk.md";

    /// <summary>The worker agent instructions (the same file as the plugin's agent).</summary>
    public const string Worker = "agents/worker.md";

    /// <summary>The intake rules (the same file as the plugin's skill <c>/aiflow:intake</c>).</summary>
    public const string Intake = "skills/intake/SKILL.md";

    /// <summary>The skill of the aiflow coordinator in the home folder: the files, commands and errors of aiflow.</summary>
    public const string HomeSkill = "home/aiflow-home.md";

    private static readonly Lock Gate = new();

    /// <summary>The names of every built-in text, as <c>folder/file</c>.</summary>
    public static IReadOnlyList<string> Names { get; } =
        [.. typeof(AppFiles).Assembly.GetManifestResourceNames().Order(StringComparer.Ordinal)];

    /// <summary>The built-in text <paramref name="name"/> (<c>folder/file</c>), as it is in the repository.</summary>
    public static string Text(string name)
    {
        using var stream = typeof(AppFiles).Assembly.GetManifestResourceStream(name)
            ?? throw new AiflowError(Lang.L($"в приложении нет файла {name}", $"the app has no file {name}"));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>The folder of the files of this app version: <c>&lt;home&gt;/app/&lt;version&gt;</c>.</summary>
    public static string Folder(string? home = null) => Path.Combine(home ?? AiflowPaths.Home(), "app", BuildInfo.Current);

    /// <summary>
    /// The path of the built-in text <paramref name="name"/> as a file for a session to read: written under
    /// <see cref="Folder"/> when it is missing or differs (a development build keeps one folder for changing texts).
    /// </summary>
    public static string FilePath(string name, string? home = null) =>
        WriteIfDifferent(Path.Combine([Folder(home), .. name.Split('/')]), Text(name));

    /// <summary>
    /// The skill <c>aiflow-home</c> of the aiflow coordinator, written to
    /// <c>&lt;home&gt;/.claude/skills/aiflow-home/SKILL.md</c> when it is missing or differs: Claude Code finds the skills
    /// of the project folder of a session there, and the coordinator runs in the home folder. Returns the path.
    /// </summary>
    public static string HomeSkillPath(string home) =>
        WriteIfDifferent(Path.Combine(home, ".claude", "skills", "aiflow-home", "SKILL.md"), Text(HomeSkill));

    // writes text to path unless the file already holds it; a write goes through a temporary file
    private static string WriteIfDifferent(string path, string text)
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(path) && File.ReadAllText(path, Encoding.UTF8) == text)
                {
                    return path;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp = $"{path}.{Environment.ProcessId}.tmp";
                File.WriteAllText(tmp, text, new UTF8Encoding(false));
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // another process writes the same text at the same moment: its file is as good as ours
                if (!File.Exists(path))
                {
                    throw;
                }
            }
        }

        return path;
    }
}
