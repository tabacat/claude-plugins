using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Core.CliTools;

/// <summary>A CLI the user added: its id (<c>custom-&lt;slug&gt;</c>), name, run command and an optional models command.</summary>
public sealed record CustomCli(string Id, string Name, string Run, string? Models, bool Enabled);

/// <summary>
/// The <c>tools</c> key of the service file (<c>~/.aiflow/config.json</c>): <c>{ "&lt;id&gt;": { "enabled": bool } }</c>
/// for the known CLIs and <c>{ "custom": true, "name", "run", "models"?, "enabled" }</c> for the added ones. An absent
/// entry is the default of the catalogue (<see cref="CliToolSpec.DefaultOn"/>). A machine key: never copied into projects.
/// </summary>
public static class CliToolConfig
{
    /// <summary>The longest name of an added CLI.</summary>
    public const int MaxName = 40;

    /// <summary>The longest command of an added CLI.</summary>
    public const int MaxCommand = 1000;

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
                || !Py.Truthy(entry["custom"]) || Py.AsString(entry["name"]) is not { Length: > 0 } name
                || Py.AsString(entry["run"]) is not { Length: > 0 } run)
            {
                continue;
            }

            var models = Py.AsString(entry["models"]) is { Length: > 0 } m ? m : null;
            output.Add(new CustomCli(id, name, run, models, Enabled(tools, id) ?? true));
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
