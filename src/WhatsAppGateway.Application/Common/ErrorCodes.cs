namespace WhatsAppGateway.Application.Common;

public static class ErrorCodes
{
    public const string InstanceKeyLimitReached = "INSTANCE_KEY_LIMIT_REACHED";
    public const string KeyRevealUnavailable = "KEY_REVEAL_UNAVAILABLE";
    public const string InstanceLimitReached = "INSTANCE_LIMIT_REACHED";
    public const string InstanceNotFound = "INSTANCE_NOT_FOUND";
    public const string InstanceNotConnected = "INSTANCE_NOT_CONNECTED";
    public const string InstanceAlreadyExists = "INSTANCE_ALREADY_EXISTS";
    public const string MessageNotFound = "MESSAGE_NOT_FOUND";
    public const string WebhookNotFound = "WEBHOOK_NOT_FOUND";
    public const string WebhookDeliveryNotFound = "WEBHOOK_DELIVERY_NOT_FOUND";
    public const string ApiKeyNotFound = "API_KEY_NOT_FOUND";
    public const string EmailAlreadyRegistered = "EMAIL_ALREADY_REGISTERED";
    public const string InvalidInviteCode = "INVALID_INVITE_CODE";
    public const string InvalidRefreshToken = "INVALID_REFRESH_TOKEN";
    public const string UserNotFound = "USER_NOT_FOUND";
    public const string QrNotAvailable = "QR_NOT_AVAILABLE";
    public const string InvalidPhoneNumber = "INVALID_PHONE_NUMBER";
    public const string MessageInvalid = "MESSAGE_INVALID";
    public const string MessageQueueFailed = "MESSAGE_QUEUE_FAILED";
    public const string WhatsAppEngineUnavailable = "WHATSAPP_ENGINE_UNAVAILABLE";

    public const string EngineSessionNotFound = "ENGINE_SESSION_NOT_FOUND";
    public const string EngineInstanceNotConnected = "ENGINE_INSTANCE_NOT_CONNECTED";
    // Any other non-success response the engine returns for a request it
    // understood but rejected (e.g. malformed input it validated itself) —
    // distinct from WhatsAppEngineUnavailable for the same retry-classification
    // reason above.
    public const string EngineRequestRejected = "ENGINE_REQUEST_REJECTED";
    public const string MediaInvalid = "MEDIA_INVALID";
    public const string WebhookFailed = "WEBHOOK_FAILED";
    public const string Unauthorized = "UNAUTHORIZED";
    public const string Forbidden = "FORBIDDEN";
    public const string RateLimited = "RATE_LIMITED";
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string InternalError = "INTERNAL_ERROR";
}
