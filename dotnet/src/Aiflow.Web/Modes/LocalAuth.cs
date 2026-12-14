using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aiflow.Core;
using Aiflow.Server.Auth;
using Aiflow.Server.Panel;

namespace Aiflow.Server.Modes;

/// <summary>
/// The local panel of the service (the HTTP part of <c>aiflow_ui.py</c>): Kestrel listens on <c>127.0.0.1</c> only,
/// every request must name <c>127.0.0.1</c> or <c>localhost</c> as its host, and every POST carries the panel token in
/// <c>X-Aiflow-Token</c>. No sign-in, cookies, antiforgery, database or node protocol.
/// </summary>
public sealed class LocalAuth(string token, int port) : AuthMode
{
    /// <summary>The header of the panel token (the same name the hub gives its antiforgery token).</summary>
    public const string TokenHeader = AuthSetup.AntiforgeryHeader;

    private readonly byte[] _token = Encoding.UTF8.GetBytes(token);

    public string Token => token;

    public int Port => port;

    public override string StateVersion => BuildInfo.Current;

    public override string StateLang(IServiceProvider services) => Lang.Current;

    public override string StateNow(DateTimeOffset now) => Time.Iso(now);

    /// <summary><c>_host_ok</c>: the host of the request without the port is <c>127.0.0.1</c> or <c>localhost</c>.</summary>
    public static bool HostOk(string? host)
    {
        var name = (host ?? string.Empty).Split(':')[0];
        return name is "127.0.0.1" or "localhost";
    }

    public override void AddServices(WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, port));
        builder.Services.AddSingleton(PanelAssets.Load(Lang.Current));
    }

    public override void UseMiddleware(WebApplication app) => app.Use(async (context, next) =>
    {
        if (!HostOk(context.Request.Headers.Host.ToString()))
        {
            await ForbidAsync(context, json: context.Request.Path.StartsWithSegments("/api"));
            return;
        }

        if (HttpMethods.IsPost(context.Request.Method) && !TokenOk(context.Request.Headers[TokenHeader].ToString()))
        {
            await ForbidAsync(context, json: true);
            return;
        }

        await next(context);
    });

    public override void ConfigureApi(RouteGroupBuilder api)
    {
    }

    public override void MapRoutes(WebApplication app, RouteGroupBuilder api)
    {
        api.Map("/{**path}", () => Results.Json(new { error = "not found" }, statusCode: StatusCodes.Status404NotFound));
        app.MapLocalPanel(token);
    }

    /// <summary>Any JSON value, no size cap; an empty body is <c>{}</c>, bad JSON is 400 with the parser's message.</summary>
    public override async Task<(JsonElement Body, IResult? Error)> ReadActionAsync(HttpContext context)
    {
        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
        var bytes = buffer.Length == 0 ? "{}"u8.ToArray() : buffer.ToArray();
        try
        {
            using var document = JsonDocument.Parse(bytes);
            return (document.RootElement.Clone(), null);
        }
        catch (JsonException e)
        {
            return (default, Results.Json(new { error = e.Message }, statusCode: StatusCodes.Status400BadRequest));
        }
    }

    private bool TokenOk(string given) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), _token);

    private static Task ForbidAsync(HttpContext context, bool json)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        if (json)
        {
            return context.Response.WriteAsJsonAsync(new { error = "forbidden" });
        }

        context.Response.ContentType = "text/plain";
        return context.Response.WriteAsync("forbidden");
    }
}
