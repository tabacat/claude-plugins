using System.Collections.Concurrent;
using System.Security.Cryptography;
using Aiflow.Core;

namespace Aiflow.Tools.Holder;

/// <summary>
/// The program <c>aiflow-holder</c> that holds a session (<see cref="Sessions.HolderCli"/>). A session runs it from a
/// copy under <c>&lt;home&gt;/holder/&lt;key&gt;/</c>, never from the app folder: an update replaces the app folder while
/// holders still run, and a running program cannot be replaced on Windows. The key is the app version; a development
/// build (and a program named by <see cref="Variable"/>) adds a hash of the file, so a rebuilt holder gets a new copy.
/// </summary>
public static class HolderInstall
{
    /// <summary>The variable that names the holder program (a file, or a folder with it) instead of the app folder.</summary>
    public const string Variable = "AIFLOW_HOLDER";

    private static readonly ConcurrentDictionary<(string Path, long Length, DateTime Written), string> Hashes = new();

    /// <summary>The file name of the program.</summary>
    public static string ExeName => OperatingSystem.IsWindows() ? "aiflow-holder.exe" : "aiflow-holder";

    /// <summary>The program the app ships: <see cref="Variable"/>, else <c>holder/</c> beside the app.</summary>
    public static string Source()
    {
        var named = Environment.GetEnvironmentVariable(Variable);
        if (!string.IsNullOrWhiteSpace(named))
        {
            return Directory.Exists(named) ? Path.Combine(named, ExeName) : named;
        }

        return Path.Combine(AppContext.BaseDirectory, "holder", ExeName);
    }

    /// <summary>
    /// The copy of the program for <paramref name="home"/>, made when it is missing; the error when the app has no holder
    /// or the copy cannot be written.
    /// </summary>
    public static (string? Path, string? Error) Ensure(string home, string? source = null, string? version = null)
    {
        var named = source is null && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable));
        source ??= Source();
        if (!File.Exists(source))
        {
            return (null, Lang.L(
                $"нет программы aiflow-holder ({source}): переустановите aiflow или задайте {Variable}",
                $"the aiflow-holder program is missing ({source}): reinstall aiflow or set {Variable}"));
        }

        try
        {
            var key = Key(source, version ?? BuildInfo.Current, named);
            var target = Path.Combine(home, "holder", key, ExeName);
            var info = new FileInfo(source);
            if (File.Exists(target) && new FileInfo(target).Length == info.Length)
            {
                return (target, null);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var tmp = $"{target}.{Environment.ProcessId}.tmp";
            File.Copy(source, tmp, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            try
            {
                File.Move(tmp, target, overwrite: true);
            }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && File.Exists(target))
            {
                File.Delete(tmp); // a running holder holds the copy that another process made a moment ago: it is as good
            }

            return (target, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, Lang.L("не удалось скопировать aiflow-holder: ", "could not copy aiflow-holder: ") + e.Message);
        }
    }

    /// <summary>The folder name of the copy: the version, with a hash of the file for a development build.</summary>
    public static string Key(string source, string version, bool named = false)
    {
        if (!named && !BuildInfo.IsDevVersion(version))
        {
            return version;
        }

        var info = new FileInfo(source);
        var hash = Hashes.GetOrAdd((info.FullName, info.Length, info.LastWriteTimeUtc), k =>
        {
            using var stream = File.OpenRead(k.Path);
            return Convert.ToHexStringLower(SHA256.HashData(stream))[..12];
        });
        return $"{version}-{hash}";
    }
}
