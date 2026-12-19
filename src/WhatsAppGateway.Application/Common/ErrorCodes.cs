namespace WhatsAppGateway.Application.Common;

public static class ErrorCodes
{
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

    // Phase 8, Step 10 — the engine already returns distinguishable HTTP
    // statuses for these two cases (404/409 — see the Go engine's
    // writeEngineError); WhatsMeowEngineClient previously collapsed both
    // into WhatsAppEngineUnavailable, along with genuine connectivity
    // failures. Splitting them out lets MessageService's retry
    // classification (Step 4) and InstanceService.GetStatusAsync's stale-
    // state recovery (Step 7) tell "the engine has no memory of this
    // session" and "the engine rejected this specific request" apart from
    // "the engine is momentarily unreachable" — only WhatsAppEngineUnavailable
    // is treated as transient/retryable; these two are not, since retrying
    // the identical request won't change either outcome.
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
