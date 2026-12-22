using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Core.CliTools;

/// <summary>
/// A CLI the user added: its id (<c>custom-&lt;slug&gt;</c>), name, run command and an optional models command. With a
/// continuation command (<paramref name="Resume"/>, <c>{session}</c> the id of its conversation) and the regular
/// expression that finds that id in its output (<paramref name="SessionRe"/>) it can run the session roles.
/// </summary>
public sealed record CustomCli(string Id, string Name, string Run, string? Models, bool Enabled, string? Resume = null,
    string? SessionRe = null)
{
    /// <summary>The CLI can run the session roles: it has a continuation command.</summary>
    public bool Session => Resume is { Length: > 0 } && SessionRe is { Length: > 0 };
}

/// <summary>
/// The <c>tools</c> key of the service file (<c>~/.aiflow/config.json</c>): <c>{ "&lt;id&gt;": { "enabled": bool } }</c>
/// for the known CLIs and <c>{ "custom": true, "name", "run", "models"?, "resume"?, "session_re"?, "enabled" }</c> for
/// the added ones. An absent entry is the default of the catalogue (<see cref="CliToolSpec.DefaultOn"/>). A machine key:
/// never copied into projects.
/// </summary>
public static class CliToolConfig
{
    /// <summary>The longest name of an added CLI.</summary>
    public const int MaxName = 40;

    /// <summary>The longest command of an added CLI.</summary>
    public const int MaxCommand = 1000;

    /// <summary>The longest regular expression of the session id.</summary>
    public const int MaxSessionRe = 300;

    /// <summary>The value of <c>enabled</c> written for <paramref name="id"/>, or null when there is none.</summary>
    public static bool? Enabled(JsonObject tools, string id) =>
        tools[id] is JsonObject entry && entry["enabled"] is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? v.GetValueKind() == JsonValueKind.True
            : null;

    /// <summary>A known CLI is enabled: the written value, else the default of the catalogue when it is found.</summary>
    public static bool IsEnabled(JsonObject tools, CliToolSpec spec, bool found) => Enabled(tools, spec.Id) ?? (spec.DefaultOn && found);

    /// <summary>The added CLIs, in the order of the file; an entry without a name or a run command is skipped.</summary>
    public static IReadOnlyList<CustomCli> Customs(JsonObject tools)
    {
        var output = new List<CustomCli>();
        foreach (var (id, node) in tools)
        {
            if (!id.StartsWith(CliCatalog.CustomPrefix, StringComparison.Ordinal) || node is not JsonObject entry
                || !JsonRead.Truthy(entry["custom"]) || JsonRead.AsString(entry["name"]) is not { Length: > 0 } name
                || JsonRead.AsString(entry["run"]) is not { Length: > 0 } run)
            {
                continue;
            }

            var models = JsonRead.AsString(entry["models"]) is { Length: > 0 } m ? m : null;
            // the continuation goes only with its session id expression: one without the other is no session CLI
            var resume = JsonRead.AsString(entry["resume"]) is { Length: > 0 } r ? r : null;
            var sessionRe = JsonRead.AsString(entry["session_re"]) is { Length: > 0 } s ? s : null;
            if (resume is null || sessionRe is null)
            {
                resume = sessionRe = null;
            }

            output.Add(new CustomCli(id, name, run, models, Enabled(tools, id) ?? true, resume, sessionRe));
        }

        return output;
    }

    /// <summary>The entry of an added CLI in <c>tools</c>.</summary>
    public static JsonObject Entry(CustomCli cli)
    {
        var entry = new JsonObject { ["custom"] = true, ["name"] = cli.Name, ["run"] = cli.Run };
        if (cli.Models is not null)
        {
            entry["models"] = cli.Models;
        }

        if (cli.Session)
        {
            entry["resume"] = cli.Resume;
            entry["session_re"] = cli.SessionRe;
        }

        entry["enabled"] = cli.Enabled;
        return entry;
    }

    /// <summary>The id of an added CLI of <paramref name="name"/>: <c>custom-</c> and the name in lower case letters, digits and dashes.</summary>
    public static string IdOf(string name)
    {
        var slug = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                slug.Append(c);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        return CliCatalog.CustomPrefix + slug.ToString().Trim('-');
    }

    /// <summary>Why <paramref name="name"/> is not a valid name of an added CLI, or null.</summary>
    public static string? CheckName(string name)
    {
        var value = name.Trim();
        if (value.Length == 0)
        {
            return Lang.L("впишите название", "enter a name");
        }

        if (value.Length > MaxName || value.Any(char.IsControl))
        {
            return Lang.L($"название: одна строка до {MaxName} символов", $"name: one line of up to {MaxName} characters");
        }

        return IdOf(value) == CliCatalog.CustomPrefix
            ? Lang.L("в названии нужна хотя бы одна латинская буква или цифра", "the name needs at least one Latin letter or digit")
            : null;
    }

    /// <summary>Why <paramref name="run"/> is not a valid run command, or null: one line with <c>{prompt}</c>.</summary>
    public static string? CheckRun(string run)
    {
        var value = run.Trim();
        if (value.Length == 0)
        {
            return Lang.L("впишите команду запуска", "enter the run command");
        }

        if (value.Length > MaxCommand || value.Any(char.IsControl))
        {
            return Lang.L($"команда: одна строка до {MaxCommand} символов", $"command: one line of up to {MaxCommand} characters");
        }

        return value.Contains("{prompt}", StringComparison.Ordinal)
            ? null
            : Lang.L("в команде нужен {prompt}: туда aiflow подставит файл с заданием",
                "the command needs {prompt}: aiflow puts the file of the task there");
    }

    /// <summary>Why <paramref name="models"/> is not a valid models command, or null; empty is valid (no list).</summary>
    public static string? CheckModels(string models)
    {
        var value = models.Trim();
        return value.Length <= MaxCommand && !value.Any(char.IsControl)
            ? null
            : Lang.L($"команда списка: одна строка до {MaxCommand} символов", $"list command: one line of up to {MaxCommand} characters");
    }

    /// <summary>
    /// Why the continuation command <paramref name="resume"/> and the session id expression <paramref name="sessionRe"/>
    /// are not valid, with the field at fault (<c>resume</c> or <c>session_re</c>), or null. Both empty is valid (no
    /// sessions); one needs the other. The command is one line with <c>{session}</c> and <c>{prompt}</c>; the expression
    /// compiles and has a group (the id).
    /// </summary>
    public static (string Field, string Message)? CheckResume(string resume, string sessionRe)
    {
        var command = resume.Trim();
        var pattern = sessionRe.Trim();
        if (command.Length == 0 && pattern.Length == 0)
        {
            return null;
        }

        if (command.Length == 0)
        {
            return ("resume", Lang.L("впишите команду продолжения: выражение id сессии нужно только с ней",
                "enter the continuation command: the session id expression goes only with it"));
        }

        if (command.Length > MaxCommand || command.Any(char.IsControl))
        {
            return ("resume", Lang.L($"команда продолжения: одна строка до {MaxCommand} символов",
                $"continuation command: one line of up to {MaxCommand} characters"));
        }

        if (!command.Contains("{session}", StringComparison.Ordinal) || !command.Contains("{prompt}", StringComparison.Ordinal))
        {
            return ("resume", Lang.L("в команде продолжения нужны {session} и {prompt}: туда aiflow подставит id сессии и файл с сообщением",
                "the continuation command needs {session} and {prompt}: aiflow puts the session id and the file of the message there"));
        }

        if (pattern.Length == 0)
        {
            return ("session_re", Lang.L("впишите выражение, которое находит id сессии в выводе CLI",
                "enter the expression that finds the session id in the output of the CLI"));
        }

        if (pattern.Length > MaxSessionRe || pattern.Any(char.IsControl))
        {
            return ("session_re", Lang.L($"выражение: одна строка до {MaxSessionRe} символов",
                $"expression: one line of up to {MaxSessionRe} characters"));
        }

        try
        {
            var regex = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
            return regex.GetGroupNumbers().Length >= 2
                ? null
                : ("session_re", Lang.L("в выражении нужна группа в скобках: её текст — id сессии",
                    "the expression needs a group in parentheses: its text is the session id"));
        }
        catch (ArgumentException e)
        {
            return ("session_re", Lang.L("выражение не разбирается: ", "the expression does not parse: ") + e.Message);
        }
    }

    /// <summary>
    /// The words of a command of a CLI the user added: <c>{prompt}</c> becomes <paramref name="promptFile"/>,
    /// <c>{session}</c> <paramref name="session"/>, <c>{model}</c> the model; with no model the word goes, and the flag
    /// before it (<c>--model {model}</c>) too.
    /// </summary>
    public static List<string> Template(string command, string promptFile, string model, string session = "")
    {
        var output = new List<string>();
        foreach (var word in Words(command))
        {
            if (word.Contains("{model}", StringComparison.Ordinal) && model.Length == 0)
            {
                if (word == "{model}" && output.Count > 1 && output[^1].StartsWith('-'))
                {
                    output.RemoveAt(output.Count - 1);
                }

                continue;
            }

            output.Add(word.Replace("{prompt}", promptFile, StringComparison.Ordinal)
                .Replace("{session}", session, StringComparison.Ordinal)
                .Replace("{model}", model, StringComparison.Ordinal));
        }

        return output;
    }

    /// <summary>
    /// The words of a command line: split at blanks, a pair of double or single quotes keeps blanks inside one word.
    /// </summary>
    public static IReadOnlyList<string> Words(string line)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var any = false;
        char quote = '\0';
        foreach (var c in line)
        {
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else
                {
                    word.Append(c);
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                any = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (any || word.Length > 0)
                {
                    words.Add(word.ToString());
                    word.Clear();
                    any = false;
                }
            }
            else
            {
                word.Append(c);
            }
        }

        if (any || word.Length > 0)
        {
            words.Add(word.ToString());
        }

        return words;
    }
}
