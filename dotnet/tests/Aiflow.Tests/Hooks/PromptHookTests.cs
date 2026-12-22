using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tests.Hooks;

/// <summary>
/// <c>aiflow hook prompt</c>: the user's messages of the coordinator chat reach the task that it queues
/// (<c>UserMessageGoesWhole</c> of <c>test_dispatcher.py</c>, the service blocks of <c>test_session.py</c>).
/// </summary>
public sealed class PromptHookTests : HookCase
{
    // so it was: the coordinator queued a task with its own wording, dropping most of the user's message
    private const string Message = "Сделай экспорт в CSV. Ещё: даты пиши по ISO, а разделитель — точка с запятой, "
        + "потому что Excel у бухгалтерии русский.";

    public PromptHookTests() => AiflowJson.Write(Path.Combine(Store.Runs, "orchestrator_chat.json"), new JsonObject { ["session_id"] = "coord" });

    [Fact]
    public void TheUsersMessageIsAttachedWhenTheCoordinatorRetoldIt()
    {
        Said("coord", Message);
        Enqueue([Item("csv", "Экспорт в CSV")]);
        Assert.Equal(Message, JsonRead.Str(Task("csv")["user_message"]));
        Assert.False(File.Exists(Prompts("coord"))); // it does not go to the next task
        Enqueue([Item("next", "другое")]);
        Assert.False(Task("next").ContainsKey("user_message"));
    }

    [Fact]
    public void AReplyToTheCoordinatorsQuestionGoesToo()
    {
        Said("coord", Message);
        Said("coord", "Для всех отчётов");
        Enqueue([Item("csv", Message)]);
        Assert.Equal(Message + "\n\nДля всех отчётов", JsonRead.Str(Task("csv")["user_message"]));
    }

    [Fact]
    public void NothingIsAttachedWhenTheTextAlreadyHasTheMessage()
    {
        Said("coord", Message);
        Enqueue([Item("csv", Message + "\n\nУточнение: все отчёты.")]);
        Assert.False(Task("csv").ContainsKey("user_message"));
    }

    [Fact]
    public void ASplitMessageGivesEachTaskOnlyItsPart()
    {
        Said("coord", Message);
        Enqueue([Item("a", "экспорт"), Item("b", "даты")], separate: true);
        Assert.False(Task("a").ContainsKey("user_message"));
        Assert.False(Task("b").ContainsKey("user_message"));
    }

    [Fact]
    public void OnlyTheCoordinatorChatAndIntakeAreRecorded()
    {
        Said("other", "просто вопрос в обычной сессии");
        Assert.False(File.Exists(Prompts("other")));
        Said("other", "/aiflow:intake " + Message);
        Enqueue([Item("csv", "Экспорт в CSV")], sid: "other");
        Assert.Equal(Message, JsonRead.Str(Task("csv")["user_message"]));
    }

    [Fact]
    public void TheSessionWithTheMonitorIsACoordinatorToo()
    {
        AiflowJson.Write(Path.Combine(Store.Runs, "orchestrator.json"), new JsonObject { ["session_id"] = "monitor" });
        Said("monitor", "первое");
        Said("x", "/intake второе");
        Assert.Equal(["первое"], Texts("monitor"));
        Assert.Equal(["второе"], Texts("x"));
    }

    [Fact]
    public void ServiceBlocksAreNotTheUsersWords()
    {
        Said("coord", "Подними опуса, правки UI\n\n<task-notification>\n<summary>Monitor event\n</task-notification>");
        Said("coord", "<system-reminder>\nтолько напоминание\n</system-reminder>");
        Assert.Equal(["Подними опуса, правки UI"], Texts("coord"));
    }

    [Fact]
    public void TheLastMessagesAreKept()
    {
        for (var i = 1; i <= 25; i++)
        {
            Said("coord", $"сообщение {i}");
        }

        var texts = Texts("coord");
        Assert.Equal(20, texts.Count);
        Assert.Equal(("сообщение 6", "сообщение 25"), (texts[0], texts[^1]));
        var at = JsonRead.Str(((JsonArray)((JsonObject)AiflowJson.Read(Prompts("coord"))!)["items"]!)[0]!["at"]);
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\+00:00$", at);
    }

    [Fact]
    public void NothingIsWrittenForABadSessionAnEmptyPromptOrAFolderWithoutAiflow()
    {
        Said("../coord", Message);
        Said("a\\b", Message);
        Said("coord", "   \n");
        Assert.False(Directory.Exists(Path.Combine(Store.Runs, "user_prompts")));
        Assert.Null(Hook("prompt", new JsonObject { ["session_id"] = "coord", ["prompt"] = Message, ["cwd"] = Tmp }));
        Assert.False(Directory.Exists(Path.Combine(Store.Runs, "user_prompts")));
    }

    private void Said(string sid, string prompt) => Assert.Null(Hook("prompt", new JsonObject
    {
        ["session_id"] = sid,
        ["prompt"] = prompt,
        ["cwd"] = Root,
        ["hook_event_name"] = "UserPromptSubmit",
    }));

    private void Enqueue(JsonNode[] items, string sid = "coord", bool separate = false)
    {
        Environment.SetEnvironmentVariable("CLAUDE_CODE_SESSION_ID", sid);
        var path = WriteTasks(new JsonArray(items));
        var (code, _, err) = separate ? Run("enqueue", "--separate", path) : Run("enqueue", path);
        Assert.True(code == 0, err);
    }

    private static JsonObject Item(string id, string text) => new() { ["id"] = id, ["text"] = text };

    private string Prompts(string sid) => Path.Combine(Store.Runs, "user_prompts", $"{sid}.json");

    private List<string> Texts(string sid) =>
        [.. ((JsonArray)((JsonObject)AiflowJson.Read(Prompts(sid))!)["items"]!).Select(x => JsonRead.Str(x!["text"]))];
}
