using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;

namespace Aiflow.Core.Tests;

/// <summary>The <c>tools</c> key of the service file: defaults, added CLIs, their checks, and the read/write of the key.</summary>
public sealed class CliToolConfigTests : IDisposable
{
    private readonly TempProject _p = new();

    public CliToolConfigTests() => Directory.CreateDirectory(_p.Home);

    public void Dispose() => _p.Dispose();

    [Fact]
    public void Claude_and_opencode_are_on_when_found_the_others_off_and_a_written_value_wins()
    {
        var tools = new JsonObject { ["opencode"] = new JsonObject { ["enabled"] = false } };

        Assert.True(CliToolConfig.IsEnabled(tools, CliCatalog.Find("claude")!, found: true));
        Assert.False(CliToolConfig.IsEnabled(tools, CliCatalog.Find("claude")!, found: false));
        Assert.False(CliToolConfig.IsEnabled(tools, CliCatalog.Find("opencode")!, found: true));
        Assert.False(CliToolConfig.IsEnabled(tools, CliCatalog.Find("codex")!, found: true));
        tools["codex"] = new JsonObject { ["enabled"] = true };
        Assert.True(CliToolConfig.IsEnabled(tools, CliCatalog.Find("codex")!, found: true));
    }

    [Fact]
    public void An_added_cli_gets_a_slug_id_and_its_fields_are_checked()
    {
        Assert.Equal("custom-aider", CliToolConfig.IdOf("Aider"));
        Assert.Equal("custom-my-tool-2", CliToolConfig.IdOf("  My  Tool (2) "));

        Assert.NotNull(CliToolConfig.CheckName(" "));
        Assert.NotNull(CliToolConfig.CheckName("Инструмент"));  // no Latin letter or digit: no id
        Assert.NotNull(CliToolConfig.CheckName(new string('a', CliToolConfig.MaxName + 1)));
        Assert.Null(CliToolConfig.CheckName("Aider"));

        Assert.NotNull(CliToolConfig.CheckRun("aider --model {model}"));  // without {prompt}
        Assert.NotNull(CliToolConfig.CheckRun("aider\n{prompt}"));
        Assert.Null(CliToolConfig.CheckRun("aider --message-file {prompt}"));
        Assert.Null(CliToolConfig.CheckModels(string.Empty));
    }

    [Fact]
    public void Words_keep_quoted_blanks_in_one_word()
    {
        Assert.Equal(["C:\\Program Files\\x\\x.exe", "--file", "{prompt}"], CliToolConfig.Words("\"C:\\Program Files\\x\\x.exe\" --file {prompt}"));
        Assert.Equal(["a", string.Empty, "b"], CliToolConfig.Words("a '' b"));
    }

    [Fact]
    public void Customs_skip_entries_without_a_name_or_a_command()
    {
        var tools = new JsonObject
        {
            ["custom-aider"] = CliToolConfig.Entry(new CustomCli("custom-aider", "Aider", "aider {prompt}", null, false)),
            ["custom-broken"] = new JsonObject { ["custom"] = true, ["name"] = "Broken" },
            ["codex"] = new JsonObject { ["enabled"] = true },
        };

        var cli = Assert.Single(CliToolConfig.Customs(tools));

        Assert.Equal(new CustomCli("custom-aider", "Aider", "aider {prompt}", null, false), cli);
    }

    [Theory]
    [InlineData("", "", null)]
    [InlineData("", "id: (\\w+)", "resume")]
    [InlineData("mycli --resume {session}", "id: (\\w+)", "resume")] // without {prompt}
    [InlineData("mycli --resume {session} {prompt}", "", "session_re")]
    [InlineData("mycli --resume {session} {prompt}", "id: \\w+", "session_re")] // no group
    [InlineData("mycli --resume {session} {prompt}", "id: (\\w+", "session_re")] // does not parse
    [InlineData("mycli --resume {session} {prompt}", "id: (\\w+)", null)]
    public void The_continuation_needs_session_and_prompt_and_an_expression_with_a_group(string resume, string re, string? field) =>
        Assert.Equal(field, CliToolConfig.CheckResume(resume, re)?.Field);

    [Fact]
    public void A_template_fills_the_session_and_drops_the_model_flag_without_a_model()
    {
        Assert.Equal(["mycli", "--resume", "abc", "--file", "p.md"],
            CliToolConfig.Template("mycli --resume {session} --model {model} --file {prompt}", "p.md", string.Empty, "abc"));
        Assert.Equal(["mycli", "--model", "m1", "p.md"], CliToolConfig.Template("mycli --model {model} {prompt}", "p.md", "m1"));
    }

    [Fact]
    public void The_continuation_is_kept_only_with_its_expression()
    {
        var cli = new CustomCli("custom-mycli", "MyCli", "mycli {prompt}", null, true, "mycli -r {session} {prompt}", "id: (\\w+)");
        var tools = new JsonObject
        {
            [cli.Id] = CliToolConfig.Entry(cli),
            ["custom-half"] = new JsonObject { ["custom"] = true, ["name"] = "Half", ["run"] = "half {prompt}", ["resume"] = "half {session} {prompt}" },
        };

        var customs = CliToolConfig.Customs(tools);

        Assert.Equal(cli, customs[0]);
        Assert.True(customs[0].Session);
        Assert.False(customs[1].Session);
        Assert.Null(customs[1].Resume);
    }

    [Fact]
    public void Tools_and_the_setup_mark_are_written_into_the_service_file_next_to_its_other_keys()
    {
        AiflowJson.Write(Path.Combine(_p.Home, "config.json"), new JsonObject { ["ui_port"] = 9000 });

        Assert.Empty(GlobalSettings.ReadTools(_p.Home));
        Assert.False(GlobalSettings.ToolsSetupDone(_p.Home));

        var error = GlobalSettings.EditTools(tools =>
        {
            tools["codex"] = new JsonObject { ["enabled"] = true };
            return null;
        }, setupDone: true, home: _p.Home);

        Assert.Null(error);
        Assert.True(GlobalSettings.ToolsSetupDone(_p.Home));
        Assert.True(CliToolConfig.Enabled(GlobalSettings.ReadTools(_p.Home), "codex"));
        Assert.Equal(9000, (int)AiflowJson.Read(Path.Combine(_p.Home, "config.json"))!["ui_port"]!);
    }
}
