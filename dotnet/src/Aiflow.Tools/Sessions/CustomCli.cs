using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// A CLI the user added (<c>custom-&lt;slug&gt;</c>) as a session CLI, when it has a continuation command. The first
/// turn is its run command, <c>{prompt}</c> a file of the job folder with the rules of the session and the prompt; the
/// output is plain text, and the first group of its session id expression in a line is the conversation. The next turn
/// is the continuation command with <c>{session}</c> that id and <c>{prompt}</c> a file with the message. When the
/// output named no id, the next turn is a new run whose file holds the rules, a short history of the conversation and
/// the message. <c>{model}</c> is the model of the session; the mode and the effort are not passed. The commands are kept
/// in the record at the launch: a later change in "Tools" applies to new sessions. No interactive conversation, no
/// aiflow hooks, no write limits from aiflow.
/// </summary>
public sealed class CustomSessionCli(string root, string toolId, CustomCli? entry, HostedSeams? seams = null) : HostedCli(root, seams)
{
    /// <summary>The longest history put into the file of a new run.</summary>
    public const int HistoryChars = 8000;

    /// <summary>The longest entry of that history.</summary>
    public const int HistoryEntry = 1500;

    public override string Tool => toolId;

    /// <summary>The entry of the CLI in "Tools"; null when it was removed there.</summary>
    public CustomCli? Entry => entry;

    protected override bool PromptInArgs => true;

    // the whole command comes from TurnArgs: its first word is the program (checked by LaunchError and TurnError)
    protected override IReadOnlyList<string>? Program() => [];

    protected override string? LaunchError()
    {
        if (entry is null)
        {
            return Lang.L($"CLI «{toolId}» удалён из «Инструментов»", $"the CLI “{toolId}” was removed from Tools");
        }

        if (!entry.Session)
        {
            return Lang.L($"у CLI «{entry.Name}» нет команды продолжения — добавьте её в «Инструменты»",
                $"the CLI “{entry.Name}” has no continuation command — add it in Tools");
        }

        return Missing(entry.Name, entry.Run);
    }

    // a session that started goes on with the commands of its record: an edit or a removal in "Tools" applies to new
    // sessions only
    protected override string? TurnError(JsonObject record)
    {
        var name = entry?.Name ?? toolId;
        var run = JsonRead.AsString(record["run"]) ?? entry?.Run;
        var resume = JsonRead.AsString(record["resume"]) ?? entry?.Resume;
        if (run is not { Length: > 0 } || resume is not { Length: > 0 })
        {
            return LaunchError();
        }

        return Missing(name, JsonRead.AsString(record["thread_id"]) is { Length: > 0 } ? resume : run);
    }

    private string? Missing(string name, string command) => Exe(command) is null
        ? Lang.L($"программа CLI «{name}» не найдена: {FirstWord(command)}", $"the program of the CLI “{name}” is not found: {FirstWord(command)}")
        : null;

    protected override void Stamp(JsonObject record)
    {
        if (entry is null)
        {
            return;
        }

        record["run"] = entry.Run;
        record["resume"] = entry.Resume;
        record["session_re"] = entry.SessionRe;
    }

    public override IReadOnlyList<string> TurnArgs(JsonObject record, string prompt)
    {
        var model = JsonRead.AsString(record["model"]) ?? string.Empty;
        var thread = JsonRead.AsString(record["thread_id"]);
        List<string> words;
        if (thread is { Length: > 0 } && (JsonRead.AsString(record["resume"]) ?? entry?.Resume) is { Length: > 0 } resume)
        {
            words = CliToolConfig.Template(resume, PromptFile(record, prompt), model, thread);
        }
        else
        {
            var text = new StringBuilder(JsonRead.Str(JsonRead.Or(record["instructions"], JsonValue.Create(string.Empty))).TrimEnd()).Append("\n\n");
            if (JsonRead.Truthy(record["history"]) && History(JsonRead.Str(record["sid"])) is { Length: > 0 } history)
            {
                text.Append("# The conversation so far\n\n").Append(history).Append("\n\n# Your next message\n\n");
            }

            text.Append(prompt);
            words = CliToolConfig.Template(JsonRead.AsString(record["run"]) ?? entry?.Run ?? string.Empty, PromptFile(record, text.ToString()), model);
        }

        if (words.Count > 0 && Seams.Which(words[0]) is { } exe)
        {
            words[0] = exe;
        }

        return words;
    }

    public override IReadOnlyList<string>? InteractiveArgs(JsonObject record) => null;

    protected override string Instructions(LaunchSpec spec, string sid) => AgentInstructions(spec);

    /// <summary>
    /// The last entries of the conversation of <paramref name="sid"/> (the prompts and the answers), each one cut, the
    /// whole up to <see cref="HistoryChars"/>.
    /// </summary>
    public string History(string sid)
    {
        var entries = new List<string>();
        var total = 0;
        foreach (var line in HostedSessions.Lines(sid, Home).Where(l => l.Who is "user" or "assistant" && l.Talk is { Length: > 0 }).Reverse())
        {
            var talk = line.Talk!.Trim();
            var entryText = (line.Who == "user" ? "User: " : "You: ") + (talk.Length > HistoryEntry ? talk[..HistoryEntry] + " …" : talk);
            if (total + entryText.Length > HistoryChars)
            {
                break;
            }

            entries.Add(entryText);
            total += entryText.Length + 2;
        }

        entries.Reverse();
        return string.Join("\n\n", entries);
    }

    private string? Exe(string command) => FirstWord(command) is { Length: > 0 } word ? Seams.Which(word) : null;

    private static string FirstWord(string command) => CliToolConfig.Words(command).FirstOrDefault() ?? string.Empty;
}
