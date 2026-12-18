using Aiflow.Args;
using Aiflow.Commands;
using Aiflow.Core;
using Aiflow.Server.Panel.Demo;

namespace Aiflow.Tests;

public sealed class DemoModeCommandTests : CliCase
{
    [Fact]
    public void Bare_demo_takes_the_board_and_a_scenario_is_taken_as_given()
    {
        Assert.Equal(DemoFixture.DefaultScenario, ServiceCommands.DemoScenario(Parse("ui", "--demo")));
        Assert.Equal("board", DemoFixture.DefaultScenario);
        Assert.Equal("goal", ServiceCommands.DemoScenario(Parse("ui", "--demo", "--scenario", "goal")));
        Assert.Null(ServiceCommands.DemoScenario(Parse("ui")));
    }

    [Fact]
    public void Scenario_without_demo_is_an_error_also_outside_a_repository()
    {
        RepoRoot = () => throw new AiflowError("not a repository");

        var (code, _, err) = Run("ui", "--scenario", "goal");

        Assert.Equal(1, code);
        Assert.Contains("--scenario работает только с --demo", err, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_scenario_is_an_error_that_lists_the_scenarios()
    {
        var (code, _, err) = Run("ui", "--demo", "--scenario", "nope");

        Assert.Equal(1, code);
        Assert.Contains("нет демо-сценария nope", err, StringComparison.Ordinal);
        foreach (var name in DemoFixture.Names)
        {
            Assert.Contains(name, err, StringComparison.Ordinal);
        }

        Assert.Empty(Directory.EnumerateFiles(Env.AiflowHome, "panel.token", SearchOption.AllDirectories));
    }

    private static ParsedArgs Parse(params string[] args) => AiflowArgs.Build().Parse(args, 80);
}
