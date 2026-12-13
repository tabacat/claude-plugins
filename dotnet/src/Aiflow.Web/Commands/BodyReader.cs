using System.Text.Json;

namespace Aiflow.Server.Commands;

/// <summary>An error of a request body: HTTP status, error code and message.</summary>
public sealed record BodyError(int Status, string Code, string Message)
{
    public static BodyError TooLarge(int maxBytes) =>
        new(StatusCodes.Status413PayloadTooLarge, "too_large", $"The request body is larger than {maxBytes} bytes.");

    public static BodyError BadRequest(string message) => new(StatusCodes.Status400BadRequest, "bad_request", message);
}

/// <summary>Reads request bodies with a size cap, without trusting <c>Content-Length</c>.</summary>
public static class BodyReader
{
    /// <summary>All bytes of <paramref name="stream"/>, or <c>null</c> when there are more than <paramref name="maxBytes"/>.</summary>
    public static async Task<byte[]?> ReadLimitedAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>A JSON object body of at most <paramref name="maxBytes"/>.</summary>
    public static async Task<(JsonElement Root, BodyError? Error)> ReadObjectAsync(HttpContext context, int maxBytes)
    {
        if (context.Request.ContentLength > maxBytes)
        {
            return (default, BodyError.TooLarge(maxBytes));
        }

        var bytes = await ReadLimitedAsync(context.Request.Body, maxBytes, context.RequestAborted);
        if (bytes is null)
        {
            return (default, BodyError.TooLarge(maxBytes));
        }

        return ParseObject(bytes);
    }

    public static (JsonElement Root, BodyError? Error) ParseObject(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? (document.RootElement.Clone(), null)
                : (default, BodyError.BadRequest("The request body must be a JSON object."));
        }
        catch (JsonException)
        {
            return (default, BodyError.BadRequest("The request body is not valid JSON."));
        }
    }
}
