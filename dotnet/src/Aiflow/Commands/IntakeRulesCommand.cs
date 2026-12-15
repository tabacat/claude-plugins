using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow intake-rules</c> and <c>aiflow status --intake-rules</c> (<c>cmd_intake_rules</c> of <c>aiflow.py</c>): the
/// rules of taking tasks built into this app, for the chat of the coordinator.
/// </summary>
public static partial class IntakeRulesCommand
{
    public static int Run(CliContext c)
    {
        c.Stdout.Write(Text(AppFiles.Text(AppFiles.Intake)));
        return 0;
    }

    /// <summary>
    /// The text of the intake skill <paramref name="skill"/> for the chat: without the front matter of the skill,
    /// <c>$ARGUMENTS</c> replaced.
    /// </summary>
    public static string Text(string skill)
    {
        var text = skill.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        text = FrontMatter().Replace(text, string.Empty, 1);
        return text.Replace("$ARGUMENTS", "(the user's last message in this chat)", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\A---\n.*?\n---\n", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex FrontMatter();
}
