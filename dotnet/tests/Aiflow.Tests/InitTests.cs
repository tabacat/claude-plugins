using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Commands;
using Aiflow.Core;
using Aiflow.Testing;

namespace Aiflow.Tests;

/// <summary><c>aiflow init</c>: the files it writes, the labels, the registry and the text after it.</summary>
public sealed class InitTests : CliCase
{
    private static readonly string Templates = Path.Combine(RepoPaths.Root, "dotnet", "src", "Aiflow.Core", "AppFiles", "templates");

    public InitTests()
    {
        Runner.Answer = call => call.Cmd is ["git", "symbolic-ref", ..]
            ? RecordingRunner.Result(call, 0, "origin/trunk\n")
            : RecordingRunner.Result(call);
    }

    private string ConfigPath => Path.Combine(Root, ".aiflow", "config.json");

    [Fact]
    public void FreshRepositoryGetsEverything()
    {
        File.Delete(ConfigPath);
        Tools["gh"] = "/usr/bin/gh";
        var (code, stdout, stderr) = Run("init");
        Assert.Equal((0, string.Empty), (code, stderr));

        var cfg = (JsonObject)AiflowJson.Read(ConfigPath)!;
        Assert.Equal("trunk", JsonRead.Str(cfg["base_branch"]));
        Assert.Equal(Settings.DefaultConfig().Select(p => p.Key), cfg.Select(p => p.Key));
        Assert.Equal(".aiflow/\n.claude/worktrees/\n", File.ReadAllText(Path.Combine(Root, ".gitignore")).Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal(File.ReadAllText(Path.Combine(Templates, "ci.yml")), File.ReadAllText(Path.Combine(Root, ".github", "workflows", "ci.yml")));
        Assert.Equal(File.ReadAllText(Path.Combine(Templates, "ARCHITECTURE.md")), File.ReadAllText(Path.Combine(Root, "docs", "ARCHITECTURE.md")));
        var labels = DoctorCommand.LabelNames(Store);
        Assert.Equal(labels.Select(n => (IReadOnlyList<string>)["label", "create", n]), Gh.Calls);
        Assert.Contains(Root, Seams.Service.Projects().Select(p => p), StringComparer.OrdinalIgnoreCase);

        var expected = "Готово:\n"
            + "  .aiflow/config.json\n"
            + "  .gitignore (+.aiflow/, .claude/worktrees/)\n"
            + "  .github/workflows/ci.yml\n"
            + "  docs/ARCHITECTURE.md\n"
            + "  .claude/settings.json (права для фоновых сессий)\n"
            + "  .claude/launch.json (панель aiflow в Browser pane Claude Desktop)\n"
            + "  метки GitHub: " + string.Join(", ", labels) + "\n"
            + "  проект добавлен в службу aiflow (~/.aiflow/projects.json)\n"
            + "\nДальше:\n"
            + "  1. По желанию выберите модель ревьюера: .aiflow/config.json → reviewer_model (список — opencode models).\n"
            + "     Без неё ревьюер возьмёт модель OpenCode по умолчанию.\n"
            + "  2. Заполните .github/workflows/ci.yml и сделайте job обязательной проверкой для trunk.\n"
            + "  3. Добавьте в .claude/settings.json allow-правила для сборки и тестов проекта.\n"
            + "  4. Закоммитьте .claude/settings.json, .github/, docs/.\n"
            + "  5. aiflow doctor\n";
        Assert.Equal(expected, stdout);
    }

    [Fact]
    public void FreshConfigTakesTheDefaultsOfTheServiceFileButNotItsMachineSettings()
    {
        File.Delete(ConfigPath);
        Directory.CreateDirectory(Env.AiflowHome);
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "config.json"), new JsonObject
        {
            ["max_rounds"] = 9,
            ["base_branch"] = "develop",
            ["lang"] = "en",
            ["ui_port"] = 9000,
        });

        Assert.Equal(0, Run("init").Code);

        var cfg = (JsonObject)AiflowJson.Read(ConfigPath)!;
        Assert.Equal(9, (int)cfg["max_rounds"]!);
        Assert.Equal("trunk", JsonRead.Str(cfg["base_branch"])); // a project's own key: from the repository, not the service file
        Assert.False(cfg.ContainsKey("lang"));
        Assert.False(cfg.ContainsKey("ui_port"));
    }

    [Fact]
    public void SecondRunAddsOnlyWhatIsMissing()
    {
        Assert.Equal(0, Run("init").Code);
        var config = File.ReadAllText(ConfigPath);
        var (code, stdout, _) = Run("init");
        Assert.Equal(0, code);
        Assert.Equal(config, File.ReadAllText(ConfigPath));
        Assert.Equal("Готово:\n  .claude/settings.json (права для фоновых сессий)\n"
            + "  .claude/launch.json (панель aiflow в Browser pane Claude Desktop)\n", stdout[..stdout.IndexOf("\nДальше", StringComparison.Ordinal)]);
        Assert.DoesNotContain(Runner.Args, a => a is ["symbolic-ref", ..]); // the config exists: no base branch lookup
        Assert.Empty(Gh.Calls); // no gh on PATH
    }

    [Fact]
    public void ExistingConfigIsMigratedAndGitignoreKeepsItsLines()
    {
        // TempProject's config has only a few keys: init adds the rest and names them
        File.WriteAllText(Path.Combine(Root, ".gitignore"), "bin/\r\n.aiflow/\r\n", new UTF8Encoding(false));
        var (_, stdout, _) = Run("init");
        var added = Settings.DefaultConfig().Select(p => p.Key).Where(k => k is not ("watch_integration" or "plan_check" or "base_fix"));
        Assert.Contains("  .aiflow/config.json (+" + string.Join(", ", added) + ")\n", stdout, StringComparison.Ordinal);
        Assert.Contains("  .gitignore (+.claude/worktrees/)\n", stdout, StringComparison.Ordinal);
        Assert.Equal("bin/\n.aiflow/\n.claude/worktrees/\n", File.ReadAllText(Path.Combine(Root, ".gitignore")).Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal("off", JsonRead.Str(AiflowJson.Read(ConfigPath)!["plan_check"])); // set values stay
    }

    [Fact]
    public void PermissionsOfTheTemplateAreMergedIn()
    {
        var path = Path.Combine(Root, ".claude", "settings.json");
        AiflowJson.Write(path, new JsonObject
        {
            ["model"] = "opus",
            ["permissions"] = new JsonObject { ["allow"] = new JsonArray("Bash(make:*)"), ["ask"] = new JsonArray("Bash(rm:*)") },
        });
        Run("init");
        Run("init");
        var settings = (JsonObject)AiflowJson.Read(path)!;
        var tpl = (JsonObject)((JsonObject)AiflowJson.Read(Path.Combine(Templates, "settings.json"))!)["permissions"]!;
        Assert.Equal("opus", JsonRead.Str(settings["model"]));
        var perms = (JsonObject)settings["permissions"]!;
        Assert.Equal(["Bash(rm:*)"], ((JsonArray)perms["ask"]!).Select(JsonRead.Str));
        foreach (var key in (string[])["allow", "deny"])
        {
            var rules = ((JsonArray)perms[key]!).Select(JsonRead.Str).ToList();
            var want = ((JsonArray)tpl[key]!).Select(JsonRead.Str).ToList();
            Assert.Equal(key == "allow" ? ["Bash(make:*)", .. want] : want, rules); // in order, each once
        }
    }

    [Fact]
    public void LaunchJsonKeepsOtherConfigurations()
    {
        Directory.CreateDirectory(Env.AiflowHome);
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "config.json"), new JsonObject { ["ui_port"] = 9000 });
        CommandLine = ["dotnet", "/opt/aiflow/aiflow.dll"];
        var path = Path.Combine(Root, ".claude", "launch.json");
        AiflowJson.Write(path, new JsonObject
        {
            ["version"] = "0.0.1",
            ["configurations"] = new JsonArray(
                new JsonObject { ["name"] = "web", ["port"] = 3000 },
                new JsonObject { ["name"] = "aiflow old", ["port"] = 1 }),
        });
        Run("init");
        var confs = ((JsonArray)AiflowJson.Read(path)!["configurations"]!).Select(c => c!.ToJsonString()).ToList();
        Assert.Equal(
        [
            "{\"name\":\"web\",\"port\":3000}",
            "{\"name\":\"aiflow\",\"url\":\"http://127.0.0.1:9000\",\"port\":9000}",
            "{\"name\":\"aiflow (запустить службу)\",\"runtimeExecutable\":\"dotnet\",\"runtimeArgs\":[\"/opt/aiflow/aiflow.dll\",\"up\",\"--foreground\"],\"port\":9000,\"autoPort\":false}",
        ], confs.Select(Unescape));
    }

    [Fact]
    public void LaunchJsonWithoutTheCommandLineHasOnlyThePanel()
    {
        CommandLine = null;
        Assert.Equal(".claude/launch.json (the aiflow panel in the Browser pane of Claude Desktop)",
            WithLang("en", () => InitCommand.SetupDesktopPreview(Root, null)));
        var confs = (JsonArray)AiflowJson.Read(Path.Combine(Root, ".claude", "launch.json"))!["configurations"]!;
        var only = (JsonObject)Assert.Single(confs)!;
        Assert.Equal("http://127.0.0.1:8765", JsonRead.Str(only["url"]));
    }

    [Fact]
    public void LaunchJsonThatIsNotAnObjectIsNotTouched()
    {
        var path = Path.Combine(Root, ".claude", "launch.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "// comments\n{}");
        var (_, stdout, _) = Run("init");
        Assert.Contains("  .claude/launch.json не тронут (в нём комментарии или нестандартный JSON) — добавьте конфигурации aiflow вручную, см. README\n",
            stdout, StringComparison.Ordinal);
        Assert.Equal("// comments\n{}", File.ReadAllText(path));
    }

    [Fact]
    public void FailedLabelsAreNamedWithTheLastLineOfTheError()
    {
        Tools["gh"] = "/usr/bin/gh";
        Gh.CallRc = 1;
        var (code, stdout, _) = Run("init");
        Assert.Equal(0, code);
        Assert.Contains("  метки GitHub НЕ созданы (" + string.Join(", ", DoctorCommand.LabelNames(Store)) + "): gh failed"
            + ". Проверьте аккаунт gh (gh_account в .aiflow/config.json) и запустите aiflow init снова\n", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void RegisteredProjectIsNotAddedAgain()
    {
        Run("init");
        Assert.DoesNotContain("проект добавлен в службу", Run("init").Out, StringComparison.Ordinal);
        Assert.Single(Seams.Service.Projects());
    }

    [Fact]
    public void NeedsARepository()
    {
        RepoRoot = () => throw new AiflowError("not a git repository");
        Assert.Equal((1, string.Empty, "aiflow: запустите aiflow внутри git-репозитория\n"), Run("init"));
    }

    private static string Unescape(string json) => System.Text.RegularExpressions.Regex.Unescape(json);

    private static T WithLang<T>(string lang, Func<T> action)
    {
        SetLang(lang);
        try
        {
            return action();
        }
        finally
        {
            SetLang("ru");
        }
    }
}
