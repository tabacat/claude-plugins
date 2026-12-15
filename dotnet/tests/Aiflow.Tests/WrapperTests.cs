using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>
/// The wrappers of the plugin run for real: <c>lib/engine.sh</c> behind <c>bin/aiflow</c> and the hooks,
/// <c>lib/engine.cmd</c> behind <c>bin/aiflow.cmd</c>. A fake plugin cache with two installs (<see cref="Old"/> older
/// than <see cref="New"/> by the time of its <c>plugin.json</c>) in a temporary folder, an empty <c>AIFLOW_HOME</c> and
/// fake releases <c>build-&lt;sha&gt;</c> as local files: <c>AIFLOW_RELEASE_URL</c> is a <c>file:</c> URL that curl
/// reads. The fake .NET build: on Linux a sh script that prints its arguments, its plugin root and its stdin; on Windows
/// a copy of <c>findstr.exe</c> (a script cannot be <c>aiflow.exe</c>): <c>aiflow /v zzz</c> prints its stdin.
/// Every scenario here runs through each wrapper that has it: <see cref="ShWrapperTests"/> and <see cref="CmdWrapperTests"/>.
/// </summary>
public abstract class WrapperCase : IDisposable
{
    protected const string Old = "0123456789ab";
    protected const string New = "abcdef012345";
    protected const string Stdin = "hello-stdin\n";

    protected const string PythonRemoved = "aiflow: the Python engine was removed: drop the engine setting (AIFLOW_ENGINE, "
        + "\"engine\" in ~/.aiflow/config.json); to go back to it, install the previous plugin version\n";

    protected const string PythonRemovedRu = "aiflow: движок Python удалён: уберите настройку движка (AIFLOW_ENGINE, "
        + "\"engine\" в ~/.aiflow/config.json); чтобы вернуться к нему, поставьте предыдущую версию плагина\n";

    protected static readonly bool Windows = OperatingSystem.IsWindows();
    protected static readonly string Exe = Windows ? "aiflow.exe" : "aiflow";

    /// <summary>The arguments the fake build answers with its stdin: findstr prints the lines without "zzz".</summary>
    protected static readonly string[] Args = Windows ? ["/v", "zzz"] : ["a1", "b2"];

    /// <summary>The platform of the release, as <c>_af_rid</c> of <c>engine.sh</c>; null: no release (macOS).</summary>
    protected static readonly string? Rid = Windows ? "win-x64"
        : !OperatingSystem.IsLinux() ? null
        : RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "linux-x64",
            Architecture.Arm64 => "linux-arm64",
            _ => null,
        };

    protected WrapperCase()
    {
        Tmp = Directory.CreateTempSubdirectory("aiflow-wrap-").FullName;
        Cache = Path.Combine(Tmp, "claude", "plugins", "cache", "m", "aiflow");
        Home = Directory.CreateDirectory(Path.Combine(Tmp, "home")).FullName;
        Releases = Directory.CreateDirectory(Path.Combine(Tmp, "releases")).FullName;
        Cwd = Directory.CreateDirectory(Path.Combine(Tmp, "cwd")).FullName;
        OldRoot = Install(Path.Combine(Cache, Old), DateTime.UtcNow.AddSeconds(-1000));
        NewRoot = Install(Path.Combine(Cache, New), DateTime.UtcNow);
    }

    protected static string Asset => Windows ? $"aiflow-{Rid}.zip" : $"aiflow-{Rid}.tar.gz";

    protected string Tmp { get; }

    protected string Cache { get; }

    protected string Home { get; }

    protected string Releases { get; }

    protected string Cwd { get; }

    protected string OldRoot { get; }

    protected string NewRoot { get; }

    protected string ReleaseUrl => new Uri(Releases).AbsoluteUri;

    [SkippableFact]
    public void Download_is_checked_and_the_binary_runs_without_a_second_download()
    {
        Ready();
        Publish(New);

        AssertDotnet(Cli(NewRoot, Args));
        Assert.True(File.Exists(Installed(New)));
        Assert.Empty(Leftovers());

        Directory.Delete(Releases, true);
        AssertDotnet(Cli(NewRoot, Args));
    }

    [SkippableFact]
    public void Exit_code_of_the_binary_passes_through()
    {
        Ready();
        Publish(New);

        // findstr finds no line without "zzz": 1; the script exits 3 on "fail"
        var r = Cli(NewRoot, Windows ? ["/v", "zzz"] : ["fail"], stdin: "zzz\n");

        Assert.Equal(Windows ? 1 : 3, r.Code);
    }

    [SkippableFact]
    public void Wrong_checksum_is_refused_and_the_next_try_waits_ten_minutes()
    {
        Ready();
        Publish(New, goodSum: false);
        var mark = Path.Combine(Home, "bin", New + ".failed");

        var r = Cli(NewRoot, ["status"]);
        Assert.Equal((127, string.Empty), (r.Code, r.Out));
        Assert.Contains($"aiflow: checksum mismatch for {Asset}\n", r.Err, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Home, "bin", New)));
        Assert.True(File.Exists(mark));
        Assert.Empty(Leftovers());

        // a good release now, but the last try was less than 10 minutes ago: no download
        Publish(New);
        r = Cli(NewRoot, ["status"]);
        Assert.Equal(127, r.Code);
        Assert.Contains($"aiflow: no .NET binary for {New}\n", r.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(Installed(New)));

        File.SetLastWriteTimeUtc(mark, DateTime.UtcNow.AddMinutes(-11));
        AssertDotnet(Cli(NewRoot, Args));
        Assert.False(File.Exists(mark));
    }

    [SkippableFact]
    public void Missing_asset_is_a_failed_download()
    {
        Ready();
        Publish(New, asset: false);

        var r = Cli(NewRoot, ["status"]);

        Assert.Equal((127, string.Empty), (r.Code, r.Out));
        Assert.Contains($"aiflow: download failed {ReleaseUrl}/build-{New}/{Asset}\n", r.Err, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Home, "bin", New)));
        Assert.Empty(Leftovers());
    }

    [SkippableFact]
    public void Working_copy_without_the_local_build_says_how_to_build_it()
    {
        Ready();
        var repo = Path.Combine(Tmp, "wc");
        var root = Install(Path.Combine(repo, "plugins", "aiflow"));
        Directory.CreateDirectory(Path.Combine(repo, "dotnet", "src", "Aiflow"));

        var r = Cli(root, ["status"]);
        Assert.Equal((127, string.Empty), (r.Code, r.Out));
        Assert.Contains($"dotnet publish src/Aiflow -c Release -r {Rid} -o artifacts/aiflow\n", r.Err, StringComparison.Ordinal);

        WriteBinary(Path.Combine(repo, "dotnet", "artifacts", "aiflow", Exe));
        AssertDotnet(Cli(root, Args), root);
        Assert.False(Directory.Exists(Path.Combine(Home, "bin")));
    }

    [SkippableFact]
    public void Install_folder_that_is_no_sha_has_no_release()
    {
        Ready();
        var root = Install(Path.Combine(Tmp, "claude", "plugins", "cache", "x", "aiflow", "1.2.3"));

        var r = Cli(root, ["status"]);

        Assert.Equal((127, string.Empty, "aiflow: no .NET binary for 1.2.3\n"), r);
        Assert.False(Directory.Exists(Path.Combine(Home, "bin")));
    }

    [SkippableFact]
    public void Python_setting_says_the_engine_was_removed()
    {
        Ready();
        Publish(New);

        Config("""{"engine": "python"}""");
        Assert.Equal((1, string.Empty, PythonRemoved), Cli(NewRoot, Args));
        Assert.False(Directory.Exists(Path.Combine(Home, "bin")));

        // the variable comes before the config
        Config("""{"engine": "dotnet"}""");
        Assert.Equal((1, string.Empty, PythonRemoved), Cli(NewRoot, Args, new() { ["AIFLOW_ENGINE"] = "python" }));

        Config("""{"engine": "python", "lang": "ru"}""");
        Assert.Equal((1, string.Empty, PythonRemovedRu), Cli(NewRoot, Args, new() { ["AIFLOW_LANG"] = null }));
    }

    [SkippableFact]
    public void Other_engine_values_are_ignored()
    {
        Ready();
        Publish(New);

        AssertDotnet(Cli(NewRoot, Args, new() { ["AIFLOW_ENGINE"] = "dotnet" }));
        AssertDotnet(Cli(NewRoot, Args, new() { ["AIFLOW_ENGINE"] = "java" }));
        Config("""{"engine": "java"}""");
        AssertDotnet(Cli(NewRoot, Args));
    }

    public virtual void Dispose()
    {
        try
        {
            Directory.Delete(Tmp, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>The wrapper of the command line in the install <paramref name="root"/>.</summary>
    protected abstract (int Code, string Out, string Err) Cli(
        string root, string[] args, Dictionary<string, string?>? env = null, string stdin = Stdin);

    /// <summary>Skips when this machine cannot run the wrapper; the scenarios of the class call it first.</summary>
    protected virtual void Ready() => Skip.If(Rid is null, $"no .NET release for {RuntimeInformation.OSDescription}");

    /// <summary>A copy of the plugin's <c>bin/</c> and <c>lib/</c> with a manifest, as Claude Code installs it.</summary>
    protected static string Install(string root, DateTime? time = null)
    {
        Copy(Path.Combine(RepoPaths.Plugin, "bin"), Path.Combine(root, "bin"));
        Copy(Path.Combine(RepoPaths.Plugin, "lib"), Path.Combine(root, "lib"));
        var manifest = Path.Combine(root, ".claude-plugin", "plugin.json");
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        File.WriteAllText(manifest, """{"name": "aiflow"}""");
        if (time is { } t)
        {
            File.SetLastWriteTimeUtc(manifest, t);
        }

        return root;
    }

    /// <summary>The release <c>build-&lt;sha&gt;</c>: <c>SHA256SUMS</c> and the archive with the fake build.</summary>
    protected void Publish(string sha, bool goodSum = true, bool asset = true)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Releases, $"build-{sha}")).FullName;
        var data = Archive();
        if (asset)
        {
            File.WriteAllBytes(Path.Combine(folder, Asset), data);
        }

        var digest = goodSum ? Convert.ToHexStringLower(SHA256.HashData(data)) : new string('0', 64);
        File.WriteAllText(Path.Combine(folder, "SHA256SUMS"), $"{new string('1', 64)}  aiflow-other.tar.gz\n{digest}  {Asset}\n");
    }

    protected void Config(string json) => File.WriteAllText(Path.Combine(Home, "config.json"), json);

    protected string Installed(string sha) => Path.Combine(Home, "bin", sha, Exe);

    protected void AssertDotnet((int Code, string Out, string Err) r, string? root = null)
    {
        Assert.True(r.Code == 0, r.Err);
        Assert.Equal(string.Empty, r.Err);
        Assert.Contains("hello-stdin", r.Out, StringComparison.Ordinal);
        if (!Windows)
        {
            Assert.Contains("dotnet a1 b2\n", r.Out, StringComparison.Ordinal);
            Assert.Contains($"root={Path.GetFullPath(root ?? NewRoot)}\n", r.Out, StringComparison.Ordinal);
        }
    }

    protected (int Code, string Out, string Err) Exec(
        string program, IEnumerable<string> args, Dictionary<string, string?>? env, string stdin, IEnumerable<string>? pathFirst = null)
    {
        var psi = new ProcessStartInfo(program)
        {
            WorkingDirectory = Cwd,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment.Remove("AIFLOW_ENGINE");
        psi.Environment.Remove(BuildInfo.PluginRootVariable);
        psi.Environment["AIFLOW_HOME"] = Home;
        psi.Environment["AIFLOW_LANG"] = "en";
        psi.Environment["AIFLOW_RELEASE_URL"] = ReleaseUrl;
        psi.Environment["MSYS_NO_PATHCONV"] = "1";
        psi.Environment["MSYS2_ARG_CONV_EXCL"] = "*";
        if (pathFirst is not null)
        {
            psi.Environment["PATH"] = string.Join(Path.PathSeparator, [.. pathFirst, psi.Environment["PATH"] ?? string.Empty]);
        }

        foreach (var (name, value) in env ?? [])
        {
            if (value is null)
            {
                psi.Environment.Remove(name);
            }
            else
            {
                psi.Environment[name] = value;
            }
        }

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        try
        {
            p.StandardInput.Write(stdin);
            p.StandardInput.Close();
        }
        catch (IOException)
        {
            // a fast exit may close its stdin before the write
        }

        Assert.True(p.WaitForExit(TimeSpan.FromMinutes(2)), $"{program} {string.Join(' ', args)} hangs");
        return (p.ExitCode, stdout.Result.Replace("\r\n", "\n", StringComparison.Ordinal),
            stderr.Result.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    protected static void WriteBinary(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, FakeBinary());
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101);
        }
    }

    private List<string> Leftovers() => Directory.Exists(Path.Combine(Home, "bin"))
        ? [.. Directory.GetDirectories(Path.Combine(Home, "bin"), ".tmp-*")]
        : [];

    private static byte[] FakeBinary() => Windows
        ? File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "findstr.exe"))
        : Encoding.UTF8.GetBytes("#!/bin/sh\necho \"dotnet $*\"\necho \"root=$AIFLOW_PLUGIN_ROOT\"\n[ \"$1\" = fail ] && exit 3\ncat\n");

    private static byte[] Archive()
    {
        // the writers end the archive when they are disposed: before the bytes are taken
        using var buf = new MemoryStream();
        if (Windows)
        {
            using (var zip = new ZipArchive(buf, ZipArchiveMode.Create, leaveOpen: true))
            using (var s = zip.CreateEntry(Exe).Open())
            {
                s.Write(FakeBinary());
            }
        }
        else
        {
            using (var gz = new GZipStream(buf, CompressionLevel.Fastest, leaveOpen: true))
            using (var tar = new TarWriter(gz, TarEntryFormat.Ustar, leaveOpen: true))
            {
                tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, Exe)
                {
                    Mode = (UnixFileMode)0b111_101_101,
                    DataStream = new MemoryStream(FakeBinary()),
                });
            }
        }

        return buf.ToArray();
    }

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }
    }
}

/// <summary>
/// <c>bin/aiflow</c> and the hooks through <c>lib/engine.sh</c>: on Linux its sh, on Windows the bash of Git for
/// Windows (not the one of System32, that is WSL). Adds the scenarios only the sh wrappers have: the newest install
/// and the hooks.
/// </summary>
public sealed class ShWrapperTests : WrapperCase
{
    private static readonly string? GitRoot = Windows ? FindGit() : null;

    private static readonly string[] Hooks = ["aiflow-guard", "aiflow-prompt", "aiflow-inbox"];

    [SkippableFact]
    public void Newest_install_is_taken()
    {
        Ready();
        Publish(New);
        Publish(Old);

        AssertDotnet(Cli(OldRoot, Args), NewRoot);
        Assert.True(File.Exists(Installed(New)));
        Assert.False(Directory.Exists(Path.Combine(Home, "bin", Old)));

        File.SetLastWriteTimeUtc(Path.Combine(OldRoot, ".claude-plugin", "plugin.json"), DateTime.UtcNow.AddSeconds(100));
        AssertDotnet(Cli(NewRoot, Args), OldRoot);
        Assert.True(File.Exists(Installed(Old)));
    }

    [SkippableFact]
    public void Hooks_with_nothing_to_do_exit_before_the_setting_is_read()
    {
        Ready();
        Publish(New);
        Directory.CreateDirectory(Path.Combine(Home, "guard"));
        Config("""{"engine": "python"}""");

        foreach (var hook in Hooks)
        {
            Assert.Equal((0, string.Empty, string.Empty), Sh(NewRoot, hook, [], null, """{"tool_name": "Bash"}"""));
        }

        Assert.False(Directory.Exists(Path.Combine(Home, "bin")));
    }

    [SkippableFact]
    public void Hooks_without_a_binary_read_stdin_and_exit_0()
    {
        Ready();
        HookWork();

        foreach (var hook in Hooks)
        {
            var r = Sh(NewRoot, hook, [], null, Stdin);
            Assert.True((r.Code, r.Out) == (0, string.Empty), hook + ": " + r.Err);
            Assert.StartsWith("aiflow: ", r.Err, StringComparison.Ordinal);
        }

        Assert.Equal(127, Cli(NewRoot, ["status"]).Code);
        if (!Windows)
        {
            // with the binary each hook runs its verb: findstr, the fake of Windows, cannot show that
            File.Delete(Path.Combine(Home, "bin", New + ".failed"));
            Publish(New);
            foreach (var (hook, verb) in Hooks.Zip(["search-guard", "prompt", "inbox"]))
            {
                var r = Sh(NewRoot, hook, [], null, Stdin);
                Assert.True(r.Code == 0, r.Err);
                Assert.Contains($"dotnet hook {verb}\n", r.Out, StringComparison.Ordinal);
                Assert.Contains("hello-stdin", r.Out, StringComparison.Ordinal);
            }
        }
    }

    [SkippableFact]
    public void Hooks_with_the_python_setting_exit_1()
    {
        Ready();
        HookWork();
        Config("""{"engine": "python"}""");

        foreach (var hook in Hooks)
        {
            Assert.Equal((1, string.Empty, PythonRemoved), Sh(NewRoot, hook, [], null, Stdin));
        }
    }

    protected override (int Code, string Out, string Err) Cli(
        string root, string[] args, Dictionary<string, string?>? env = null, string stdin = Stdin) =>
        Sh(root, "aiflow", args, env, stdin);

    protected override void Ready()
    {
        base.Ready();
        Skip.If(Windows && GitRoot is null, "no POSIX sh: Git for Windows is not installed");
    }

    private (int Code, string Out, string Err) Sh(
        string root, string wrapper, string[] args, Dictionary<string, string?>? env, string stdin)
    {
        var path = Path.Combine(root, "bin", wrapper).Replace('\\', '/');
        return Windows
            ? Exec(Path.Combine(GitRoot!, "usr", "bin", "bash.exe"), [path, .. args], env, stdin,
                [Path.Combine(GitRoot!, "usr", "bin"), Path.Combine(GitRoot!, "mingw64", "bin")])
            : Exec("sh", [path, .. args], env, stdin);
    }

    // what the hooks need to go past their fast exit: a task session (guard), an amendment (inbox), an aiflow project
    private void HookWork()
    {
        foreach (var folder in (string[])["guard", "inbox"])
        {
            Directory.CreateDirectory(Path.Combine(Home, folder));
            File.WriteAllText(Path.Combine(Home, folder, "t"), "x");
        }

        Directory.CreateDirectory(Path.Combine(Cwd, ".aiflow"));
        File.WriteAllText(Path.Combine(Cwd, ".aiflow", "config.json"), "{}");
    }

    private static string? FindGit()
    {
        var starts = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(d => File.Exists(Path.Combine(d, "git.exe")))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd"));
        foreach (var start in starts)
        {
            for (var d = new DirectoryInfo(start); d is not null; d = d.Parent)
            {
                if (File.Exists(Path.Combine(d.FullName, "usr", "bin", "bash.exe")))
                {
                    return d.FullName;
                }
            }
        }

        return null;
    }
}

/// <summary><c>bin/aiflow.cmd</c> through <c>lib/engine.cmd</c>, on Windows.</summary>
public sealed class CmdWrapperTests : WrapperCase
{
    protected override (int Code, string Out, string Err) Cli(
        string root, string[] args, Dictionary<string, string?>? env = null, string stdin = Stdin) =>
        Exec("cmd.exe", ["/d", "/c", Path.Combine(root, "bin", "aiflow.cmd"), .. args], env, stdin);

    protected override void Ready()
    {
        Skip.IfNot(Windows, "aiflow.cmd: Windows only");
        base.Ready();
    }
}
