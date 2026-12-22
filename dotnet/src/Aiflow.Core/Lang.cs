using System.Text.Json;

namespace Aiflow.Core;

/// <summary>The language of the panel, notifications, queue events and CLI output: <c>en</c> or <c>ru</c>.</summary>
public static class Lang
{
    public const string English = "en";
    public const string Russian = "ru";

    /// <summary>The languages.</summary>
    public static readonly IReadOnlyList<string> All = [English, Russian];

    private static readonly Lock Gate = new();
    private static Cached? _cache;

    /// <summary>
    /// <c>AIFLOW_LANG</c> overrides; otherwise <c>"lang"</c> in <c>~/.aiflow/config.json</c>; English by default.
    /// The file is re-read only when its time or size changes, so the call is cheap.
    /// </summary>
    public static string Current
    {
        get
        {
            var env = (Environment.GetEnvironmentVariable("AIFLOW_LANG") ?? string.Empty).Trim().ToLowerInvariant();
            if (All.Contains(env))
            {
                return env;
            }

            var path = Path.Combine(AiflowPaths.Home(), "config.json");
            long ticks;
            long size;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    return English;
                }

                ticks = info.LastWriteTimeUtc.Ticks;
                size = info.Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return English;
            }

            // Time and size of the file: a change from another process is seen on the next call. Within this process
            // the setting is changed through Forget(): on some file systems two writes in one tick have one time.
            lock (Gate)
            {
                if (_cache is { } c && c.Path == path && c.Ticks == ticks && c.Size == size)
                {
                    return c.Value;
                }

                var value = ReadSetting(path);
                _cache = new Cached(path, ticks, size, All.Contains(value) ? value : English);
                return _cache.Value;
            }
        }
    }

    /// <summary>Drops the cached language after writing the setting.</summary>
    public static void Forget()
    {
        lock (Gate)
        {
            _cache = null;
        }
    }

    /// <summary>
    /// The text in the interface language. Both versions sit side by side at the call site:
    /// <c>L($"план готов — PR #{n}", $"plan ready — PR #{n}")</c>.
    /// </summary>
    public static string L(string ru, string en) => Current == English ? en : ru;

    private static string ReadSetting(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Null)
            {
                return string.Empty;
            }

            // Anything but an object with "lang" means English.
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("lang", out var lang))
            {
                return string.Empty;
            }

            return lang.ValueKind == JsonValueKind.String ? lang.GetString()!.ToLowerInvariant() : string.Empty;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return string.Empty;
        }
    }

    private sealed record Cached(string Path, long Ticks, long Size, string Value);
}
