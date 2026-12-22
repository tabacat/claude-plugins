using System.Text.Json.Nodes;
using Aiflow.Queue.Review;

namespace Aiflow.Queue.Tests.Review;

/// <summary>What counts as unanswered input of people: <see cref="ReviewTexts.HumanInput"/>.</summary>
public sealed class HumanInputTests
{
    private readonly List<JsonObject> _comments = [];
    private readonly List<JsonObject> _threads = [];
    private readonly List<JsonObject> _reviews = [];
    private readonly Dictionary<long, (string Thread, bool Resolved)> _states = [];

    private PrInput Input => new(_comments, _threads, _reviews, () => _states);

    private static string At(int minute) => $"2026-12-13T10:{minute:00}:00Z";

    private List<JsonObject> Open(string? floor = null, JsonObject? task = null, InputSeen? seen = null) =>
        ReviewTexts.HumanInput(Input, floor, task, "review-bot", seen);

    private List<string> OpenTexts() => [.. Open().Select(i => JsonRead.Str(i["text"]))];

    private void Comment(int minute, string body, string login = "boss", string? association = "OWNER") => _comments.Add(new JsonObject
    {
        ["author"] = new JsonObject { ["login"] = login },
        ["authorAssociation"] = association,
        ["body"] = body,
        ["createdAt"] = At(minute),
    });

    private void Thread(long id, long? root, int minute, string body, string login = "boss", string? association = "OWNER", long? review = null) =>
        _threads.Add(new JsonObject
        {
            ["id"] = id,
            ["in_reply_to_id"] = root,
            ["pull_request_review_id"] = review,
            ["path"] = "src/a.py",
            ["line"] = 3,
            ["body"] = body,
            ["created_at"] = At(minute),
            ["user"] = login,
            ["author_association"] = association,
        });

    private void Review(int minute, string state, string body = "", string login = "boss", string? association = "OWNER", long id = 0) =>
        _reviews.Add(new JsonObject
        {
            ["id"] = id,
            ["state"] = state,
            ["body"] = body,
            ["submitted_at"] = At(minute),
            ["user"] = login,
            ["author_association"] = association,
        });

    [Fact]
    public void PublishedAiReviewIsNotAnAnswerToAComment()
    {
        Comment(1, "rename it");
        Review(2, "COMMENTED", ReviewTexts.ReviewMarker + "\nround 1", "review-bot", null);
        Assert.Equal(["rename it"], OpenTexts());
        Comment(3, ReviewTexts.ReplyMarker + "\nfixed", "worker");
        Assert.Empty(Open());
        Comment(4, "and this");
        Assert.Equal(["and this"], OpenTexts());
        Assert.Empty(Open(floor: At(4)));
    }

    [Fact]
    public void CommentOfTheSameSecondAsTheReplyKeepsTheOrder()
    {
        Comment(1, ReviewTexts.ReplyMarker + "\nfixed", "worker");
        Comment(1, "not yet");
        Assert.Equal(["not yet"], OpenTexts());
    }

    [Theory]
    [InlineData("COMMENTED", true)]
    [InlineData("CHANGES_REQUESTED", true)]
    [InlineData("APPROVED", false)]
    [InlineData("DISMISSED", false)]
    [InlineData("PENDING", false)]
    public void ReviewTextCountsByItsState(string state, bool counts)
    {
        Review(1, state, "look at the names");
        Assert.Equal(counts ? ["look at the names"] : [], OpenTexts());
        Comment(2, ReviewTexts.ReplyMarker + "\nfixed", "worker");
        Assert.Empty(Open());
    }

    [Fact]
    public void StatesOfTheThreadsAreAskedOnceAndOnlyForAnOpenThread()
    {
        var asked = 0;
        List<JsonObject> Ask() => ReviewTexts.HumanInput(new(_comments, _threads, _reviews, () =>
        {
            asked++;
            return _states;
        }), null, null, "review-bot");

        Thread(5, null, 1, "why so?");
        Thread(6, 5, 2, ReviewTexts.ReplyMarker + "\nbecause", "worker");
        Assert.Empty(Ask());
        Assert.Equal(0, asked);
        Thread(7, null, 3, "and this?");
        Thread(8, null, 4, "and that?");
        Assert.Equal(2, Ask().Count);
        Assert.Equal(1, asked);
    }

    [Fact]
    public void ThreadIsOpenUntilAReplyInItOrUntilItIsResolved()
    {
        Thread(5, null, 1, "why so?");
        _states[5] = ("T5", false);
        Comment(2, ReviewTexts.ReplyMarker + "\nanswered here", "worker"); // a PR comment does not answer a thread
        var item = Assert.Single(Open());
        Assert.Equal(("boss", "why so?", 5L, "src/a.py", 3L),
            (JsonRead.Str(item["author"]), JsonRead.Str(item["text"]), JsonRead.Int(item["comment_id"]), JsonRead.Str(item["file"]), JsonRead.Int(item["line"])));
        Thread(6, 5, 3, ReviewTexts.ReplyMarker + "\nbecause", "worker");
        Assert.Empty(Open());
        Thread(7, 5, 4, "still no");
        Assert.Equal(["still no"], OpenTexts());
        _states[5] = ("T5", true);
        Assert.Empty(Open());
        _states.Clear(); // a thread without a known state is open
        Assert.Single(Open());
    }

    [Fact]
    public void ReplyOfAPersonBelowAFindingHasTheFirstCommentOfTheThread()
    {
        Thread(5, null, 1, "**blocking**: bug", "review-bot", null);
        Assert.Empty(Open()); // the finding itself is not input
        Thread(6, 5, 2, "it is on purpose");
        Thread(7, 5, 3, ReviewTexts.ReviewMarker + "\nNot accepted: no", "review-bot", null); // neither input nor an answer
        var item = Assert.Single(Open());
        Assert.Equal(("it is on purpose", 5L), (JsonRead.Str(item["text"]), JsonRead.Int(item["comment_id"])));
    }

    [Fact]
    public void CommentOfAReviewCountsFromTheTimeItWasSubmitted()
    {
        Thread(5, null, 1, "why so?");
        Thread(6, 5, 2, "and here", review: 90); // written before the answer, submitted after it
        Thread(7, 5, 3, ReviewTexts.ReplyMarker + "\nbecause", "worker");
        Review(4, "COMMENTED", id: 90);
        Assert.Equal(["and here"], OpenTexts());
    }

    [Fact]
    public void ServiceBotsAndOutsideAccountsAreNotInput()
    {
        foreach (var (login, association) in new[] { ("lint[bot]", "OWNER"), ("github-actions", "MEMBER"), ("outsider", "NONE"), ("past", "CONTRIBUTOR") })
        {
            Comment(1, "text", login, association);
            Review(1, "CHANGES_REQUESTED", "text", login, association);
            Thread(5, null, 1, "text", login, association);
        }

        Assert.Empty(Open());
        Assert.Empty(ReviewTexts.ChangesRequestedBy(_reviews, "review-bot"));
        // an outside account does not answer for the worker either
        Thread(8, null, 1, "why so?");
        Thread(9, 8, 2, ReviewTexts.ReplyMarker + "\nfixed", "outsider", "NONE");
        Assert.Equal(["why so?"], OpenTexts());
    }

    [Fact]
    public void ThreadResolvedByTheRoundIsOpenOnlyForWhatItHasNotRead()
    {
        Thread(5, null, 1, "**blocking**: bug", "review-bot", null);
        Thread(6, 5, 2, "read");
        Thread(7, 5, 3, "not read");
        _states[5] = ("T5", true);
        var read = new HashSet<long> { 5, 6 };
        Assert.Equal("not read", JsonRead.Str(Assert.Single(Open(seen: new InputSeen(0, new HashSet<long> { 5 }, read)))["text"]));
        Assert.Empty(Open(seen: new InputSeen(0, new HashSet<long>(), read))); // a person resolved it
        Assert.Equal([5L], ReviewTexts.ThreadsWithNewInput(Input, read, "review-bot"));
    }

    [Fact]
    public void AmendmentAboveTheApprovalIsListedOnce()
    {
        var task = (JsonObject)AiflowJson.Parse("""
            {"amendments": [
              {"n": 1, "text": "covered", "at": "2026-12-13T09:00:00Z"},
              {"n": 2, "text": "from a comment", "at": "2026-12-13T10:02:00Z"},
              {"n": 3, "text": "moved", "at": "2026-12-13T10:03:00Z", "moved_to": "b"},
              {"n": 4, "text": "with a copy", "at": "2026-12-13T10:04:00Z"},
              {"n": 5, "text": "without a copy", "at": "2026-12-13T10:05:00Z"}]}
            """)!;
        Comment(2, "from a comment");
        Comment(3, $"{ReviewTexts.HumanMarker}\n{Amendments.Marker(3)}\nmoved");
        Comment(4, $"{ReviewTexts.HumanMarker}\n{Amendments.Marker(4)}\nwith a copy");
        var seen = new InputSeen(1, new HashSet<long>(), new HashSet<long>());
        Assert.Equal(["from a comment", "with a copy", "without a copy"],
            Open(task: task, seen: seen).Select(i => JsonRead.Str(i["text"]).Split('\n')[^1]));
        Assert.Equal(2, Open(task: task).Count); // without an approval the amendments are not checked
        Assert.Equal(5, ReviewTexts.LastAmendment(task));
    }

    [Fact]
    public void ChangesRequestedAreInForceUntilTheSamePersonApprovesOrTheReviewIsDismissed()
    {
        List<string> By() => ReviewTexts.ChangesRequestedBy(_reviews, "review-bot");
        Review(1, "CHANGES_REQUESTED", ReviewTexts.ReviewMarker + "\nround 1", "review-bot", null);
        Assert.Empty(By()); // a round of the AI review
        Review(2, "CHANGES_REQUESTED", "no");
        Review(3, "COMMENTED", "a note");
        Review(4, "APPROVED", login: "mate");
        Assert.Equal(["boss"], By());
        Review(5, "APPROVED");
        Assert.Empty(By());
        Review(6, "CHANGES_REQUESTED");
        Assert.Equal(["boss"], By());
        _reviews[^1]["state"] = "DISMISSED";
        Assert.Empty(By());
    }
}
