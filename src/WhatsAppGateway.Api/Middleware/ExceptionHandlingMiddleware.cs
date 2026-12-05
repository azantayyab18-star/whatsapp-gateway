using System.Net;
using System.Text.Json;
using WhatsAppGateway.Application.Common;

namespace WhatsAppGateway.Api.Middleware;

// Catches anything unhandled and turns it into the standard
// { success:false, error:{ code, message } } shape instead of leaking a stack trace.
// Expected/business-rule failures should be returned as AppError from services
// via Result<T>, not thrown — this middleware is the last resort.
public class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception processing {Method} {Path}", context.Request.Method, context.Request.Path);

            context.Response.ContentType = "application/json";
            context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;

            var body = new
            {
                success = false,
                error = new { code = ErrorCodes.InternalError, message = "An unexpected error occurred." }
            };

            await context.Response.WriteAsync(JsonSerializer.Serialize(body));
        }
    }
}
