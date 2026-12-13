namespace Aiflow.Server.Panel;

public static class SecurityHeaders
{
    /// <summary>Adds the fixed security headers to every response, also errors and challenges.</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers["X-Content-Type-Options"] = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                headers["X-Frame-Options"] = "DENY";
                return Task.CompletedTask;
            });
            return next(context);
        });
}
