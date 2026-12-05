namespace WhatsAppGateway.Application.Common;

// Maps directly onto the { success:false, error:{ code, message } } response shape.
public sealed record AppError(string Code, string Message, int HttpStatus = 400)
{
    public static AppError NotFound(string code, string message) => new(code, message, 404);
    public static AppError Conflict(string code, string message) => new(code, message, 409);
    public static AppError BadRequest(string code, string message) => new(code, message, 400);
    public static AppError Unauthorized(string message = "Missing or invalid API key.") =>
        new(ErrorCodes.Unauthorized, message, 401);
    public static AppError Forbidden(string message = "Not permitted.") =>
        new(ErrorCodes.Forbidden, message, 403);
    public static AppError RateLimited(string message = "Rate limit exceeded.") =>
        new(ErrorCodes.RateLimited, message, 429);
    public static AppError ServiceUnavailable(string code, string message) => new(code, message, 503);
    public static AppError Internal(string message = "An unexpected error occurred.") =>
        new(ErrorCodes.InternalError, message, 500);
}
