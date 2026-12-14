using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>
/// The Russian texts of the ported helpers, as the Python tests check them (<c>AIFLOW_LANG=ru</c>). The language is
/// process state: the class runs in <see cref="LanguageCollection"/>, alone.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class RussianTextTests : IDisposable
{
    private readonly string? _savedLang = Environment.GetEnvironmentVariable("AIFLOW_LANG");
    private readonly TempProject _p = new();

    public RussianTextTests()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "ru");
        Lang.Forget();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", _savedLang);
        Lang.Forget();
        _p.Dispose();
    }

    [Fact]
    public void SkippedJobsAreNotInTheSummary()
    {
        var rollup = new JsonArray(
            new JsonObject { ["conclusion"] = "SUCCESS" },
            new JsonObject { ["conclusion"] = "SKIPPED" },
            new JsonObject { ["conclusion"] = "SKIPPED" },
            new JsonObject { ["status"] = "IN_PROGRESS" });
        Assert.Equal("прошло 1 из 2", Ci.CiText(Ci.Summary(rollup)));
        Assert.Equal("прошло 1 из 3, упало 1", Ci.CiText(new JsonObject { ["total"] = 3, ["passed"] = 1, ["failed"] = 1 }));
        var skipped = new JsonArray(new JsonObject { ["conclusion"] = "SKIPPED" }, new JsonObject { ["conclusion"] = "SKIPPED" });
        Assert.Equal("", Ci.CiText(Ci.Summary(skipped))); // only skipped jobs: no summary at all
    }

    [Fact]
    public void ReviewerModelNameOffersTheNearest()
    {
        string[] known = ["opencode-go/deepseek-v4.1-flash", "opencode-go/deepseek-v4-pro", "opencode/deepseek-v4.1-flash"];
        var note = Models.UnknownModelNote("opencode-gp/deepseek-v4.1-flash", known);
        Assert.Contains("нет в списке opencode models", note, StringComparison.Ordinal);
        Assert.Contains("возможно, вы имели в виду opencode-go/deepseek-v4.1-flash или opencode/deepseek-v4.1-flash", note,
            StringComparison.Ordinal);
        Assert.Equal("", Models.UnknownModelNote("opencode-go/deepseek-v4-pro", known));
        Assert.Equal("модели «zzz» нет в списке opencode models. Поправьте модель ревьюера в панели («Настройки») или "
            + "reviewer_model в .aiflow/config.json", Models.UnknownModelNote("zzz", known));
    }

    [Fact]
    public void ApprovalRefusesWithTheQuestions()
    {
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = "a", ["text"] = "x" });
        t["pr"] = 3;
        _p.Store.SaveTask(t);
        var gh = new FakeGh(CoreHelpersTests.Asks);
        var e = Assert.Throws<AiflowError>(() => PlanApproval.ApprovePlan(_p.Store, "a", gh));
        Assert.Contains("вопросы без ответа", e.Message, StringComparison.Ordinal);
        Assert.Contains("Ответьте в PR #3", e.Message, StringComparison.Ordinal);
        Assert.Contains("1. Фон берётся из баннера", e.Message, StringComparison.Ordinal);
        Assert.Contains("  2. Настройка включена по умолчанию? Рекомендую: да.", e.Message, StringComparison.Ordinal);
        Assert.Empty(gh.Labels);

        t["amendments"] = new JsonArray(CoreHelpersTests.Amendment(2, "x"));
        _p.Store.SaveTask(t);
        e = Assert.Throws<AiflowError>(() => PlanApproval.ApprovePlan(_p.Store, "a", gh));
        Assert.Contains("в нём ещё нет вашего дополнения №2", e.Message, StringComparison.Ordinal);

        e = Assert.Throws<AiflowError>(() => PlanApproval.ApprovePlan(_p.Store, "zz", gh));
        Assert.Equal("у задачи zz нет PR с планом", e.Message);
    }

    [Fact]
    public void AmendmentNumbersAndAllowedPathTexts()
    {
        Assert.Equal("№1, №3", Amendments.Numbers([new JsonObject { ["n"] = 1 }, new JsonObject { ["n"] = 3 }]));
        Assert.Equal("№None", Amendments.Numbers([new JsonObject()]));

        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = "a", ["text"] = "x" });
        _p.Store.SaveTask(t);
        ProtectedPaths.ApplyAllowedPaths(_p.Store, t, ["a/b", "c/*"]);
        Assert.Equal("разрешены защищённые пути: a/b, c/*", (string)_p.Store.Task("a")!["history"]!.AsArray()[^1]!["note"]!);
        Assert.Equal("a: разрешены защищённые пути — a/b, c/*", (string)_p.Store.Events()[^1]!["text"]!);
    }

    [Fact]
    public void NeedNamesTheMissingProgram()
    {
        var e = Assert.Throws<AiflowError>(() => ProcessRunner.Need("no-such-program-" + Guid.NewGuid().ToString("N")));
        Assert.EndsWith("не найден в PATH", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LDictsGiveRussianTexts()
    {
        Assert.Equal("прочее", HumanCodes.Codes["other"]);
        Assert.StartsWith("Это сбой инструмента", HumanCodes.WhatToDo["tool"], StringComparison.Ordinal);
    }
}
