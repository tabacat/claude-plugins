namespace Aiflow.Tools.Tests;

/// <summary>The trust of Claude Code for a folder, read from its config and never written.</summary>
public sealed class ClaudeTrustTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("aiflow-trust-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("Workspace not trusted. Run `claude` in /home/a once and accept the trust prompt.", true)]
    [InlineData("error: WORKSPACE NOT TRUSTED", true)]
    [InlineData("launch failed", false)]
    [InlineData("the file is not trusted", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Refusal_is_recognised_by_its_words(string? output, bool expected) =>
        Assert.Equal(expected, ClaudeTrust.NotTrusted(output));

    [Fact]
    public void Exact_key_with_the_accepted_dialog_is_trusted()
    {
        var file = Config("""{"projects": {"/work/home": {"hasTrustDialogAccepted": true}}}""");

        Assert.True(ClaudeTrust.Accepted("/work/home", [file]));
    }

    [Fact]
    public void Trusted_parent_does_not_trust_the_folder()
    {
        var file = Config("""{"projects": {"/work": {"hasTrustDialogAccepted": true}}}""");

        Assert.False(ClaudeTrust.Accepted("/work/home", [file]));
    }

    [Fact]
    public void Separators_and_a_trailing_slash_do_not_matter()
    {
        var file = Config("""{"projects": {"C:\\work\\home\\": {"hasTrustDialogAccepted": true}}}""");

        Assert.True(ClaudeTrust.Accepted("C:/work/home", [file]));
        Assert.True(ClaudeTrust.Accepted("C:\\work\\home", [file]));
    }

    [Fact]
    public void False_or_missing_value_is_not_trusted()
    {
        var file = Config("""{"projects": {"/a": {"hasTrustDialogAccepted": false}, "/b": {"allowedTools": []}}}""");

        Assert.False(ClaudeTrust.Accepted("/a", [file]));
        Assert.False(ClaudeTrust.Accepted("/b", [file]));
    }

    [Fact]
    public void Missing_or_malformed_file_is_not_trusted()
    {
        var bad = Config("{ not json");

        Assert.False(ClaudeTrust.Accepted("/a", [Path.Combine(_dir, "none.json"), bad]));
        Assert.False(ClaudeTrust.Accepted("/a", [Config("[]", "array.json")]));
    }

    [Fact]
    public void Trust_in_the_second_file_counts()
    {
        var first = Config("""{"projects": {}}""", "first.json");
        var second = Config("""{"projects": {"/a": {"hasTrustDialogAccepted": true}}}""", "second.json");

        Assert.True(ClaudeTrust.Accepted("/a", [first, second]));
    }

    [Fact]
    public void Accepted_reads_the_config_dir_and_does_not_write_it()
    {
        var file = Config("""{"projects": {"/a": {"hasTrustDialogAccepted": true}}}""", ".claude.json");
        var before = File.ReadAllText(file);
        var old = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        var oldProfile = ClaudeTrust.ProfileDirectory;
        try
        {
            ClaudeTrust.ProfileDirectory = Directory.CreateDirectory(Path.Combine(_dir, "profile")).FullName;
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", _dir);
            Assert.True(ClaudeTrust.Accepted("/a"));
            Assert.False(ClaudeTrust.Accepted("/aiflow-trust-test-none"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", old);
            ClaudeTrust.ProfileDirectory = oldProfile;
        }

        Assert.Equal(before, File.ReadAllText(file));
    }

    private string Config(string json, string name = "claude.json")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, json);
        return path;
    }
}
