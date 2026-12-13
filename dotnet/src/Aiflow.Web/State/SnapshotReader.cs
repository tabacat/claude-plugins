using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aiflow.Server.Commands;

namespace Aiflow.Server.State;

/// <summary>A valid snapshot of a node: its <c>seq</c>, the JSON as sent and the plugin version, if any.</summary>
public sealed record ParsedSnapshot(long Seq, string Json, string? PluginVersion);

/// <summary>Reads the body of <c>PUT /node/v1/state</c>: optional gzip, 10 MB before and after decompression, validation.</summary>
public static partial class SnapshotReader
{
    public const int MaxBytes = 10 * 1024 * 1024;

    public const int MaxPluginVersionLength = 64;

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    public static partial Regex ProjectKey();

    public static async Task<(ParsedSnapshot? Snapshot, BodyError? Error)> ReadAsync(HttpContext context)
    {
        var encoding = context.Request.Headers.ContentEncoding.ToString().Trim();
        var gzip = encoding.Equals("gzip", StringComparison.OrdinalIgnoreCase);
        if (!gzip && encoding.Length > 0 && !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
        {
            return (null, new BodyError(
                StatusCodes.Status415UnsupportedMediaType, "unsupported_encoding", "Content-Encoding must be gzip or absent."));
        }

        if (context.Request.ContentLength > MaxBytes)
        {
            return (null, BodyError.TooLarge(MaxBytes));
        }

        var ct = context.RequestAborted;
        var bytes = await BodyReader.ReadLimitedAsync(context.Request.Body, MaxBytes, ct);
        if (bytes is null)
        {
            return (null, BodyError.TooLarge(MaxBytes));
        }

        if (gzip)
        {
            try
            {
                using var compressed = new MemoryStream(bytes);
                await using var unzip = new GZipStream(compressed, CompressionMode.Decompress);
                bytes = await BodyReader.ReadLimitedAsync(unzip, MaxBytes, ct);
            }
            catch (InvalidDataException)
            {
                return (null, BodyError.BadRequest("The body is not valid gzip."));
            }

            if (bytes is null)
            {
                return (null, BodyError.TooLarge(MaxBytes));
            }
        }

        var (root, error) = BodyReader.ParseObject(bytes);
        if (error is not null)
        {
            return (null, error);
        }

        if (!root.TryGetProperty("seq", out var seqElement)
            || seqElement.ValueKind != JsonValueKind.Number
            || !seqElement.TryGetInt64(out var seq)
            || seq < 0)
        {
            return (null, BodyError.BadRequest("seq must be an integer >= 0."));
        }

        if (!root.TryGetProperty("projects", out var projects) || projects.ValueKind != JsonValueKind.Array)
        {
            return (null, BodyError.BadRequest("projects must be an array."));
        }

        foreach (var project in projects.EnumerateArray())
        {
            if (project.ValueKind != JsonValueKind.Object
                || !project.TryGetProperty("key", out var key)
                || key.ValueKind != JsonValueKind.String
                || !ProjectKey().IsMatch(key.GetString()!))
            {
                return (null, BodyError.BadRequest("Each project must be an object with key matching ^[A-Za-z0-9_-]{1,64}$."));
            }
        }

        string? pluginVersion = null;
        if (root.TryGetProperty("plugin_version", out var version)
            && version.ValueKind == JsonValueKind.String
            && version.GetString() is { Length: > 0 and <= MaxPluginVersionLength } text)
        {
            pluginVersion = text;
        }

        return (new ParsedSnapshot(seq, Encoding.UTF8.GetString(bytes), pluginVersion), null);
    }

    /// <summary>The project keys of a stored snapshot.</summary>
    public static IEnumerable<string> ProjectKeys(string json)
    {
        using var document = JsonDocument.Parse(json);
        var keys = new List<string>();
        if (document.RootElement.TryGetProperty("projects", out var projects) && projects.ValueKind == JsonValueKind.Array)
        {
            foreach (var project in projects.EnumerateArray())
            {
                if (project.ValueKind == JsonValueKind.Object
                    && project.TryGetProperty("key", out var key)
                    && key.ValueKind == JsonValueKind.String)
                {
                    keys.Add(key.GetString()!);
                }
            }
        }

        return keys;
    }
}
