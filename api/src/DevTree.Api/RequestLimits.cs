using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;

namespace DevTree.Api;

// Who a request counts against. A signed-in user is limited as a user (many students can share one campus IP);
// everyone else as a client address. IPv6 clients are grouped by /64, because one machine often owns a whole /64
// and could otherwise dodge every per-address limit by rotating addresses.
public static class ClientKey
{
    public static string Ip(HttpContext context)
    {
        var ip = context.Connection.RemoteIpAddress;
        if (ip is null) return "unknown";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return ip.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexString(ip.GetAddressBytes(), 0, 8).ToLowerInvariant() + "-64"
            : ip.ToString();
    }

    public static string UserOrIp(HttpContext context) =>
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } id ? "u:" + id : "ip:" + Ip(context);
}

public static class ThrottleResults
{
    // 429 with a Retry-After header, so well-behaved clients know when to come back.
    public static IActionResult TooMany(this ControllerBase controller, TimeSpan retryAfter, string title, int status = 429)
    {
        var seconds = (int)Math.Clamp(Math.Ceiling(retryAfter.TotalSeconds), 1, 86_400);
        controller.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return controller.Problem(statusCode: status, title: title);
    }
}
