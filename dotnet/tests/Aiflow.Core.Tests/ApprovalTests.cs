using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>The record of an approved round and the approval fields of a task.</summary>
public sealed class ApprovalTests : IDisposable
{
    private readonly TempProject _p = new();

    private string RecordPath => _p.Store.ApprovedPath("a");

    public void Dispose() => _p.Dispose();

    // a task with fields that no approval owns
    private static JsonObject TaskWith(params (string Key, JsonNode? Value)[] fields)
    {
        var t = new JsonObject { ["id"] = "a", ["of_a_newer_version"] = new JsonObject { ["x"] = 1 } };
        foreach (var (key, value) in fields)
        {
            t[key] = value;
        }

        return t;
    }

    private static void AssertTask(JsonObject expected, JsonObject actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), actual.ToJsonString());

    private void WriteRecord(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RecordPath)!);
        File.WriteAllText(RecordPath, text);
    }

    [Fact]
    public void RecordIsReadBackAndHasItsFieldsInOrder()
    {
        var record = new ReviewApproval("pid", 2, "sha1", "2026-12-22T10:00:00+00:00", 3);
        record.Write(RecordPath);
        Assert.Equal(record, ReviewApproval.Read(RecordPath));
        var file = (JsonObject)AiflowJson.Read(RecordPath)!;
        Assert.Equal(["patch_id", "round", "head", "at", "amendments"], file.Select(f => f.Key));
    }

    [Fact]
    public void UnknownDiffAndCommitStayInTheFile()
    {
        new ReviewApproval(null, 1, null, "t", 0).Write(RecordPath);
        var file = (JsonObject)AiflowJson.Read(RecordPath)!;
        Assert.Equal(string.Empty, JsonRead.AsString(file["patch_id"]));
        Assert.True(file.ContainsKey("head"));
        Assert.Null(file["head"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{\"head\": ")]
    [InlineData("[1]")]
    [InlineData("null")]
    public void MissingOrBrokenFileIsNoRecord(string? text)
    {
        if (text is not null)
        {
            WriteRecord(text);
        }

        Assert.Null(ReviewApproval.Read(RecordPath));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"head\": null, \"patch_id\": \"\"}")]
    [InlineData("{\"head\": \"\", \"patch_id\": null}")]
    public void RecordWithoutAHeadIsForNoCommitAndNoDiff(string text)
    {
        WriteRecord(text);
        var record = ReviewApproval.Read(RecordPath)!;
        Assert.False(record.IsFor(null));
        Assert.False(record.IsFor(""));
        Assert.False(record.IsFor("sha1"));
        Assert.False(record.Covers(null, 0));
        Assert.False(record.Covers("", 0));
        Assert.False(record.Covers("pid", 0));
    }

    [Theory]
    [InlineData("sha1", "pid", 2, true, true)]
    [InlineData("sha2", "pid", 3, false, false)] // an amendment came after the approval
    [InlineData("sha1", "other", 0, true, false)]
    public void RecordIsForItsCommitAndCoversItsDiffAndAmendments(string head, string pid, long amendment, bool isFor, bool covers)
    {
        var record = new ReviewApproval("pid", 1, "sha1", null, 2);
        Assert.Equal(isFor, record.IsFor(head));
        Assert.Equal(covers, record.Covers(pid, amendment));
    }

    [Fact]
    public void DeletedRecordIsGoneAndNoRecordIsNoError()
    {
        ReviewApproval.Delete(RecordPath);
        WriteRecord("{}");
        ReviewApproval.Delete(RecordPath);
        Assert.False(File.Exists(RecordPath));
    }

    [Theory]
    [InlineData("then", "then")]
    [InlineData(null, "now")]
    [InlineData("", "now")]
    public void GrantedReviewHasTheCommitAndTheTimeOfTheRecord(string? recorded, string at)
    {
        var t = TaskWith();
        var approval = TaskApproval.Of(t);
        Assert.False(approval.Reviewed);
        approval.GrantReview(new ReviewApproval("pid", 1, "sha1", recorded, 0), "now");
        AssertTask(TaskWith(("approved_sha", "sha1"), ("approved_at", at)), t);
        Assert.Equal((true, "sha1", at), (approval.Reviewed, approval.Commit, approval.ReviewedAt));
        Assert.True(approval.IsFor("sha1"));
        Assert.False(approval.IsFor("sha2"));
        Assert.False(approval.IsFor(null));
    }

    [Fact]
    public void TaskWithoutAnApprovalIsNotForAnEmptyCommit() => Assert.False(TaskApproval.Of(TaskWith()).IsFor(""));

    [Fact]
    public void AwaitedMergeIsMarkedAndUnmarked()
    {
        var t = TaskWith(("approved_sha", "sha1"));
        var approval = TaskApproval.Of(t);
        approval.AwaitMerge();
        AssertTask(TaskWith(("approved_sha", "sha1"), ("awaiting_merge", true)), t);
        Assert.True(approval.AwaitsMerge);
        approval.StopAwaitingMerge();
        AssertTask(TaskWith(("approved_sha", "sha1")), t);
        Assert.False(approval.AwaitsMerge);
    }

    [Fact]
    public void ForgottenReviewKeepsThePlanApproval()
    {
        var t = TaskWith(("plan_approved", true), ("approved_sha", "sha1"), ("approved_at", "t"), ("awaiting_merge", true));
        TaskApproval.Of(t).ForgetReview();
        AssertTask(TaskWith(("plan_approved", true)), t);
    }

    [Fact]
    public void GrantedPlanKeepsItsHoldUntilItEnds()
    {
        var t = TaskWith();
        var approval = TaskApproval.Of(t);
        approval.HoldPlan("now");
        AssertTask(TaskWith(("approve_hold", "now")), t);
        Assert.Equal("now", approval.PlanHeldSince);
        approval.GrantPlan();
        AssertTask(TaskWith(("approve_hold", "now"), ("plan_approved", true)), t);
        approval.EndPlanHold();
        AssertTask(TaskWith(("plan_approved", true)), t);
        Assert.Null(approval.PlanHeldSince);
        Assert.True(approval.Plan);
    }

    [Fact]
    public void PlanTakenBackIsWrittenAsFalse()
    {
        var t = TaskWith(("approved_sha", "sha1"), ("plan_approved", true), ("approve_hold", "now"));
        var approval = TaskApproval.Of(t);
        approval.TakeBackPlan();
        AssertTask(TaskWith(("approved_sha", "sha1"), ("plan_approved", false)), t);
        Assert.False(approval.Plan);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void EmptyFieldsAreNoApproval(bool? value)
    {
        var approval = TaskApproval.Of(TaskWith(("plan_approved", value), ("awaiting_merge", value), ("approved_sha", null),
            ("approve_hold", null)));
        Assert.Equal((false, false, false), (approval.Plan, approval.AwaitsMerge, approval.Reviewed));
        Assert.Null(approval.PlanHeldSince);
    }
}
