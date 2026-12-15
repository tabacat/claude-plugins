using System.Text;
using System.Text.RegularExpressions;
using Aiflow.Service;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow intake-rules</c> and <c>aiflow status --intake-rules</c> (<c>cmd_intake_rules</c> of <c>aiflow.py</c>): the
/// rules of taking tasks of the newest installed version of the plugin, for the chat of the coordinator.
/// </summary>
public static partial class IntakeRulesCommand
{
    public static int Run(CliContext c)
    {
        c.Stdout.Write(Text(ServiceClient.NewestInstall().Root));
        return 0;
    }

    /// <summary>
    /// The text of <c>skills/intake/SKILL.md</c> of the install in the folder <paramref name="install"/>: without the
    /// front matter of the skill, <c>$ARGUMENTS</c> replaced.
    /// </summary>
    public static string Text(string install)
    {
        var text = File.ReadAllText(Path.Combine(install, "skills", "intake", "SKILL.md"), new UTF8Encoding(false))
            .Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        text = FrontMatter().Replace(text, string.Empty, 1);
        return text.Replace("$ARGUMENTS", "(the user's last message in this chat)", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\A---\n.*?\n---\n", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex FrontMatter();
}
