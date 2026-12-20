namespace WhatsAppGateway.Application.DTOs;

public sealed record WebhookDeliveryDto(
    Guid Id,
    Guid WebhookId,
    string EventId,
    string EventType,
    int AttemptCount,
    bool Success,
    int? LastHttpStatus,
    string? LastError,
    DateTime CreatedAt,
    DateTime? NextAttemptAt,
    DateTime? DeliveredAt);

public sealed record RecordDeliveryAttemptRequest(
    bool Success, int? HttpStatus, string? ErrorMessage, bool IsTransient = true);

public sealed record WebhookDeliveryAttemptResult(bool Success, bool IsTransient, int? HttpStatus, string? ErrorMessage);
