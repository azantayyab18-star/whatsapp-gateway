using System.Security.Claims;
using WhatsAppGateway.Api.Authentication;
using WhatsAppGateway.Application.Common;

namespace WhatsAppGateway.Api.Middleware;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class InstanceKeyScopeAttribute : Attribute { }

public sealed class InstanceKeyScopeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var scope = context.User.FindFirstValue(ApiKeyAuthenticationHandler.InstanceIdClaim);
        if (scope is not null &&
            context.GetEndpoint()?.Metadata.GetMetadata<KeyTestAttribute>() is null &&
            (context.GetEndpoint()?.Metadata.GetMetadata<InstanceKeyScopeAttribute>() is null ||
             !Guid.TryParse(context.Request.RouteValues["instanceId"]?.ToString(), out var requested) ||
             requested != Guid.Parse(scope)))
        {
            var error = AppError.Forbidden("This API key is scoped to its own instance's message endpoints.");
            context.Response.StatusCode = error.HttpStatus;
            await context.Response.WriteAsJsonAsync(new { success = false, error = new { code = error.Code, message = error.Message } });
            return;
        }
        await next(context);
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class KeyTestAttribute : Attribute { }
