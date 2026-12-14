using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Aiflow.Server.Nodes;

/// <summary>Constants, JSON settings and error bodies of the node protocol v1.</summary>
public static class NodeProtocol
{
    public const string PathPrefix = "/node/v1";

    public const string VersionHeader = "X-Aiflow-Protocol";

    public const int Version = 1;

    public static readonly int[] Supported = [Version];

    /// <summary>Request bodies of challenge, enroll and token are capped at 16 KB.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    /// <summary>
    /// Read-only from the start, with its resolver set: <c>Results.Json</c> otherwise sets the resolver
    /// on the shared instance, and that throws when a parallel request has already used it.
    /// </summary>
    public static readonly JsonSerializerOptions Json = CreateJson();

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        options.MakeReadOnly();
        return options;
    }

    /// <summary>ISO 8601 UTC ending with <c>Z</c>, as the protocol schemas require.</summary>
    public static string FormatTime(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static IResult Error(int status, string error, string message) =>
        Results.Json(new ErrorBody(error, message), Json, statusCode: status);

    public static IResult Status(int status, string nodeStatus) =>
        Results.Json(new StatusBody(nodeStatus), Json, statusCode: status);

    /// <summary>
    /// Answers 426 to a <c>/node/v1/*</c> request without a supported <c>X-Aiflow-Protocol</c> header,
    /// before authentication and routing to a handler.
    /// </summary>
    public static IApplicationBuilder UseNodeProtocolVersion(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(PathPrefix) && !IsSupported(context.Request.Headers[VersionHeader]))
            {
                context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                await context.Response.WriteAsJsonAsync(
                    new UnsupportedBody(
                        "unsupported_protocol",
                        $"Send the header {VersionHeader} with one of the supported versions.",
                        Supported),
                    Json);
                return;
            }

            await next(context);
        });

    private static bool IsSupported(Microsoft.Extensions.Primitives.StringValues values) =>
        values.Count == 1
        && int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var version)
        && Supported.Contains(version);

    public sealed record ErrorBody(string Error, string Message);

    public sealed record StatusBody(string Status);

    public sealed record UnsupportedBody(string Error, string Message, int[] Supported);
}
