using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Aiflow.Server.Auth;
using Aiflow.Server.Options;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;

namespace Aiflow.Server.Panel;

/// <summary>The panel page and the anonymous PWA files.</summary>
public static class PanelEndpoints
{
    public static IEndpointRouteBuilder MapPanel(this IEndpointRouteBuilder app)
    {
        app.MapGet("/", PageAsync).RequireAuthorization(AuthSetup.UserPolicy);

        // Browsers fetch the manifest and the icons without cookies.
        app.MapGet("/manifest.webmanifest", (PanelAssets assets, HttpContext context) =>
            Static(context, assets.Manifest, "application/manifest+json")).AllowAnonymous();
        app.MapGet("/icon-192.png", (PanelAssets assets, HttpContext context) =>
            Static(context, assets.Icon192, "image/png")).AllowAnonymous();
        app.MapGet("/icon-512.png", (PanelAssets assets, HttpContext context) =>
            Static(context, assets.Icon512, "image/png")).AllowAnonymous();

        // The fonts folder of the plugin: public OFL fonts, looked up by exact name among the embedded files.
        app.MapGet("/fonts/{file}", (string file, PanelAssets assets, HttpContext context) =>
        {
            if (!assets.Fonts.TryGetValue(file, out var bytes))
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=2592000";
            return Results.Bytes(bytes, FontContentType(file));
        }).AllowAnonymous();
        return app;
    }

    /// <summary>The CSP of the page; <paramref name="nonce"/> is the only allowed script.</summary>
    public static string ContentSecurityPolicy(string nonce) =>
        "default-src 'self'; script-src 'nonce-" + nonce + "'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; "
        + "connect-src 'self'; manifest-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; "
        + "frame-ancestors 'none'";

    private static IResult PageAsync(
        HttpContext context, PanelAssets assets, IAntiforgery antiforgery, IOptions<AiflowOptions> options)
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var token = antiforgery.GetAndStoreTokens(context).RequestToken ?? string.Empty;
        var encoder = HtmlEncoder.Default;

        var html = assets.Template
            .Replace(PanelAssets.Mode, "server", StringComparison.Ordinal)
            .Replace(PanelAssets.Lang, encoder.Encode(AiflowOptions.EffectiveLang(options.Value.Lang)), StringComparison.Ordinal)
            .Replace(PanelAssets.Nonce, encoder.Encode(nonce), StringComparison.Ordinal)
            .Replace(PanelAssets.Token, encoder.Encode(token), StringComparison.Ordinal);

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy(nonce);
        return Results.Content(html, "text/html; charset=utf-8");
    }

    private static string FontContentType(string file) => Path.GetExtension(file) switch
    {
        ".woff2" => "font/woff2",
        ".txt" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };

    private static IResult Static(HttpContext context, byte[] bytes, string contentType)
    {
        context.Response.Headers.CacheControl = "public, max-age=86400";
        return Results.Bytes(bytes, contentType);
    }
}
