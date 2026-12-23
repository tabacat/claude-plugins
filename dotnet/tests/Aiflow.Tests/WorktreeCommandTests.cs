using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>Tests that change the process language, the environment or the static settings: one at a time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessStateCollection
{
    public const string Name = "Process state";
}

/// <summary>
/// A test of the worktree commands: Russian texts (<c>AIFLOW_LANG=ru</c>), a temporary project and the shell commands
/// of this system (PowerShell on Windows, <c>/bin/sh</c> elsewhere).
/// </summary>
[Collection(ProcessStateCollection.Name)]
public abstract class CommandTests : IDisposable
{
    private readonly string? _lang = Environment.GetEnvironmentVariable("AIFLOW_LANG");

    protected CommandTests()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "ru");
        Lang.Forget();
    }

    protected TempProject Project { get; } = new();

    protected StringWriter Out { get; } = new();

    protected static bool Windows => OperatingSystem.IsWindows();

    /// <summary>A command that writes <paramref name="text"/> to the file <paramref name="name"/>.</summary>
    protected static string WriteFile(string name, string text) => Windows
        ? $"Set-Content -LiteralPath '{name}' -Value '{text}'"
        : $"printf '%s' '{text}' > '{name}'";

    /// <summary>A command that fails unless the file <paramref name="name"/> is there.</summary>
    protected static string ReadFile(string name) => Windows
        ? $"Get-Content -LiteralPath '{name}' -ErrorAction Stop"
        : $"cat '{name}'";

    /// <summary>A command that writes a line to stdout and a text to stderr.</summary>
    protected static string OutAndErr(string line, string err) => Windows
        ? $"Write-Output '{line}'; [Console]::Error.Write('{err}')"
        : $"echo '{line}'; printf '%s' '{err}' >&2";

    protected static ProcessResult Git(string cwd, params string[] args)
    {
        var p = ProcessRunner.Start(["git", .. args], cwd, 60);
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {p.Stderr}");
        return p;
    }

    protected static JsonObject Json(string path) => (JsonObject)AiflowJson.Read(path)!;

    public virtual void Dispose()
    {
        Project.Dispose();
        Out.Dispose();
        Environment.SetEnvironmentVariable("AIFLOW_LANG", _lang);
        Lang.Forget();
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// <c>drop-worktree</c> removes only the folder of the task in <c>.claude/worktrees</c>, keeps the uncommitted work and
/// leaves the branch alone.
/// </summary>
public sealed class DropWorktreeCommandTests : CommandTests
{
    private readonly string _wt;

    public DropWorktreeCommandTests()
    {
        var root = Project.Root;
        Git(root, "init", "-q", "-b", "master");
        Git(root, "-c", "user.email=a@b", "-c", "user.name=t", "commit", "-q", "--allow-empty", "-m", "init");
        _wt = Path.Combine(root, ".claude", "worktrees", "a");
        Git(root, "worktree", "add", "-q", "-b", "ai/a", _wt);
        Directory.CreateDirectory(Path.Combine(_wt, "src"));
        File.WriteAllBytes(Path.Combine(_wt, "src", "big.bin"), new byte[5000]);
        Git(_wt, "add", "src");
        Git(_wt, "-c", "user.email=a@b", "-c", "user.name=t", "commit", "-q", "-m", "work");
    }

    private JsonObject Drop(string? path = null, string tid = "a")
    {
        WorktreeCommands.DropWorktree(tid, path ?? _wt, Project.Root, Out);
        return Json(Path.Combine(Project.Root, ".aiflow", tid, "worktree.json"));
    }

    private string Stashes() => Git(Project.Root, "stash", "list").Stdout;

    [Fact]
    public void WorktreeIsRemovedAndTheBranchStays()
    {
        var res = Drop();
        Assert.Equal("done", JsonRead.Str(res["status"]));
        Assert.True(JsonRead.Int(res["freed"]) >= 5000);
        Assert.False(Directory.Exists(_wt));
        var list = Git(Project.Root, "worktree", "list", "--porcelain").Stdout;
        Assert.Single(list.Split('\n'), l => l.StartsWith("worktree ", StringComparison.Ordinal)); // git forgot the worktree
        Assert.Contains("ai/a", Git(Project.Root, "branch", "--list", "ai/a").Stdout, StringComparison.Ordinal); // the commits of the task stay in the branch
    }

    [Fact]
    public void UncommittedWorkGoesToTheStash()
    {
        File.WriteAllText(Path.Combine(_wt, "src", "big.bin"), "changed");
        File.WriteAllText(Path.Combine(_wt, "src", "new.txt"), "new file");
        var res = Drop();
        Assert.Equal("done", JsonRead.Str(res["status"]));
        Assert.Contains("незакоммиченное", JsonRead.Str(res["stashed"]), StringComparison.Ordinal);
        Assert.Contains("aiflow: a", Stashes(), StringComparison.Ordinal);
        Assert.Contains("new.txt", Git(Project.Root, "show", "--name-only", "--format=", "stash@{0}^3").Stdout, StringComparison.Ordinal);
    }

    [SkippableFact]
    public void JunctionIsRemovedWithoutWhatItPointsTo()
    {
        var outside = Path.Combine(Project.Tmp, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
        var link = Path.Combine(_wt, "node_modules");
        bool made;
        if (Windows)
        {
            made = ProcessRunner.Start(["cmd", "/c", "mklink", "/J", link, outside]).ExitCode == 0;
        }
        else
        {
            Directory.CreateSymbolicLink(link, outside);
            made = true;
        }

        Skip.IfNot(made, "a junction cannot be made here");
        File.WriteAllText(Path.Combine(Project.Root, ".git", "info", "exclude"), "node_modules\n");
        Assert.Equal("done", JsonRead.Str(Drop()["status"]));
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
    }

    [Theory]
    [InlineData("", "a")]
    [InlineData(".claude/worktrees", "worktrees")]
    [InlineData(".claude/worktrees/a", "b")]
    public void OnlyTheTaskFolderInWorktreesCanBeRemoved(string path, string tid)
    {
        var res = Drop(Path.Combine(Project.Root, path), tid);
        Assert.Equal("failed", JsonRead.Str(res["status"]));
        Assert.Contains("не рабочая копия задачи", JsonRead.Str(res["error"]), StringComparison.Ordinal);
        Assert.True(Directory.Exists(_wt));
        Assert.True(Directory.Exists(Path.Combine(Project.Root, ".git")));
    }

    [Fact]
    public void FolderWithoutGitDoesNotStashTheProject()
    {
        // the worktree was removed already, an empty folder stayed: git status in it would see the main project folder
        File.WriteAllText(Path.Combine(Project.Root, ".aiflow", "config.json"), "{}");
        File.WriteAllText(Path.Combine(Project.Root, "notes.txt"), "untracked in the project");
        Git(Project.Root, "worktree", "remove", "--force", _wt);
        Directory.CreateDirectory(_wt);
        var res = Drop();
        Assert.Equal("done", JsonRead.Str(res["status"]));
        Assert.True(JsonRead.Truthy(res["not_a_worktree"]));
        Assert.Equal(string.Empty, Stashes());
        Assert.True(File.Exists(Path.Combine(Project.Root, ".aiflow", "config.json")));
        Assert.True(File.Exists(Path.Combine(Project.Root, "notes.txt")));
        Assert.False(Directory.Exists(_wt));
    }

    [Fact]
    public void MissingFolderIsDone()
    {
        var res = Drop(Path.Combine(Project.Root, ".claude", "worktrees", "gone"), "gone");
        Assert.Equal("done", JsonRead.Str(res["status"]));
        Assert.Equal(0, JsonRead.Int(res["freed"]));
    }

    [Fact]
    public void RetryAfterAPartialRemovalDoesNotStashTheDeletions()
    {
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "a", "worktree.json"),
            new JsonObject { ["status"] = "failed", ["started"] = true, ["dir"] = _wt, ["freed"] = 100 });
        File.Delete(Path.Combine(_wt, "src", "big.bin")); // the last try removed the file already
        var res = Drop();
        Assert.Equal("done", JsonRead.Str(res["status"]));
        Assert.Equal(string.Empty, Stashes());
        Assert.True(JsonRead.Int(res["freed"]) >= 100);
    }

    [Fact]
    public void NewFilesAreSavedAlsoWhenStatusHidesThem()
    {
        Git(Project.Root, "config", "status.showUntrackedFiles", "no");
        File.WriteAllText(Path.Combine(_wt, "src", "new.txt"), "new file");
        var res = Drop();
        Assert.Equal("done", JsonRead.Str(res["status"]));
        Assert.Contains("new.txt", Git(Project.Root, "show", "--name-only", "--format=", "stash@{0}^3").Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void WorktreeStaysWhenTheStashDoesNotSaveEverything()
    {
        var nested = Path.Combine(_wt, "nested");
        Directory.CreateDirectory(nested);
        Git(nested, "init", "-q");
        File.WriteAllText(Path.Combine(nested, "keep.txt"), "keep");
        var res = Drop();
        Assert.Equal("failed", JsonRead.Str(res["status"]));
        Assert.Contains("nested", JsonRead.Str(res["error"]), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(nested, "keep.txt")));
        Assert.True(File.Exists(Path.Combine(_wt, "src", "big.bin")));
    }

    [Fact]
    public void ChangesInASubmoduleKeepTheWorktree()
    {
        var lib = Path.Combine(Project.Tmp, "shared-lib");
        Directory.CreateDirectory(lib);
        Git(lib, "init", "-q");
        File.WriteAllText(Path.Combine(lib, "lib.txt"), "one");
        Git(lib, "add", "lib.txt");
        Git(lib, "-c", "user.email=a@b", "-c", "user.name=t", "commit", "-q", "-m", "lib");
        Git(_wt, "-c", "protocol.file.allow=always", "submodule", "add", "-q", lib, "lib");
        Git(_wt, "-c", "user.email=a@b", "-c", "user.name=t", "commit", "-q", "-m", "submodule");
        File.WriteAllText(Path.Combine(_wt, "lib", "lib.txt"), "two");
        var res = Drop();
        Assert.Equal("failed", JsonRead.Str(res["status"]));
        Assert.False(res.ContainsKey("stashed")); // no stash was made
        Assert.Equal("two", File.ReadAllText(Path.Combine(_wt, "lib", "lib.txt")));
    }

    [Fact]
    public void RetryKeepsTheWorkMadeAfterTheFailedTry()
    {
        File.WriteAllText(Path.Combine(_wt, ".gitignore"), "bin/\n");
        File.WriteAllText(Path.Combine(_wt, "src", "a.txt"), "committed");
        Git(_wt, "add", ".gitignore", "src/a.txt");
        Git(_wt, "-c", "user.email=a@b", "-c", "user.name=t", "commit", "-q", "-m", "more");
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "a", "worktree.json"),
            new JsonObject { ["status"] = "failed", ["started"] = true, ["dir"] = _wt, ["stashed"] = "earlier" });
        File.Delete(Path.Combine(_wt, ".gitignore")); // the last try removed these
        File.Delete(Path.Combine(_wt, "src", "big.bin"));
        File.WriteAllText(Path.Combine(_wt, "src", "a.txt"), "changed later");
        File.WriteAllText(Path.Combine(_wt, "src", "new.txt"), "new later");
        Directory.CreateDirectory(Path.Combine(_wt, "bin"));
        File.WriteAllText(Path.Combine(_wt, "bin", "out.txt"), "ignored");
        var res = Drop();
        Assert.Equal("done", JsonRead.Str(res["status"]));
        var changed = Git(Project.Root, "diff", "--name-only", "stash@{0}^1", "stash@{0}").Stdout;
        Assert.Contains("src/a.txt", changed, StringComparison.Ordinal);
        Assert.DoesNotContain("big.bin", changed, StringComparison.Ordinal);
        Assert.DoesNotContain(".gitignore", changed, StringComparison.Ordinal);
        var added = Git(Project.Root, "show", "--name-only", "--format=", "stash@{0}^3").Stdout;
        Assert.Contains("src/new.txt", added, StringComparison.Ordinal);
        Assert.DoesNotContain("out.txt", added, StringComparison.Ordinal);
    }

    [Fact]
    public void RetryWithNothingNewKeepsTheNameOfTheEarlierStash()
    {
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "a", "worktree.json"),
            new JsonObject { ["status"] = "failed", ["started"] = true, ["dir"] = _wt, ["stashed"] = "earlier" });
        var res = Drop();
        Assert.Equal("done", JsonRead.Str(res["status"]));
        Assert.Equal("earlier", JsonRead.Str(res["stashed"]));
    }
}

/// <summary><c>aiflow setup-worktree</c>.</summary>
public sealed class SetupWorktreeCommandTests : CommandTests
{
    private readonly double _wait = WorktreeCommands.CheckoutWait;

    public override void Dispose()
    {
        WorktreeCommands.CheckoutWait = _wait;
        base.Dispose();
    }

    private void Config(params string[] cmds) =>
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "config.json"),
            new JsonObject { ["worktree_setup"] = new JsonArray([.. cmds.Select(c => JsonValue.Create(c))]) });

    private JsonObject Result() => Json(Path.Combine(Project.Root, ".aiflow", "a", "setup.json"));

    [Fact]
    public void CommandWaitsUntilGitHasCheckedOutTheWorktree()
    {
        // so it was: the setup started a second after the session, the folder was there and the files were not yet:
        // dotnet restore did not find the solution
        var repo = Path.Combine(Project.Tmp, "checkout-repo");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q", "-b", "master");
        File.WriteAllText(Path.Combine(repo, "App.slnx"), "x");
        Git(repo, "add", "App.slnx");
        Git(repo, "-c", "user.email=a@b", "-c", "user.name=t", "commit", "-q", "-m", "init");
        var wt = Path.Combine(repo, ".claude", "worktrees", "a");
        Git(repo, "worktree", "add", "-q", "--no-checkout", "-b", "ai/a", wt); // the folder is there, the files and the index are not
        using var timer = new Timer(_ => Git(wt, "checkout", "-q", "-f", "ai/a"), null, 1500, Timeout.Infinite);
        Config(ReadFile("App.slnx"));
        Assert.Equal(0, WorktreeCommands.SetupWorktree("a", wt, Project.Root, Out));
        Assert.Equal("done", JsonRead.Str(Result()["status"]));
    }

    [Fact]
    public void CommandRunsTheCommandsInTheWorktreeAndStopsAtAFailure()
    {
        WorktreeCommands.CheckoutWait = 0; // a folder without git here: no checkout to wait for
        var wt = Path.Combine(Project.Root, ".claude", "worktrees", "a");
        Directory.CreateDirectory(wt);
        string[] cmds = [WriteFile("one.txt", "1"), "exit 3", WriteFile("three.txt", "3")];
        Config(cmds);
        Assert.Equal(1, WorktreeCommands.SetupWorktree("a", wt, Project.Root, Out));
        Assert.True(File.Exists(Path.Combine(wt, "one.txt"))); // run in the worktree folder
        Assert.False(File.Exists(Path.Combine(wt, "three.txt"))); // no further after a failure
        var res = Result();
        Assert.Equal(("failed", 3L, 3L), (JsonRead.Str(res["status"]), JsonRead.Int(res["code"]), JsonRead.Int(res["commands"])));
        Assert.Equal("exit 3", JsonRead.Str(res["command"]));
        Config(cmds[0]);
        Assert.Equal(0, WorktreeCommands.SetupWorktree("a", wt, Project.Root, Out));
        Assert.Equal("done", JsonRead.Str(Result()["status"]));
        Assert.Contains("подготовка рабочей копии: done", Out.ToString(), StringComparison.Ordinal);
    }
}

/// <summary><see cref="WorktreeCommands.RunCommands"/>: on Windows in PowerShell, with the real exit code.</summary>
public sealed class RunCommandsTests : CommandTests
{
    private (JsonObject Result, string Log) RunQuiet(IReadOnlyList<string> cmds, IReadOnlyDictionary<string, string>? env = null)
    {
        var dir = Directory.CreateTempSubdirectory("aiflow-test-");
        try
        {
            using var log = new StringWriter();
            return (WorktreeCommands.RunCommands(cmds, dir.FullName, log, env), log.ToString());
        }
        finally
        {
            TempDirs.Delete(dir.FullName);
        }
    }

    // a command in the folder; the output of the process comes from the output file of the command
    private (JsonObject Result, string Log) RunIn(string dir, string cmd)
    {
        var outFile = Path.Combine(dir, "out", "0.log");
        var res = WorktreeCommands.RunCommands([cmd], dir, Out, outputs: [outFile]);
        return (res, File.ReadAllText(outFile));
    }

    [Fact]
    public void ExitCodeOfTheProgramAndTheCommandTextInTheLog()
    {
        var (res, log) = RunQuiet(["exit 3", "exit 0"]);
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["status"] = "failed", ["command"] = "exit 3", ["code"] = 3 }, res));
        Assert.Contains("$ exit 3" + Environment.NewLine, log, StringComparison.Ordinal);
        Assert.Single(log.Split(" $ ").Skip(1)); // after a failure the next one does not run
        Assert.Empty(RunQuiet(["exit 0"]).Result);
    }

    [SkippableFact]
    public void WithoutPowerShellTheCommandRunsInCmd()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "cmd.exe is the system shell of Windows");
        var empty = Directory.CreateTempSubdirectory("aiflow-test-");
        try
        {
            // a PATH without pwsh and powershell.exe: the system shell runs the command
            var (res, _) = RunQuiet(["exit 3"], new Dictionary<string, string> { ["PATH"] = empty.FullName });
            Assert.True(JsonNode.DeepEquals(new JsonObject { ["status"] = "failed", ["command"] = "exit 3", ["code"] = 3 }, res));
        }
        finally
        {
            TempDirs.Delete(empty.FullName);
        }
    }

    [Fact]
    public void OutputGoesToTheFileOfTheCommand()
    {
        var dir = Directory.CreateTempSubdirectory("aiflow-test-");
        try
        {
            var (res, log) = RunIn(dir.FullName, OutAndErr("second", "err"));
            Assert.Empty(res);
            Assert.Contains("second", log, StringComparison.Ordinal);
            Assert.Contains("err", log, StringComparison.Ordinal);
        }
        finally
        {
            TempDirs.Delete(dir.FullName);
        }
    }

    [SkippableFact]
    public void PowershellOnWindows()
    {
        Skip.IfNot(Windows, "Windows: the commands go to PowerShell");
        Assert.Contains(Path.GetFileNameWithoutExtension(WorktreeCommands.Powershell() ?? string.Empty).ToLowerInvariant(),
            new[] { "pwsh", "powershell" });
        // a failed cmdlet without a program code is 1, not 0
        Assert.Equal(1, JsonRead.Int(RunQuiet([@"Get-Item -LiteralPath 'Z:\no\such\aiflow-file' -ErrorAction Continue"]).Result["code"]));
        // a successful program after a failed one in the same line: the result is the last one's
        Assert.Empty(RunQuiet(["cmd /c exit 5; cmd /c exit 0"]).Result);
        // a failed program and a successful cmdlet after it: the code of the program, not a success
        Assert.Equal(5, JsonRead.Int(RunQuiet(["cmd /c exit 5; Write-Output ok"]).Result["code"]));
    }

    [SkippableFact]
    public void PowershellIsNotFoundInAnEnvironmentWithoutPath()
    {
        Skip.IfNot(Windows, "Windows: the commands go to PowerShell");
        Assert.Null(WorktreeCommands.Powershell(new Dictionary<string, string>()));
    }

    [SkippableFact]
    public void CmdCommandThatPowershellCannotParseRunsInCmd()
    {
        Skip.IfNot(Windows, "Windows: a cmd.exe command runs in cmd.exe");
        var dir = Directory.CreateTempSubdirectory("aiflow-test-");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir.FullName, "y"));
            var probe = ProcessRunner.Start(["cmd", "/c", "mklink", "/J", Path.Combine(dir.FullName, "probe"), Path.Combine(dir.FullName, "y")]);
            Skip.If(probe.ExitCode != 0, "a junction cannot be made here");
            const string cmd = "if not exist x mklink /J x y";
            var (res, log) = RunIn(dir.FullName, cmd);
            Assert.True(res.Count == 0, log);
            Assert.True(Directory.Exists(Path.Combine(dir.FullName, "x")));
            Assert.Contains("cmd.exe", log, StringComparison.Ordinal);
            Assert.Empty(RunIn(dir.FullName, cmd).Result); // the folder x is there already: the command does nothing
        }
        finally
        {
            TempDirs.Delete(dir.FullName);
        }
    }

    [SkippableFact]
    public void CommandThatBothShellsRejectFailsWithTheErrorInTheLog()
    {
        Skip.IfNot(Windows, "Windows: PowerShell and cmd.exe");
        var dir = Directory.CreateTempSubdirectory("aiflow-test-");
        try
        {
            var (res, log) = RunIn(dir.FullName, "if (");
            Assert.Equal("failed", JsonRead.Str(res["status"]));
            Assert.NotEqual(0, JsonRead.Int(res["code"]));
            Assert.Contains("cmd.exe", log, StringComparison.Ordinal);
            // beside the note there is the error text of cmd (in the language of Windows). The two come through two
            // streams in any order, also into one line
            var note = Lang.L("PowerShell не разбирает команду; запускаю её в cmd.exe",
                "PowerShell cannot parse the command; running it in cmd.exe");
            Assert.Contains(note, log, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(log.Replace(note, string.Empty, StringComparison.Ordinal)), log);
        }
        finally
        {
            TempDirs.Delete(dir.FullName);
        }
    }

    [SkippableFact]
    public void NoAnsiCodesInTheLog()
    {
        Skip.IfNot(Windows, "Windows: PowerShell");
        var dir = Directory.CreateTempSubdirectory("aiflow-test-");
        try
        {
            foreach (var cmd in new[] { @"Get-Item -LiteralPath 'Z:\no\such\aiflow-file'", "if not exist x mklink /J x y" })
            {
                Assert.DoesNotContain("\u001b[", RunIn(dir.FullName, cmd).Log, StringComparison.Ordinal);
            }
        }
        finally
        {
            TempDirs.Delete(dir.FullName);
        }
    }

    [SkippableFact]
    public void ProgramIsFoundWithALongRepeatedPath()
    {
        // so it was: the PATH of the service grew to 14 thousand characters of repeats, and a program was not found
        Skip.IfNot(Windows, "Windows: cmd.exe did not find programs in a long PATH");
        var git = ProcessRunner.Which("git");
        Skip.If(git is null, "no git");
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            env[(string)e.Key] = (string?)e.Value ?? string.Empty;
        }

        var path = env["PATH"];
        env["PATH"] = string.Join(Path.PathSeparator, [Path.GetDirectoryName(git)!, .. Enumerable.Repeat(path, 15)]);
        Assert.Empty(RunQuiet(["git --version"], env).Result);
    }
}

/// <summary><c>aiflow after-merge</c>.</summary>
public sealed class AfterMergeCommandTests : CommandTests
{
    private string Root => Project.Root;

    private string ResultPath => Path.Combine(Root, ".aiflow", "t1", "after_merge.json");

    private void Config(params string[] cmds) =>
        AiflowJson.Write(Path.Combine(Root, ".aiflow", "config.json"),
            new JsonObject { ["after_merge"] = new JsonArray([.. cmds.Select(c => JsonValue.Create(c))]) });

    private void Merged(JsonArray scripts) =>
        AiflowJson.Write(Path.Combine(Root, ".aiflow", "t1", "task.json"),
            new JsonObject { ["id"] = "t1", ["state"] = "merged", ["after_merge"] = new JsonObject { ["scripts"] = scripts.DeepClone() } });

    private static List<(string?, long?)> Rows(JsonObject res) =>
        [.. ((JsonArray)res["scripts"]!).Select(s => (JsonRead.AsString(s!["status"]), JsonRead.Int(s["code"])))];

    [Fact]
    public void RunsInTheProjectWithTheTaskInEnv()
    {
        var output = Path.Combine(Root, "out.txt");
        var cmd = Windows
            ? $"Set-Content -LiteralPath '{output}' -Value ($env:AIFLOW_TASK + (Get-Location).Path) -NoNewline"
            : $"printf '%s%s' \"$AIFLOW_TASK\" \"$(pwd)\" > '{output}'";
        Config(cmd);
        Assert.Equal(0, WorktreeCommands.AfterMerge("t1", 0, Root, Out));
        var text = File.ReadAllText(output);
        Assert.StartsWith("t1", text, StringComparison.Ordinal);
        Assert.True(RealPath.Same(text[2..].Trim(), Root), text);
        Assert.Equal("done", JsonRead.Str(Json(ResultPath)["status"]));
        Config("exit 3");
        Assert.Equal(1, WorktreeCommands.AfterMerge("t1", 0, Root, Out));
        var res = Json(ResultPath);
        Assert.Equal(("failed", "exit 3", 3L), (JsonRead.Str(res["status"]), JsonRead.Str(res["command"]), JsonRead.Int(res["code"])));
    }

    [Fact]
    public void ResultPerScriptAndFrom()
    {
        const string ok = "exit 0";
        const string bad = "exit 4";
        Config(ok, bad, ok);
        Assert.Equal(1, WorktreeCommands.AfterMerge("t1", 0, Root, Out));
        var scripts = (JsonArray)Json(ResultPath)["scripts"]!;
        Assert.Equal([("ok", 0L), ("fail", 4L), ("skip", null)], Rows(Json(ResultPath)));
        // a rerun from script 1: script 0 does not run and keeps its result
        const string fix = "exit  0";
        Config(ok, fix, ok);
        scripts[1]!["cmd"] = fix;
        Merged(scripts);
        var at0 = JsonRead.Str(scripts[0]!["at"]);
        Thread.Sleep(1100); // a new run has a later time, in seconds
        Assert.Equal(0, WorktreeCommands.AfterMerge("t1", 1, Root, Out));
        var res = Json(ResultPath);
        Assert.Equal("done", JsonRead.Str(res["status"]));
        Assert.Equal(["ok", "ok", "ok"], ((JsonArray)res["scripts"]!).Select(s => JsonRead.Str(s!["status"])));
        Assert.Equal(at0, JsonRead.Str(res["scripts"]![0]!["at"])); // the script before N did not run
    }

    [Fact]
    public void OutputGoesToAFilePerCommandAndARerunRewritesOnlyItsOwn()
    {
        Config("echo first", OutAndErr("second", "err"));
        Assert.Equal(0, WorktreeCommands.AfterMerge("t1", 0, Root, Out));
        var logs = Path.Combine(Root, ".aiflow", "t1", "after_merge");
        Assert.Contains("first", File.ReadAllText(Path.Combine(logs, "0.log")), StringComparison.Ordinal);
        var second = File.ReadAllText(Path.Combine(logs, "1.log"));
        Assert.Contains("second", second, StringComparison.Ordinal);
        Assert.Contains("err", second, StringComparison.Ordinal);
        var res = Json(ResultPath);
        Assert.All((JsonArray)res["scripts"]!, s => Assert.True(JsonRead.Truthy(s!["started"])));
        File.WriteAllText(Path.Combine(logs, "0.log"), "kept");
        Merged((JsonArray)res["scripts"]!);
        Assert.Equal(0, WorktreeCommands.AfterMerge("t1", 1, Root, Out));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(logs, "0.log")));
        Assert.Contains("second", File.ReadAllText(Path.Combine(logs, "1.log")), StringComparison.Ordinal);
    }

    [Fact]
    public void FromSkipsLaterScriptsThatAreAlreadyOk()
    {
        const string ok = "exit 0";
        const string bad = "exit 4";
        // the third script would fail if it ran: it is ok already and does not run again
        Config(ok, ok, bad);
        JsonArray Prior() =>
        [
            new JsonObject { ["cmd"] = ok, ["status"] = "ok", ["code"] = 0, ["at"] = "A0" },
            new JsonObject { ["cmd"] = ok, ["status"] = "fail", ["code"] = 1, ["at"] = "A1" },
            new JsonObject { ["cmd"] = bad, ["status"] = "ok", ["code"] = 0, ["at"] = "A2" },
        ];
        Merged(Prior());
        Assert.Equal(0, WorktreeCommands.AfterMerge("t1", 1, Root, Out));
        var res = Json(ResultPath);
        Assert.Equal("done", JsonRead.Str(res["status"]));
        Assert.Equal([("ok", "A0"), ("ok", null), ("ok", "A2")],
            ((JsonArray)res["scripts"]!).Select(s => (JsonRead.Str(s!["status"]), JsonRead.Str(s["at"]) is "A0" or "A2" ? JsonRead.Str(s["at"]) : null)));
        // the same rule in a rerun from the panel
        var (why, am) = Core.AfterMerge.AfterMergeRerun(
            new JsonObject { ["state"] = "merged", ["after_merge"] = new JsonObject { ["status"] = "failed", ["scripts"] = Prior() } },
            [ok, ok, bad], JsonValue.Create(1));
        Assert.Equal(string.Empty, why);
        Assert.Equal(["ok", "wait", "ok"], ((JsonArray)am["scripts"]!).Select(s => JsonRead.Str(s!["status"])));
    }
}
