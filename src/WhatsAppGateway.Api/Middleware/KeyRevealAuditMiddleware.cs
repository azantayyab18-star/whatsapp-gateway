using System.Security.Claims;
using Microsoft.AspNetCore.RateLimiting;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Middleware;

// Wrap the limiter and MVC so throttled requests and invalid bodies are audited too.
public sealed class KeyRevealAuditMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName != GatewayRateLimiting.KeyReveal ||
            !Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var owner) ||
            !Guid.TryParse(context.Request.RouteValues["id"]?.ToString(), out var id))
        {
            await next(context);
            return;
        }

        var status = StatusCodes.Status500InternalServerError;
        try
        {
            await next(context);
            status = context.Response.StatusCode;
        }
        finally
        {
            var audit = context.RequestServices.GetRequiredService<IAuditLogService>();
            await audit.RecordAsync(owner, new("api-key.reveal", owner.ToString(),
                $"keyId={id} outcome={status}"), CancellationToken.None);
        }
    }
}
