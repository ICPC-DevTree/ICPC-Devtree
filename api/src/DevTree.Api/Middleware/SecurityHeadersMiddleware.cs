namespace DevTree.Api.Middleware;

/// <summary>
/// Defense-in-depth headers for everything the API answers. The API only returns JSON/CSV, so its CSP
/// forbids everything; the web app's own CSP is set by the proxy in front of it (deploy/caddy/Caddyfile).
/// Swagger (Development only) needs inline scripts, so the strict CSP is skipped for it.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext ctx)
    {
        ctx.Response.OnStarting(() =>
        {
            var h = ctx.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["Referrer-Policy"] = "no-referrer";
            h["X-Frame-Options"] = "DENY";
            h["Cross-Origin-Resource-Policy"] = "same-origin";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
            // HSTS for every https answer (the proxy sends the same value; a host without that proxy, such as IIS, still gets it).
            // Never for localhost, so a development browser does not pin http://localhost to https.
            if (ctx.Request.IsHttps && !IsLocal(ctx.Request.Host))
                h["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
            var path = ctx.Request.Path;
            if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") || path.StartsWithSegments("/health"))
                h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
            else if (!path.StartsWithSegments("/swagger"))
                // The React app (served from wwwroot): same-origin scripts only; styles need 'unsafe-inline' for style attributes;
                // connect-src allows this site and its own SignalR websocket, nothing else; images come from this site or the
                // problem sites whose statements are shown. Keep in step with deploy/caddy/Caddyfile.
                h["Content-Security-Policy"] = SpaPolicy(ctx.Request.Host);
            // Personal data must never sit in a shared cache.
            if (ctx.Request.Path.StartsWithSegments("/api") && !h.ContainsKey("Cache-Control"))
                h["Cache-Control"] = "no-store";
            return Task.CompletedTask;
        });
        return next(ctx);
    }

    private static bool IsLocal(HostString host) =>
        host.Host is "localhost" or "127.0.0.1" or "[::1]" || host.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    private const string ImageHosts = "https://codeforces.com https://*.codeforces.com https://kattis.com https://*.kattis.com";

    private static string SpaPolicy(HostString host)
    {
        // The websocket of this same host (older browsers do not count 'self' for ws/wss). Only a plain host[:port] is ever used.
        var socket = host.HasValue && System.Text.RegularExpressions.Regex.IsMatch(host.Value!, @"^[A-Za-z0-9.\-]+(:\d{1,5})?$|^\[[0-9A-Fa-f:]+\](:\d{1,5})?$")
            ? $" wss://{host.Value} ws://{host.Value}" : "";
        return "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
               $"img-src 'self' data: {ImageHosts}; font-src 'self'; connect-src 'self'{socket}; " +
               "object-src 'none'; frame-src 'none'; media-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
    }
}
