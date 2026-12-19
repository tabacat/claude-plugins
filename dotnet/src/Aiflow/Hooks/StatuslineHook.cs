using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Hooks;

/// <summary>
/// <c>aiflow hook statusline</c>: the statusLine command of the queue sessions (<c>--settings</c> of
/// <see cref="Tools.ClaudeEnv.SessionSettings"/>). Claude Code gives the statusline its JSON on stdin; with
/// <c>rate_limits</c> (a Pro, Max or Ultra subscription, after the first answer) the hook writes
/// <c>&lt;home&gt;/limits/claude.json</c> = <c>{captured_at, rate_limits}</c>, which the service reads. A session that
/// already had an answer (<c>cost.total_api_duration_ms</c> &gt; 0) but no <c>rate_limits</c> leaves the marker
/// <c>{captured_at, rate_limits: null}</c> (no subscription), never over real data. Then the user's own statusLine
/// command runs with the same input and its output is printed, so the line looks as it did. Exit code: always 0.
/// </summary>
public static partial class StatuslineHook
{
    /// <summary>How long the user's statusLine command may run.</summary>
    public const int CommandTimeoutSeconds = 10;

    /// <summary>Runs a shell command in a folder with the given stdin; → its stdout.</summary>
    public delegate string RunCommand(string command, string cwd, string input);

    [GeneratedRegex(@"\baiflow(?:\.exe)?[""']?\s+hook\s+statusline\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Self();

    /// <summary>The hook: the snapshot, then the user's statusLine.</summary>
    public static int Run(Stream stdin, TextWriter stdout, CliSeams seams, RunCommand? run = null)
    {
        byte[] input;
        try
        {
            using var buffer = new MemoryStream();
            stdin.CopyTo(buffer);
            input = buffer.ToArray();
        }
        catch (Exception e) when (SearchGuard.IsReadError(e))
        {
            return 0;
        }

        var text = HookIO.Utf8Text(input);
        var data = PyJson.TryParse(text, out var node) ? node as JsonObject : null;
        try
        {
            if (data is not null)
            {
                Record(data, AiflowPaths.Home(), seams.Time);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the statusline must show even when the snapshot cannot be written
        }

        try
        {
            var cwd = Py.AsString(data?["workspace"]?["current_dir"]) is { Length: > 0 } dir ? dir
                : Py.AsString(data?["cwd"]) is { Length: > 0 } c ? c : seams.CurrentDirectory();
            if (UserCommand(cwd, seams.Environment) is { } command)
            {
                var output = (run ?? Shell)(command, cwd, text);
                stdout.Write(output);
                stdout.Flush();
            }
        }
        catch (Exception)
        {
            // the user's command failed: an empty statusline, never a broken session
        }

        return 0;
    }

    /// <summary>Writes the snapshot or the marker of the statusline input <paramref name="data"/>.</summary>
    public static void Record(JsonObject data, string home, TimeProvider clock)
    {
        var path = Path.Combine(home, "limits", "claude.json");
        if (data["rate_limits"] is JsonObject limits)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PyJson.Write(path, new JsonObject { ["captured_at"] = Time.Iso(clock), ["rate_limits"] = limits.DeepClone() });
            return;
        }

        var answered = data["cost"]?["total_api_duration_ms"] is JsonValue ms && ms.TryGetValue<double>(out var d) && d > 0;
        if (!answered)
        {
            return;
        }

        // a marker only over nothing or over another marker: a session without a subscription must not hide real data
        if (File.Exists(path) && (PyJson.Read(path) as JsonObject)?["rate_limits"] is not null)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        PyJson.Write(path, new JsonObject { ["captured_at"] = Time.Iso(clock), ["rate_limits"] = null });
    }

    /// <summary>
    /// The user's statusLine command: the first of <c>&lt;cwd&gt;/.claude/settings.local.json</c>,
    /// <c>&lt;cwd&gt;/.claude/settings.json</c> and <c>&lt;CLAUDE_CONFIG_DIR or ~/.claude&gt;/settings.json</c> that has
    /// one; this hook itself is skipped. Null: none.
    /// </summary>
    public static string? UserCommand(string cwd, Func<string, string?> env)
    {
        var config = env("CLAUDE_CONFIG_DIR") is { Length: > 0 } c
            ? c
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        string[] files =
        [
            Path.Combine(cwd, ".claude", "settings.local.json"),
            Path.Combine(cwd, ".claude", "settings.json"),
            Path.Combine(config, "settings.json"),
        ];
        foreach (var file in files)
        {
            JsonNode? settings;
            try
            {
                settings = File.Exists(file) ? PyJson.Read(file) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                continue;
            }

            if (Py.AsString(settings?["statusLine"]?["command"]) is { } command && command.Trim().Length > 0
                && !Self().IsMatch(command))
            {
                return command;
            }
        }

        return null;
    }

    // the shell of Claude Code: bash where there is one (Git Bash on Windows), else cmd or sh
    private static string Shell(string command, string cwd, string input)
    {
        string[] cmd = OperatingSystem.IsWindows()
            ? ProcessRunner.Which("bash") is { } bash ? [bash, "-c", command] : ["cmd.exe", "/d", "/s", "/c", command]
            : ["/bin/sh", "-c", command];
        var result = ProcessRunner.Start(cmd, Directory.Exists(cwd) ? cwd : null, CommandTimeoutSeconds, input: input);
        return result.Stdout;
    }
}
