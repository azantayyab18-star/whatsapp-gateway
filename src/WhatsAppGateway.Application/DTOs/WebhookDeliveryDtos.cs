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

// Input to "record what happened when we just attempted this delivery" —
// the actual HTTP delivery call itself is the worker's job (Phase 7,
// IWebhookDeliverySender); this is the business-logic step of updating
// delivery state from that attempt's outcome.
//
// IsTransient (Phase 7, Step 6): whether this failure is worth retrying —
// timeouts/connection failures/408/429/5xx are transient; most 4xx
// responses mean the subscriber itself rejected the request and retrying
// the identical payload won't change that, so those are NOT transient.
// Defaults to true so 3-argument callers (existing tests, and any success
// call where the field is irrelevant) keep their original behavior of
// scheduling a backoff retry on failure.
public sealed record RecordDeliveryAttemptRequest(
    bool Success, int? HttpStatus, string? ErrorMessage, bool IsTransient = true);

// Phase 7 — outcome of one IWebhookDeliverySender.SendAsync call.
public sealed record WebhookDeliveryAttemptResult(bool Success, bool IsTransient, int? HttpStatus, string? ErrorMessage);
