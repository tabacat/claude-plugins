namespace Aiflow.Core.Tests;

/// <summary>The texts built into the app: the same as their files in the repository, and written for the sessions.</summary>
public sealed class AppFilesTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("aiflow-appfiles-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    public static TheoryData<string> Names => [.. AppFiles.Names];

    [Fact]
    public void Every_text_the_sessions_need_is_built_in()
    {
        Assert.Contains(AppFiles.PlannerPlan, AppFiles.Names);
        Assert.Contains(AppFiles.PlannerTalk, AppFiles.Names);
        Assert.Contains(AppFiles.Worker, AppFiles.Names);
        Assert.Contains(AppFiles.Intake, AppFiles.Names);
        Assert.Contains("templates/ci.yml", AppFiles.Names);
        Assert.Contains("templates/settings.json", AppFiles.Names);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Built_in_text_equals_its_source(string name)
    {
        Assert.Equal(File.ReadAllText(Source(name)), AppFiles.Text(name));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void File_for_a_session_is_written_under_the_version_folder(string name)
    {
        var path = AppFiles.FilePath(name, _home);

        Assert.Equal(Path.Combine([_home, "app", BuildInfo.Current, .. name.Split('/')]), path);
        Assert.Equal(AppFiles.Text(name), File.ReadAllText(path));
        Assert.Equal(path, AppFiles.FilePath(name, _home));
    }

    [Fact]
    public void Unknown_text_is_an_error()
    {
        Assert.Throws<AiflowError>(() => AppFiles.Text("prompts/none.md"));
    }

    // the worker and the intake skill are the plugin's own files; the rest lives with the app
    private static string Source(string name) => name.StartsWith("agents/", StringComparison.Ordinal)
        || name.StartsWith("skills/", StringComparison.Ordinal)
        ? Path.Combine([RepoPaths.Root, "plugins", "aiflow", .. name.Split('/')])
        : Path.Combine([RepoPaths.Root, "dotnet", "src", "Aiflow.Core", "AppFiles", .. name.Split('/')]);
}
