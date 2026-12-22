namespace Aiflow.Tools.Tests;

/// <summary>The environment of the Claude sessions and the registry of the panel consoles.</summary>
public sealed class ClaudeEnvTests
{
    [Fact]
    public void DedupePathKeepsTheFirstOfEachAndDropsEmptyParts()
    {
        Assert.Equal("/a;/b/;/c", ClaudeEnv.DedupePath("/a;;/b/;/a/; ;/b;/c", ";"));
        Assert.Equal(string.Empty, ClaudeEnv.DedupePath(null, ";"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(@"C:\Bin", ClaudeEnv.DedupePath(@"C:\Bin;c:/bin/;C:\BIN\", ";"));
        }
        else
        {
            Assert.Equal("/Bin:/bin", ClaudeEnv.DedupePath("/Bin:/bin:/Bin/", ":"));
        }
    }

    [Fact]
    public void ClaudeEnvDropsThePluginBinFolders()
    {
        var sep = Path.PathSeparator;
        var old = Path.Combine("home", ".claude", "plugins", "cache", "acme-market", "aiflow", "1.2.3", "bin");
        var other = Path.Combine("home", ".claude", "plugins", "cache", "acme-market", "other", "1.0.0", "bin");
        var env = ClaudeEnv.Env(new Dictionary<string, string> { ["PATH"] = $"/usr/bin{sep}{old}{sep}{other}{sep}/usr/bin", ["X"] = "1" });
        Assert.Equal($"/usr/bin{sep}{other}", env["PATH"]);
        Assert.Equal("1", env["X"]);
    }

    [Fact]
    public void PanelRegistryGivesTheLivePidsOfASession()
    {
        var dir = Directory.CreateTempSubdirectory("aiflow-terminals-");
        try
        {
            var path = Path.Combine(dir.FullName, PanelAttaches.FileName);
            Assert.Empty(PanelAttaches.Pids(path, "claude-0000abcd")); // no file: no panel console
            PanelAttaches.Write(path, [("claude-0000abcd", 40), ("claude-0000abcd", 41), ("other", 50)]);
            Assert.Equal([40L], PanelAttaches.Pids(path, "claude-0000abcd", pid => pid == 40));
            File.WriteAllText(path, "{broken");
            Assert.Empty(PanelAttaches.Pids(path, "claude-0000abcd", _ => true));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
