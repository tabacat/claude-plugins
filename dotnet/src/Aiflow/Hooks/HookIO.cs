using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Hooks;

/// <summary>What the hooks share: string and path helpers, one-shot JSON reads, the time.</summary>
internal static class HookIO
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Reads a JSON file once, without the retries of <see cref="AiflowJson.Read"/>: a hook answers at once. Throws on
    /// a missing or unreadable file, bytes that are not UTF-8, a BOM, bad JSON.
    /// </summary>
    public static JsonNode? ReadJson(string path) => ParseText(StrictUtf8.GetString(AiflowJson.ReadShared(path)));

    /// <summary>The JSON of a text; a leading BOM is an error.</summary>
    public static JsonNode? ParseText(string text)
    {
        if (text.StartsWith('﻿'))
        {
            throw new JsonException("Unexpected UTF-8 BOM");
        }

        return AiflowJson.Parse(text);
    }

    /// <summary>Strict UTF-8 text of bytes (<see cref="DecoderFallbackException"/> on bad bytes).</summary>
    public static string Utf8Text(byte[] bytes) => StrictUtf8.GetString(bytes);

    /// <summary>The value of a key; null without the key or without an object.</summary>
    public static JsonNode? Get(JsonObject? obj, string key) => obj is not null && obj.TryGetPropertyValue(key, out var v) ? v : null;

    /// <summary>
    /// The value of a key as text; <paramref name="fallback"/> when it is not <see cref="JsonRead.Truthy"/>.
    /// </summary>
    public static string StrOr(JsonObject? obj, string key, string fallback = "")
    {
        var v = Get(obj, key);
        return JsonRead.Truthy(v) ? JsonRead.Str(v) : fallback;
    }

    /// <summary>White space; the separators U+001C to U+001F count too.</summary>
    public static bool IsSpace(char c) => char.IsWhiteSpace(c) || c is >= '\u001c' and <= '\u001f';

    /// <summary>The text without the white space (<see cref="IsSpace"/>) at both ends.</summary>
    public static string Strip(string s)
    {
        var start = 0;
        var end = s.Length;
        while (start < end && IsSpace(s[start]))
        {
            start++;
        }

        while (end > start && IsSpace(s[end - 1]))
        {
            end--;
        }

        return s[start..end];
    }

    /// <summary>The words between runs of white space (<see cref="IsSpace"/>); no empty words.</summary>
    public static List<string> SplitWords(string s)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        foreach (var c in s)
        {
            if (IsSpace(c))
            {
                if (current.Length > 0)
                {
                    words.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words;
    }

    /// <summary>The time now in UTC, to the second: <c>2026-01-31T12:00:00+00:00</c>.</summary>
    public static string UtcStamp(TimeProvider time) =>
        time.GetUtcNow().ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'+00:00'", CultureInfo.InvariantCulture);

    /// <summary>
    /// Joins two paths: a fully qualified <paramref name="b"/> wins; on Windows a <paramref name="b"/> that starts at
    /// the root keeps the drive of <paramref name="a"/>.
    /// </summary>
    public static string Join(string a, string b)
    {
        if (Path.IsPathFullyQualified(b))
        {
            return b;
        }

        if (OperatingSystem.IsWindows() && b.Length > 0 && b[0] is '/' or '\\')
        {
            var drive = Path.GetPathRoot(a) ?? string.Empty;
            drive = drive.TrimEnd('\\', '/');
            return drive + b;
        }

        return Path.Combine(a, b);
    }

    /// <summary>
    /// The path without <c>.</c>, <c>..</c> and repeated separators; on Windows <c>/</c> becomes <c>\</c>. An empty
    /// path is <c>.</c>.
    /// </summary>
    public static string NormPath(string p)
    {
        if (p.Length == 0)
        {
            return ".";
        }

        var sep = OperatingSystem.IsWindows() ? '\\' : '/';
        if (OperatingSystem.IsWindows())
        {
            p = p.Replace('/', '\\');
        }

        var prefix = Path.GetPathRoot(p) ?? string.Empty;
        var absolute = prefix.Length > 0 && prefix[^1] == sep;
        var parts = new List<string>();
        foreach (var part in p[prefix.Length..].Split(sep))
        {
            if (part.Length == 0 || part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count > 0 && parts[^1] != "..")
                {
                    parts.RemoveAt(parts.Count - 1);
                }
                else if (!absolute)
                {
                    parts.Add(part);
                }

                continue;
            }

            parts.Add(part);
        }

        var result = prefix + string.Join(sep, parts);
        return result.Length == 0 ? "." : result;
    }
}
