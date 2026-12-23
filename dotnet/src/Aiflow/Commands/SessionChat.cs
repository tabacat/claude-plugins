using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools.Sessions;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// The input of <c>aiflow session-events &lt;sid&gt; --chat</c>: the event log goes on printing, and every line typed is a
/// message to the session. While the session waits for an answer its options are numbered: a number or the name of an
/// option answers it, other text is a custom answer (a permission is declined with that text). Several questions are
/// asked one after another and sent together. <see cref="StopCommand"/> ends the running turn. The end of the input (or
/// Ctrl+C) leaves the session running.
/// </summary>
internal sealed class SessionChat(string sid, HolderCli cli, string? home, TextWriter stdout)
{
    /// <summary>The line that interrupts the turn.</summary>
    public const string StopCommand = "/stop";

    private JsonObject? _ask;
    private bool _shown;
    private List<(string Text, List<string> Options, List<string> Descriptions, bool Multiple)> _questions = [];
    private readonly List<string> _answers = [];

    /// <summary>The lines typed so far; completed at the end of the input.</summary>
    public BlockingCollection<string> Input { get; } = [];

    /// <summary>Reads <paramref name="reader"/> on its own thread: a read of a console cannot be cancelled.</summary>
    public void Listen(TextReader reader) => new Thread(() =>
    {
        try
        {
            while (reader.ReadLine() is { } line)
            {
                Input.Add(line);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // the console is gone: the same as the end of the input
        }
        finally
        {
            Input.CompleteAdding();
        }
    })
    { IsBackground = true, Name = "aiflow-chat-input" }.Start();

    /// <summary>
    /// Takes an event before it is printed; true: the chat shows it itself (an open ask, with numbered options).
    /// </summary>
    public bool Take(JsonObject e, Action<JsonObject> print)
    {
        switch (JsonRead.AsString(e["kind"]))
        {
            case "ask":
                Open(e);
                return true;
            case "answer" or "turn_end" or "turn_start" when _ask is { } ask:
                if (!_shown)
                {
                    print(ask); // answered already: a line of the history
                }

                _ask = null;
                return false;
            default:
                return false;
        }
    }

    /// <summary>Shows the ask that still waits, once.</summary>
    public void ShowAsk()
    {
        if (_ask is null || _shown)
        {
            return;
        }

        _shown = true;
        ShowQuestion();
    }

    /// <summary>A line of the user.</summary>
    public void Say(string line)
    {
        var text = line.Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (text == StopCommand)
        {
            Told(cli.Interrupt(sid).Error);
            return;
        }

        // the log may still show an ask that nobody waits for any more (the holder died): then the text is a message
        if (_ask is not null && JsonRead.AsString(HostedSessions.Read(sid, home)?["status"]) == HostedSessions.Waiting)
        {
            Answer(text);
            return;
        }

        var (sent, error) = cli.Send(sid, text, "panel");
        Told(sent is null ? error : null);
    }

    private void Open(JsonObject e)
    {
        _ask = e;
        _shown = false;
        _answers.Clear();
        _questions = [.. (e["questions"] as JsonArray ?? []).OfType<JsonObject>().Select(q =>
            (JsonRead.AsString(q["text"]) is { Length: > 0 } text ? text : JsonRead.AsString(q["header"]) ?? string.Empty, Options(q),
                (q["descriptions"] as JsonArray ?? []).Select(x => JsonRead.Str(x)).ToList(), JsonRead.Truthy(q["multiple"])))];
        if (_questions.Count == 0)
        {
            _questions = [(JsonRead.AsString(e["text"]) ?? string.Empty, Options(e), [], false)];
        }
    }

    private static List<string> Options(JsonObject o) =>
        [.. (o["options"] as JsonArray ?? []).Select(x => JsonRead.Str(x)).Where(x => x.Length > 0)];

    private void ShowQuestion()
    {
        var (text, options, descriptions, multiple) = _questions[_answers.Count];
        var number = _questions.Count > 1 ? $"({_answers.Count + 1}/{_questions.Count}) " : string.Empty;
        stdout.Write($"? {number}{text}\n");
        for (var i = 0; i < options.Count; i++)
        {
            stdout.Write($"  {i + 1}. {options[i]}\n");
            if (i < descriptions.Count && descriptions[i].Length > 0)
            {
                stdout.Write($"     {descriptions[i]}\n");
            }
        }

        if (multiple)
        {
            stdout.Write(L("  можно несколько номеров через запятую\n", "  several numbers may be given, separated by commas\n"));
        }

        stdout.Flush();
    }

    private void Answer(string text)
    {
        var askId = JsonRead.Str(_ask!["id"]);
        var (_, options, _, multiple) = _questions[_answers.Count];
        var picked = Picked(text, options, multiple);
        if (JsonRead.AsString(_ask["ask_kind"]) == "permission")
        {
            Answered(picked is null ? cli.Answer(sid, askId, "reject", text) : cli.Answer(sid, askId, picked[0], null));
            return;
        }

        if (_questions.Count == 1)
        {
            Answered(picked is null ? cli.Answer(sid, askId, new JsonArray(), text) : cli.Answer(sid, askId, Labels(picked), null));
            return;
        }

        _answers.Add(picked is null ? text : string.Join(", ", picked));
        if (_answers.Count < _questions.Count)
        {
            ShowQuestion();
            return;
        }

        // the holder gives one label to each question only when none of them takes several: else the answers go as text
        if (!Answered(_questions.Any(q => q.Multiple)
            ? cli.Answer(sid, askId, new JsonArray(), string.Join("\n", _questions.Zip(_answers, (q, a) => $"{q.Text}: {a}")))
            : cli.Answer(sid, askId, Labels(_answers), null)))
        {
            _answers.Clear(); // not taken: asked again from the first question
            ShowQuestion();
        }
    }

    // a taken answer closes the ask at once: the next line is a message, also before the log shows the answer
    private bool Answered((bool Ok, string? Error) result)
    {
        Told(result.Error);
        if (result.Ok)
        {
            _ask = null;
        }

        return result.Ok;
    }

    // the options that the text names, by number or by name; null: it names none
    private static List<string>? Picked(string text, List<string> options, bool multiple)
    {
        string? One(string word) =>
            int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= options.Count
                ? options[n - 1]
                : options.Find(o => o.Equals(word, StringComparison.OrdinalIgnoreCase));

        if (One(text) is { } only)
        {
            return [only];
        }

        if (!multiple)
        {
            return null;
        }

        var words = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(One).ToList();
        return words.Count > 0 && words.TrueForAll(w => w is not null) ? [.. words.OfType<string>().Distinct(StringComparer.Ordinal)] : null;
    }

    private static JsonArray Labels(IEnumerable<string> labels) => new([.. labels.Select(l => (JsonNode?)l)]);

    private void Told(string? error)
    {
        if (error is { Length: > 0 })
        {
            stdout.Write("! " + error + "\n");
            stdout.Flush();
        }
    }
}
