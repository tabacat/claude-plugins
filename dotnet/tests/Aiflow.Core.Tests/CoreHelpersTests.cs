using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>
/// Small helpers: plan questions and approval, amendments, protected paths, reason codes, comments, limits, the rerun
/// of the after-merge scripts, close matches and the note about an unknown model.
/// Texts that depend on the language are checked in <see cref="RussianTextTests"/>.
/// </summary>
public sealed class CoreHelpersTests : IDisposable
{
    internal const string Plan = "<!-- ai-plan v1 -->\n## Цель и границы\nплан";

    internal const string Asks = Plan + "\n\n## Open questions\n"
        + "- Фон берётся из баннера или из обложки? Варианты: баннер, обложка, оба. Рекомендую обложку.\n"
        + "- [ ] Настройка включена по умолчанию?\n  Рекомендую: да.\n"
        + "- [x] Закрытый вопрос: решено в «Edge cases».\n\n## Acceptance criteria\n- [ ] готово\n";

    private readonly TempProject _p = new();

    public void Dispose() => _p.Dispose();

    [Fact]
    public void QuestionsAreReadFromThePlan()
    {
        Assert.Equal(
            ["Фон берётся из баннера или из обложки? Варианты: баннер, обложка, оба. Рекомендую обложку.",
                "Настройка включена по умолчанию? Рекомендую: да."],
            PlanApproval.PlanQuestions(Asks));
        Assert.Empty(PlanApproval.PlanQuestions(Plan));
        Assert.Empty(PlanApproval.PlanQuestions(null));
        Assert.Empty(PlanApproval.PlanQuestions("## Open questions\n\nNone.\n\n## Files\n- a.py"));
        Assert.Empty(PlanApproval.PlanQuestions("## Open questions\n- none\n"));
        Assert.Empty(PlanApproval.PlanQuestions("## Open questions\n## Files\n- a.py\n"));
        Assert.Equal(["Один?", "Два?"], PlanApproval.PlanQuestions("### open questions for the user\n1. Один?\n2) Два?\n"));
    }

    [Fact]
    public void ApprovalAddsTheLabelOnlyWithoutQuestions()
    {
        AddTask("a", pr: 3);
        var gh = new FakeGh(Asks);
        Assert.Throws<AiflowError>(() => PlanApproval.ApprovePlan(_p.Store, "a", gh));
        Assert.Empty(gh.Labels);

        gh = new FakeGh(Plan);
        Assert.Equal(3, PlanApproval.ApprovePlan(_p.Store, "a", gh, checkOnly: true));
        Assert.Empty(gh.Labels);
        Assert.Equal(3, PlanApproval.ApprovePlan(_p.Store, "a", gh));
        Assert.Equal([(3, "plan-approved")], gh.Labels);
    }

    [Fact]
    public void ApprovalWithoutAPrOrWithAnAmendmentNotInThePlanIsRefused()
    {
        AddTask("nopr", pr: null);
        Assert.Throws<AiflowError>(() => PlanApproval.ApprovePlan(_p.Store, "nopr", new FakeGh(Plan)));
        Assert.Throws<AiflowError>(() => PlanApproval.ApprovePlan(_p.Store, "missing", new FakeGh(Plan)));

        var t = AddTask("a", pr: 3);
        t["amendments"] = new JsonArray(Amendment(1, "x"));
        _p.Store.SaveTask(t);
        var gh = new FakeGh(Plan);
        Assert.Throws<AiflowError>(() => PlanApproval.ApprovePlan(_p.Store, "a", gh));
        Assert.Empty(gh.Labels);
    }

    [Fact]
    public void ApprovalFailsLoudlyWhenTheLabelCannotBeSet()
    {
        AddTask("a", pr: 1);
        var gh = new FakeGh("## Goal\nx\n") { FailLabel = true };
        Assert.Throws<AiflowError>(() => PlanApproval.ApprovePlan(_p.Store, "a", gh));
    }

    [Fact]
    public void MovedAmendmentIsNotUnplanned()
    {
        var t = new JsonObject { ["id"] = "panel-x", ["amendments"] = new JsonArray(Amendment(1, "moved one", "panel-y")) };
        Assert.Empty(Amendments.Unplanned(t));
        Assert.Single(Amendments.Moved(t));
        Assert.Empty(Amendments.Active(t));
    }

    [Fact]
    public void AmendmentIsUnplannedUntilThePlanerReportsAfterIt()
    {
        var a = Amendment(1, "x");
        var t = new JsonObject { ["id"] = "a", ["amendments"] = new JsonArray(a) };
        Assert.Single(Amendments.Unplanned(t));
        a["delivered_at"] = "2026-12-13T09:00:00+00:00";
        t["plan_at"] = "2026-12-13T08:30:00+00:00";
        Assert.Single(Amendments.Unplanned(t));
        t["plan_at"] = "2026-12-13T09:30:00+00:00";
        Assert.Empty(Amendments.Unplanned(t));
    }

    [Fact]
    public void AmendMarkerNumberInBothFormats()
    {
        Assert.Equal("<!-- aiflow:amend n=4 -->", Amendments.Marker(4));
        Assert.Equal(4, Amendments.MarkerNumber("x\n<!-- aiflow:amend n=4 -->\n**Дополнение к задаче №9**"));
        Assert.Equal(2, Amendments.MarkerNumber("<!-- aiflow:amend -->\n**Дополнение к задаче №2**\nтекст"));
        Assert.Equal(3, Amendments.MarkerNumber("<!-- aiflow:amend -->\n**Addition to the task, #3**\ntext"));
        Assert.Null(Amendments.MarkerNumber("<!-- aiflow:amend -->\nбез заголовка"));
        Assert.Null(Amendments.MarkerNumber("**Дополнение к задаче №2**"));
        Assert.Null(Amendments.MarkerNumber(null));
    }

    [Fact]
    public void ShortReasonIsTheFirstLineCut()
    {
        Assert.Equal("первая строка", HumanCodes.ShortReason("\n\n  первая строка \nвторая"));
        Assert.Equal(220, HumanCodes.ShortReason(new string('я', 500)).Length);
        Assert.EndsWith("…", HumanCodes.ShortReason(new string('я', 500)), StringComparison.Ordinal);
        Assert.Equal("", HumanCodes.ShortReason(null));
    }

    [Fact]
    public void BareNumberIsNotALimit()
    {
        Assert.DoesNotMatch(Comments.LimitRegex(), "порт 4290, код 429 в таблице");
        Assert.Matches(Comments.LimitRegex(), "API Error: 429 too many");
        Assert.Matches(Comments.LimitRegex(), "usage limit reached");
        Assert.Matches(Comments.LimitRegex(), "Rate-Limit");
    }

    [Fact]
    public void PathsAreReadFromTheRequestText()
    {
        Assert.Equal(["src/Data/Migrations/*"], ProtectedPaths.RequestedPaths("protected path src/Data/Migrations/*: new column"));
        Assert.Equal(["frontend/eslint.config.js", "src/a/b.cs"],
            ProtectedPaths.RequestedPaths("protected paths frontend/eslint.config.js, src/a/b.cs: why"));
        Assert.Equal([".claude/skills/x/SKILL.md"],
            ProtectedPaths.RequestedPaths("нужен защищённый путь `.claude/skills/x/SKILL.md` — для навыка"));
        Assert.Empty(ProtectedPaths.RequestedPaths("protected path docs/x/: folder"));
        Assert.Empty(ProtectedPaths.RequestedPaths("Изменение защищённого пути без явного разрешения"));
        Assert.Equal(["a/b.py"], ProtectedPaths.RequestedPaths("see './a/b.py' and \"./a/b.py\""));
    }

    [Fact]
    public void ReviewFindingOnAProtectedFileAsksForThePath()
    {
        var t = new JsonObject { ["id"] = "a", ["state"] = "in_review", ["allowed_protected_paths"] = new JsonArray() };
        var review = new JsonObject
        {
            ["comments"] = new JsonArray(
                new JsonObject { ["file"] = ".claude/skills/x/SKILL.md" },
                new JsonObject { ["file"] = "src/a.py" }),
        };
        var cfg = new JsonObject { ["protected_paths"] = new JsonArray(".claude/**") };
        Assert.Equal([".claude/skills/x/SKILL.md"], ProtectedPaths.WantedPaths(t, review, cfg));
        t["path_request"] = new JsonArray("docs/a.md", ".claude/skills/x/SKILL.md");
        Assert.Equal([".claude/skills/x/SKILL.md", "docs/a.md"], ProtectedPaths.WantedPaths(t, review, cfg));
        t.Remove("path_request");
        t["allowed_protected_paths"] = new JsonArray(".claude/skills/**");
        Assert.Empty(ProtectedPaths.WantedPaths(t, review, cfg));
        t["allowed_protected_paths"] = new JsonArray();
        t["state"] = "merged";
        Assert.Empty(ProtectedPaths.WantedPaths(t, review, cfg));
    }

    [Fact]
    public void AllowedPathsAreRecorded()
    {
        var t = AddTask("a", pr: 1);
        t["state"] = "needs_human";
        t["allowed_protected_paths"] = new JsonArray(".github/**");
        t["path_request"] = new JsonArray("src/a.cs");
        t["path_asked"] = true;
        Assert.True(ProtectedPaths.ApplyAllowedPaths(_p.Store, t, ["src/a.cs", ".github/**"]));
        var saved = _p.Store.Task("a")!;
        Assert.Equal([".github/**", "src/a.cs"], saved["allowed_protected_paths"]!.AsArray().Select(x => (string)x!));
        Assert.False(saved.ContainsKey("path_request"));
        Assert.False(saved.ContainsKey("path_asked"));
        Assert.Equal("человек разрешил защищённые пути: .github/**, src/a.cs", (string)saved["retry_note"]!);
        var last = saved["history"]!.AsArray()[^1]!;
        Assert.Equal(("needs_human", "needs_human"), ((string)last["from"]!, (string)last["to"]!));
        Assert.EndsWith("src/a.cs, .github/**", (string)last["note"]!, StringComparison.Ordinal);
        Assert.Equal("config", (string)_p.Store.Events()[^1]!["kind"]!);

        var b = AddTask("b", pr: 2);
        b["state"] = "in_review";
        Assert.False(ProtectedPaths.ApplyAllowedPaths(_p.Store, b, ["x/y"]));
        Assert.False(_p.Store.Task("b")!.ContainsKey("retry_note"));
    }

    [Fact]
    public void PermissionOfAiflowDoesNotOpenAFileThatOnlyAPersonAllows()
    {
        var cfg = new JsonObject { ["goal_keep_paths"] = new JsonArray("**/.env") };
        var t = new JsonObject { ["goal_allowed_paths"] = new JsonArray("config/**") };
        Assert.True(ProtectedPaths.Allows(t, cfg, "config/app.json"));
        Assert.False(ProtectedPaths.Allows(t, cfg, "config/.env"));
        Assert.False(ProtectedPaths.Allows(t, cfg, "src/a.cs"));
        t["allowed_protected_paths"] = new JsonArray("config/.env"); // a person allowed it
        Assert.True(ProtectedPaths.Allows(t, cfg, "config/.env"));
        Assert.False(ProtectedPaths.Allows(null, cfg, "config/app.json"));
    }

    [Theory]
    [InlineData("План готов.\nprotected path 'package.json': нужна зависимость\n", "package.json")]
    [InlineData("protected path 'tsconfig*.json': strict", "tsconfig*.json")]
    [InlineData("protected path 'Dockerfile': the base image", "Dockerfile")]
    [InlineData("protected path pyproject.toml: a dependency", "pyproject.toml")]
    [InlineData("protected paths `package.json`, './package-lock.json' and '.github/**' — a dependency", "package.json package-lock.json .github/**")]
    [InlineData("Можно менять защищённый путь `package.json`?", "package.json")]
    [InlineData("The protected path is not needed. Next: tests", "")]
    [InlineData("The protected paths `list` of the project", "")]
    [InlineData("protected path e.g. a config", "")]
    [InlineData("protected path 'docs/': all of it", "")]
    [InlineData(null, "")]
    public void PathsNamedInTheFormOfThePromptsAreRead(string? text, string paths) =>
        Assert.Equal(paths.Split(' ', StringSplitOptions.RemoveEmptyEntries), ProtectedPaths.NamedPaths(text));

    [Fact]
    public void PathsOfAPermissionAreCleaned() =>
        Assert.Equal(["docs/a.md", ".github/**"], ProtectedPaths.CleanPaths(["`./docs/a.md`", " .github\\** ", ""]));

    [Theory]
    [InlineData("../other/a.cs")]
    [InlineData("/etc/hosts")]
    [InlineData("C:/x/a.cs")]
    [InlineData("**")]
    [InlineData("**/*")]
    [InlineData("")]
    public void PathOutsideTheLimitsIsRefused(string path) =>
        Assert.Throws<AiflowError>(() => ProtectedPaths.CleanPaths([path]));

    [Fact]
    public void OnePermissionGivesTwentyPathsAtMost()
    {
        var paths = Enumerable.Range(0, ProtectedPaths.MaxPaths + 1).Select(i => $"docs/{i}.md").ToList();
        Assert.Equal(ProtectedPaths.MaxPaths, ProtectedPaths.CleanPaths(paths.Take(ProtectedPaths.MaxPaths)).Count);
        Assert.Throws<AiflowError>(() => ProtectedPaths.CleanPaths(paths));
    }

    [Fact]
    public void GoalPathsAreRecordedApartFromThoseOfAPerson()
    {
        var cfg = new JsonObject { ["goal_keep_paths"] = new JsonArray("**/.env") };
        var t = AddTask("a", pr: 1);
        t["state"] = "needs_human";
        t["path_request"] = new JsonArray("docs/a.md", "config/.env");
        t["path_asked"] = true;
        var grant = ProtectedPaths.ApplyGoalPaths(_p.Store, t, ["docs/a.md", "config/.env", "../b"], cfg);
        Assert.Equal(["docs/a.md"], grant.Added);
        Assert.Equal(["config/.env", "../b"], grant.Refused);
        var saved = _p.Store.Task("a")!;
        Assert.Equal(["docs/a.md"], saved["goal_allowed_paths"]!.AsArray().Select(x => (string)x!));
        Assert.False(JsonRead.Truthy(saved["allowed_protected_paths"]));
        Assert.Equal(["config/.env"], saved["path_request"]!.AsArray().Select(x => (string)x!)); // it waits for a person
        Assert.Equal("config", (string)_p.Store.Events()[^1]!["kind"]!);

        Assert.Empty(ProtectedPaths.ApplyGoalPaths(_p.Store, saved, ["docs/a.md"], cfg).Added); // it has the path already
    }

    [Fact]
    public void DecisionsOfAGoalSessionAreRead()
    {
        var list = GoalActions.Parse("""
            [{"task": "a", "action": "retry", "note": " use SQLite "},
             {"task": "b", "action": "allow_paths", "paths": ["./docs/a.md"]},
             {"task": "c", "action": "leave"}]
            """);
        Assert.Equal([("a", "retry", "use SQLite"), ("b", "allow_paths", ""), ("c", "leave", "")],
            list.Select(x => (x.Task, x.Action, x.Note)));
        Assert.Equal(["docs/a.md"], list[1].Paths);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"task": "a", "action": "retry"}""")]
    [InlineData("""[{"action": "retry"}]""")]
    [InlineData("""[{"task": "a", "action": "merge"}]""")]
    [InlineData("""[{"task": "a", "action": "retry", "note": 1}]""")]
    [InlineData("""[{"task": "a", "action": "allow_paths"}]""")]
    [InlineData("""[{"task": "a", "action": "allow_paths", "paths": []}]""")]
    [InlineData("""[{"task": "a", "action": "allow_paths", "paths": ["**"]}]""")]
    [InlineData("""[{"task": "a", "action": "retry"}, {"task": "a", "action": "leave"}]""")]
    public void WrongDecisionsAreRefused(string text) => Assert.Throws<AiflowError>(() => GoalActions.Parse(text));

    [Fact]
    public void EveryAdviceHasAStatisticsLabel()
    {
        Assert.Subset(HumanCodes.Codes.Keys.ToHashSet(), HumanCodes.WhatToDo.Keys.ToHashSet());
        Assert.Subset(HumanCodes.Codes.Keys.ToHashSet(), HumanCodes.CodeWords.Select(c => c.Code).ToHashSet());
        Assert.Subset(HumanCodes.WhatToDo.Keys.ToHashSet(), HumanCodes.ReviewActions.Values.ToHashSet());
    }

    [Fact]
    public void HumanCommentIsNotMarkedAndNotOfABot()
    {
        Assert.True(Comments.IsHumanComment(Comment("поправь", "alice")));
        Assert.True(Comments.IsHumanComment(new JsonObject { ["body"] = "x" }));
        Assert.False(Comments.IsHumanComment(Comment("  ", "alice")));
        Assert.False(Comments.IsHumanComment(Comment("<!-- ai-review-reply -->\nfixed", "alice")));
        Assert.False(Comments.IsHumanComment(Comment(Comments.HumanMarker + " x", "alice")));
        Assert.False(Comments.IsHumanComment(Comment("x", "renovate[bot]")));
        Assert.False(Comments.IsHumanComment(Comment("x", "Codecov")));
    }

    [Fact]
    public void AfterMergeRerunReasonsAndKeptScripts()
    {
        string[] cmds = ["a", "b", "c", "d"];
        var am = new JsonObject
        {
            ["status"] = "fail",
            ["scripts"] = new JsonArray(
                Script("a", "ok"), Script("b", "fail"), Script("c", "ok"), Script("other", "ok")),
        };
        var t = new JsonObject { ["state"] = "merged", ["after_merge"] = am };
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero));

        Assert.Equal("state", AfterMerge.AfterMergeRerun(new JsonObject { ["state"] = "done", ["after_merge"] = am.DeepClone() }, cmds, 0).Reason);
        Assert.Equal("state", AfterMerge.AfterMergeRerun(t, [], 0).Reason);
        // an empty after_merge counts as none: "state", not "busy"
        Assert.Equal("state", AfterMerge.AfterMergeRerun(new JsonObject { ["state"] = "merged", ["after_merge"] = new JsonObject() }, cmds, 0).Reason);
        Assert.Equal("busy", AfterMerge.AfterMergeRerun(new JsonObject { ["state"] = "merged", ["after_merge"] = new JsonObject { ["status"] = "" } }, cmds, 0).Reason);
        Assert.Equal("index", AfterMerge.AfterMergeRerun(t, cmds, 4).Reason);
        Assert.Equal("index", AfterMerge.AfterMergeRerun(t, cmds, -1).Reason);
        Assert.Equal("index", AfterMerge.AfterMergeRerun(t, cmds, true).Reason);
        Assert.Equal("index", AfterMerge.AfterMergeRerun(t, cmds, JsonNode.Parse("1.0")).Reason);
        Assert.Equal("index", AfterMerge.AfterMergeRerun(t, cmds, "1").Reason);

        var (reason, value) = AfterMerge.AfterMergeRerun(t, cmds, JsonNode.Parse("1"), clock);
        Assert.Equal("", reason);
        Assert.Equal("2026-12-13T10:00:00+00:00", (string)value["wanted"]!);
        Assert.Equal(1L, (long)value["from"]!);
        // before the index: kept; the index: waits; after it: kept only when ok; another command: waits
        Assert.Equal(["ok", "wait", "ok", "wait"], value["scripts"]!.AsArray().Select(s => (string)s!["status"]!));
        Assert.Equal(cmds, value["scripts"]!.AsArray().Select(s => (string)s!["cmd"]!));
        Assert.Equal("{\"cmd\": \"b\", \"status\": \"wait\", \"code\": null, \"at\": null, \"started\": null}",
            AiflowJson.Line(value["scripts"]![1]));
        Assert.Equal("{\"cmd\": \"a\", \"status\": \"ok\", \"code\": 0}", AiflowJson.Line(value["scripts"]![0]));
    }

    [Fact]
    public void CloseMatchesAreTheBestCandidatesFirst()
    {
        string[] known = ["opencode-go/deepseek-v4.1-flash", "opencode-go/deepseek-v4-pro", "opencode/deepseek-v4.1-flash"];
        Assert.Equal(["opencode-go/deepseek-v4.1-flash", "opencode/deepseek-v4.1-flash"],
            TextTools.CloseMatches("opencode-gp/deepseek-v4.1-flash", known, 2));
        Assert.Equal(["opencode-go/deepseek-v4-pro", "opencode/deepseek-v4.1-flash"],
            TextTools.CloseMatches("opencode/deepseek-v4-pro", known, 2));
        Assert.Equal(["apply", "appel"], TextTools.CloseMatches("apple", ["ape", "apple pie", "peach", "puppy", "apply", "appel"], 2));
        Assert.Equal(["wheels", "wheal"], TextTools.CloseMatches("wheel", ["while", "wheal", "whale", "hello", "wheels"], 2));
        Assert.Equal(["abf", "abe"], TextTools.CloseMatches("abc", ["abd", "abe", "abf"], 2));
        Assert.Equal([new string('a', 110) + "c"],
            TextTools.CloseMatches(new string('a', 109) + "b", [new string('a', 110) + "c", "b"], 2));
        Assert.Empty(TextTools.CloseMatches("x", ["y"], 2));
        Assert.Equal(["sonnnet", "sonet"], TextTools.CloseMatches("sonnet", ["sonet", "sonnet-4", "opus", "haiku", "sonnnet"], 2));
    }

    [Fact]
    public void CloseMatchesWithAPopularElementInALongWord()
    {
        // 250 characters: "a" is on more than 1% of the places and is not looked up
        var word = new string('a', 240) + "bcdefghijk";
        Assert.Equal([word + "x"], TextTools.CloseMatches(word, [word + "x", "bcdefghijk"], 2));
    }

    [Fact]
    public void UnknownModelNoteIsEmptyForAKnownModelOrNoList()
    {
        string[] known = ["opencode-go/deepseek-v4.1-flash"];
        Assert.Equal("", Models.UnknownModelNote("opencode-go/deepseek-v4.1-flash", known));
        Assert.Equal("", Models.UnknownModelNote("x/y", []));
        Assert.Equal("", Models.UnknownModelNote("", known));
        Assert.Contains("opencode-go/deepseek-v4.1-flash", Models.UnknownModelNote("opencode-gp/deepseek-v4.1-flash", known),
            StringComparison.Ordinal);
    }

    private static JsonObject Script(string cmd, string status) => new() { ["cmd"] = cmd, ["status"] = status, ["code"] = 0 };

    private static JsonObject Comment(string body, string login) =>
        new() { ["body"] = body, ["author"] = new JsonObject { ["login"] = login } };

    internal static JsonObject Amendment(int n, string text, string? movedTo = null)
    {
        var a = new JsonObject
        {
            ["n"] = n,
            ["at"] = "2026-12-13T08:00:00+00:00",
            ["text"] = text,
            ["source"] = "cli",
            ["author"] = null,
            ["delivered_at"] = null,
        };
        if (movedTo is not null)
        {
            a["moved_to"] = movedTo;
        }

        return a;
    }

    private JsonObject AddTask(string tid, int? pr)
    {
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = tid, ["text"] = "x" });
        if (pr is not null)
        {
            t["pr"] = pr;
        }

        _p.Store.SaveTask(t);
        return t;
    }
}

/// <summary>A fake <c>GH</c> for <see cref="PlanApproval.ApprovePlan"/>: a fixed PR body and the labels set.</summary>
internal sealed class FakeGh(string body) : IPlanGh
{
    public List<(int, string)> Labels { get; } = [];

    public bool FailLabel { get; init; }

    public JsonObject Pr(int number, string fields) => new() { ["number"] = number, ["body"] = body };

    public void AddLabel(int number, string label)
    {
        if (FailLabel)
        {
            throw new AiflowError("gh: label failed");
        }

        Labels.Add((number, label));
    }
}
