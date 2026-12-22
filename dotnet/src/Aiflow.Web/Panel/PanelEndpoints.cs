using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Aiflow.Core;
using Aiflow.Server.Auth;
using Aiflow.Server.Modes;
using Aiflow.Server.Options;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;

namespace Aiflow.Server.Panel;

/// <summary>The panel page and the anonymous PWA files.</summary>
public static class PanelEndpoints
{
    /// <summary>The hub page (signed-in users only, mode <c>server</c>) and the PWA files.</summary>
    public static IEndpointRouteBuilder MapPanel(this IEndpointRouteBuilder app)
    {
        app.MapGet("/", PageAsync).RequireAuthorization(AuthSetup.UserPolicy);
        return app.MapStatic(assets => assets.Manifest, StaticCache);
    }

    /// <summary>
    /// The local page (mode <c>local</c>, the panel token, the language of this machine), the sign-in and the PWA files.
    /// The local middleware already checked the sign-in of the request (<see cref="LocalAuth"/>). The manifest and the
    /// offline page follow the current language of the service, and only here are the service worker and the offline
    /// page. <paramref name="signIn"/>: null for the demo panel, which has no sign-in.
    /// </summary>
    public static IEndpointRouteBuilder MapLocalPanel(this IEndpointRouteBuilder app, string token, PanelSignIn? signIn)
    {
        if (signIn is not null)
        {
            app.MapGet(PanelSignIn.Path, (HttpContext context) => SignIn(context, signIn));
        }

        app.MapGet("/", (HttpContext context, PanelAssets assets) => LocalPage(context, assets, token, string.Empty, signIn));
        // A console torn off into its own window: the same page in console-only mode. The page checks the id against
        // /api/terminals itself. Its relative addresses (vendor/, fonts/, css/, js/) resolve under /terminal/, so they are
        // served there too.
        app.MapGet("/terminal/{id}", (string id, HttpContext context, PanelAssets assets) => LocalPage(context, assets, token, id, signIn));
        app.MapGet("/terminal/fonts/{file}", (string file, PanelAssets assets, HttpContext context) => Font(file, assets, context));
        app.MapGet("/terminal/vendor/{file}", (string file, PanelAssets assets, HttpContext context) => VendorFile(file, assets, context));
        app.MapGet("/terminal/css/{file}", (string file, PanelAssets assets, HttpContext context) => PageFile(context, assets.Css, file, CssType));
        app.MapGet("/terminal/js/{file}", (string file, PanelAssets assets, HttpContext context) => PageFile(context, assets.Js, file, JsType));
        app.MapGet("/sw.js", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-cache";
            return Results.Text(PwaFiles.ServiceWorker, "text/javascript; charset=utf-8");
        });
        app.MapGet("/offline.html", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-cache";
            return Results.Content(PwaFiles.OfflinePage(Lang.Current), "text/html; charset=utf-8");
        });
        // no-store: a cached manifest would keep the old language after the service changes it
        return app.MapStatic(assets => assets.ManifestOf(Lang.Current), "no-store");
    }

    /// <summary>
    /// The CSP of the local page: the CSP of the hub (<see cref="ContentSecurityPolicy"/>) without <c>form-action</c>, with
    /// <c>worker-src 'self'</c> for the service worker of the local panel. Images of any local port: after a port change
    /// the Settings page loads the icon of the new address to see that the panel answers there.
    /// </summary>
    public static string LocalContentSecurityPolicy(string nonce) =>
        "default-src 'self'; script-src 'nonce-" + nonce + "'; worker-src 'self'; style-src 'self' 'unsafe-inline'; "
        + "img-src 'self' data: http://127.0.0.1:*; connect-src 'self'; manifest-src 'self'; object-src 'none'; base-uri 'none'; "
        + "frame-ancestors 'none'";

    private const string StaticCache = "public, max-age=86400";

    private static IEndpointRouteBuilder MapStatic(
        this IEndpointRouteBuilder app, Func<PanelAssets, byte[]> manifest, string manifestCache)
    {
        // Browsers fetch the manifest and the icons without cookies.
        app.MapGet("/manifest.webmanifest", (PanelAssets assets, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = manifestCache;
            return Results.Bytes(manifest(assets), "application/manifest+json");
        }).AllowAnonymous();
        app.MapGet("/icon-192.png", (PanelAssets assets, HttpContext context) =>
            Static(context, assets.Icon192, "image/png")).AllowAnonymous();
        app.MapGet("/icon-512.png", (PanelAssets assets, HttpContext context) =>
            Static(context, assets.Icon512, "image/png")).AllowAnonymous();

        // The fonts folder of the plugin: public OFL fonts, looked up by exact name among the embedded files.
        app.MapGet("/fonts/{file}", (string file, PanelAssets assets, HttpContext context) => Font(file, assets, context))
            .AllowAnonymous();

        // The vendor folder: xterm.js, its fit and WebGL addons and their licences, by exact name.
        app.MapGet("/vendor/{file}", (string file, PanelAssets assets, HttpContext context) => VendorFile(file, assets, context))
            .AllowAnonymous();

        // The styles and modules of the page, by exact name. They hold no secrets (the page gets its token and mode from
        // the placeholders), and the browser loads modules without cookies in some modes, so they are anonymous like vendor/.
        app.MapGet("/css/{file}", (string file, PanelAssets assets, HttpContext context) => PageFile(context, assets.Css, file, CssType))
            .AllowAnonymous();
        app.MapGet("/js/{file}", (string file, PanelAssets assets, HttpContext context) => PageFile(context, assets.Js, file, JsType))
            .AllowAnonymous();
        return app;
    }

    private const string CssType = "text/css; charset=utf-8";

    private const string JsType = "text/javascript; charset=utf-8";

    // no-cache with a strong ETag: the browser asks every time and gets 304 while the file is the same, so a new app
    // version never runs a new module next to an old cached one
    private static IResult PageFile(
        HttpContext context, IReadOnlyDictionary<string, PanelAssets.PageFile> files, string file, string contentType)
    {
        if (!files.TryGetValue(file, out var page))
        {
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.ETag = page.ETag;
        var match = context.Request.Headers.IfNoneMatch.SelectMany(v => (v ?? string.Empty).Split(','))
            .Any(tag => tag.Trim() is var t && (t == "*" || t == page.ETag));
        return match ? Results.StatusCode(StatusCodes.Status304NotModified) : Results.Bytes(page.Bytes, contentType);
    }

    private static IResult Font(string file, PanelAssets assets, HttpContext context)
    {
        if (!assets.Fonts.TryGetValue(file, out var bytes))
        {
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "public, max-age=2592000";
        return Results.Bytes(bytes, FontContentType(file));
    }

    // A day of cache, as the page assets: a new app version may bring a new xterm under the same name.
    private static IResult VendorFile(string file, PanelAssets assets, HttpContext context) =>
        assets.Vendor.TryGetValue(file, out var bytes) ? Static(context, bytes, VendorContentType(file)) : Results.NotFound();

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
        return Page(
            context, assets, "server", AiflowOptions.EffectiveLang(options.Value.Lang), nonce, token, string.Empty, ContentSecurityPolicy(nonce));
    }

    /// <summary>
    /// The sign-in page of the local panel (401), in the language of this machine. <paramref name="stale"/>: the link of
    /// the address was used already or is out of date.
    /// </summary>
    public static IResult SignInPage(HttpContext context, bool stale)
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'nonce-" + nonce + "'; style-src 'unsafe-inline'; "
            + "img-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
        return Results.Content(PwaFiles.SignInPage(Lang.Current, HtmlEncoder.Default.Encode(nonce), stale), "text/html; charset=utf-8",
            statusCode: StatusCodes.Status401Unauthorized);
    }

    // /signin?code=…: a valid code signs the browser in; a browser that is signed in already goes to the panel with any
    // code. The browser keeps the #… of the address over the redirect
    private static IResult SignIn(HttpContext context, PanelSignIn signIn)
    {
        var code = context.Request.Query["code"].LastOrDefault() ?? string.Empty;
        if (!signIn.TryUse(code, context.Connection.LocalPort) && !signIn.SignedIn(context.Request))
        {
            return SignInPage(context, stale: code.Length > 0);
        }

        signIn.SetCookie(context.Response);
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Location = "/";
        return Results.StatusCode(StatusCodes.Status303SeeOther);
    }

    private static IResult LocalPage(HttpContext context, PanelAssets assets, string token, string terminal, PanelSignIn? signIn)
    {
        if (signIn is not null && signIn.SignedIn(context.Request))
        {
            signIn.SetCookie(context.Response); // a browser that is used stays signed in
        }

        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        return Page(context, assets, "local", Lang.Current, nonce, token, terminal, LocalContentSecurityPolicy(nonce));
    }

    private static IResult Page(
        HttpContext context, PanelAssets assets, string mode, string lang, string nonce, string token, string terminal, string csp)
    {
        var encoder = HtmlEncoder.Default;
        var html = assets.Template
            .Replace(PanelAssets.Mode, mode, StringComparison.Ordinal)
            .Replace(PanelAssets.Lang, encoder.Encode(lang), StringComparison.Ordinal)
            .Replace(PanelAssets.Nonce, encoder.Encode(nonce), StringComparison.Ordinal)
            .Replace(PanelAssets.Token, encoder.Encode(token), StringComparison.Ordinal)
            .Replace(PanelAssets.Terminal, encoder.Encode(terminal), StringComparison.Ordinal);

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ContentSecurityPolicy = csp;
        return Results.Content(html, "text/html; charset=utf-8");
    }

    private static string FontContentType(string file) => Path.GetExtension(file) switch
    {
        ".woff2" => "font/woff2",
        ".txt" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };

    private static string VendorContentType(string file) => Path.GetExtension(file) switch
    {
        ".js" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".txt" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };

    private static IResult Static(HttpContext context, byte[] bytes, string contentType)
    {
        context.Response.Headers.CacheControl = StaticCache;
        return Results.Bytes(bytes, contentType);
    }
}
