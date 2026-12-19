using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Server.Modes;

/// <summary>The cap of <c>panel-console.log</c>; register one in the services to change the default (tests).</summary>
public sealed record PanelLogOptions(long MaxBytes);

/// <summary>
/// <c>POST /api/panel-log</c> of the local panel: the console events of the page, one JSON object per line in
/// <c>&lt;aiflow home&gt;/panel-console.log</c>. Same panel token as the other routes (checked by the middleware of
/// <see cref="LocalAuth"/> for every POST). At the cap the file becomes <c>panel-console.log.1</c>.
/// </summary>
public static class PanelLogRoutes
{
    public const string FileName = "panel-console.log";

    public const long DefaultMaxBytes = 2 * 1024 * 1024;

    private const int MaxLines = 200;

    private const int MaxBody = 256 * 1024;

    private const int MaxText = 2000;

    private static readonly object Gate = new();

    public static void Map(RouteGroupBuilder api) => api.MapPost("/panel-log", (Delegate)(Func<HttpContext, Task<IResult>>)AppendAsync);

    private static async Task<IResult> AppendAsync(HttpContext c)
    {
        if (c.Request.ContentLength > MaxBody)
        {
            return TooBig();
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await c.Request.Body.ReadAsync(chunk, c.RequestAborted)) > 0)
        {
            if (buffer.Length + read > MaxBody)
            {
                return TooBig();
            }

            buffer.Write(chunk, 0, read);
        }

        JsonArray? lines;
        try
        {
            lines = JsonNode.Parse(buffer.ToArray()) is JsonObject { } body ? body["lines"] as JsonArray : null;
        }
        catch (JsonException)
        {
            lines = null;
        }

        if (lines is null)
        {
            return Results.Json(new JsonObject { ["error"] = "lines expected" }, statusCode: StatusCodes.Status400BadRequest);
        }

        if (lines.Count > MaxLines)
        {
            return TooBig();
        }

        var at = Time.Iso(DateTimeOffset.UtcNow);
        var text = new System.Text.StringBuilder();
        foreach (var item in lines.OfType<JsonObject>())
        {
            var line = new JsonObject { ["at"] = at };
            foreach (var (key, value) in item)
            {
                if (key != "at")
                {
                    line[key] = Cut(value);
                }
            }

            text.Append(line.ToJsonString()).Append('\n');
        }

        if (text.Length > 0)
        {
            var max = c.RequestServices.GetService<PanelLogOptions>()?.MaxBytes ?? DefaultMaxBytes;
            Write(text.ToString(), max);
        }

        return Results.StatusCode(StatusCodes.Status204NoContent);
    }

    // strings over 2000 chars are cut; nested values are kept as they are
    private static JsonNode? Cut(JsonNode? value) =>
        value is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > MaxText ? JsonValue.Create(s[..MaxText]) : value?.DeepClone();

    private static void Write(string text, long max)
    {
        var home = AiflowPaths.Home();
        var path = Path.Combine(home, FileName);
        lock (Gate)
        {
            Directory.CreateDirectory(home);
            if (File.Exists(path) && new FileInfo(path).Length >= max)
            {
                File.Move(path, path + ".1", overwrite: true);
            }

            File.AppendAllText(path, text);
        }
    }

    private static IResult TooBig() => Results.Json(new JsonObject { ["error"] = "too big" }, statusCode: StatusCodes.Status413PayloadTooLarge);
}
