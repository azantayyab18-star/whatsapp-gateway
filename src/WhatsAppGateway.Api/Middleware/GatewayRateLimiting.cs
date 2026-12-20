using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using WhatsAppGateway.Application.Common;

namespace WhatsAppGateway.Api.Middleware;

public static class GatewayRateLimiting
{
    public const string Registration = "registration";
    public const string LoginAndRefresh = "login-and-refresh";
    public const string KeyReveal = "key-reveal";
    public const string SendMessage = "send-message";

    public static void AddGatewayRateLimiting(this WebApplicationBuilder builder)
    {
        var registration = ReadLimit(builder.Configuration, "Registration", 5, 3600);
        var login = ReadLimit(builder.Configuration, "LoginAndRefresh", 10, 60);
        var reveal = ReadLimit(builder.Configuration, "KeyReveal", 5, 60);
        var messages = ReadLimit(builder.Configuration, "Messages", 30, 60);

        builder.Services.AddRateLimiter(options =>
        {
            options.AddPolicy(Registration, context => Partition(ClientIp(context), registration));
            options.AddPolicy(LoginAndRefresh, context => Partition(ClientIp(context), login));
            options.AddPolicy(KeyReveal, context =>
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } owner
                    ? Partition(owner, reveal)
                    : RateLimitPartition.GetNoLimiter("unauthenticated"));
            options.AddPolicy(SendMessage, context =>
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } owner
                    ? Partition(owner, messages)
                    : RateLimitPartition.GetNoLimiter("unauthenticated"));
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, ct) =>
            {
                var policy = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
                var window = policy switch
                {
                    Registration => registration.Window,
                    SendMessage => messages.Window,
                    KeyReveal => reveal.Window,
                    _ => login.Window
                };
                var retry = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay) ? delay : window;
                context.HttpContext.Response.Headers.RetryAfter =
                    Math.Max(1, Math.Ceiling(retry.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                var error = AppError.RateLimited();
                await context.HttpContext.Response.WriteAsJsonAsync(new
                {
                    success = false,
                    error = new { code = error.Code, message = error.Message }
                }, ct);
            };
        });
    }

    private static string ClientIp(HttpContext context)
    {
        var ip = context.Connection.RemoteIpAddress;
        return (ip?.IsIPv4MappedToIPv6 == true ? ip.MapToIPv4() : ip)?.ToString() ?? "unknown";
    }

    private static RateLimitPartition<string> Partition(string key, FixedWindowRateLimiterOptions options) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => options);

    private static FixedWindowRateLimiterOptions ReadLimit(
        IConfiguration configuration, string policy, int permits, int seconds)
    {
        var section = configuration.GetSection("RateLimiting").GetSection(policy);
        var permitLimit = section.GetValue("PermitLimit", permits);
        var windowSeconds = section.GetValue("WindowSeconds", seconds);
        if (permitLimit <= 0 || windowSeconds <= 0)
        {
            throw new InvalidOperationException($"RateLimiting:{policy} requires positive PermitLimit and WindowSeconds.");
        }

        return new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromSeconds(windowSeconds),
            QueueLimit = 0,
            AutoReplenishment = true
        };
    }
}
