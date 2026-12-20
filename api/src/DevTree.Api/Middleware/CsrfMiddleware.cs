using Microsoft.AspNetCore.Antiforgery;

namespace DevTree.Api.Middleware;

// Every state-changing API request must carry the token from GET /api/auth/csrf.
public class CsrfMiddleware(RequestDelegate next, IAntiforgery antiforgery)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var method = context.Request.Method;
        var safe = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

        // The Telegram webhook is not called by a browser and is protected by its own secret header.
        if (!safe && context.Request.Path.StartsWithSegments("/api")
            && !context.Request.Path.Equals("/api/telegram/webhook", StringComparison.OrdinalIgnoreCase)
            && !await antiforgery.IsRequestValidAsync(context))
        {
            await Results.Problem(title: "Invalid or missing CSRF token.", statusCode: 400).ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
