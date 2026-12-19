namespace WhatsAppGateway.Application.DTOs;

// ClientMessageId is optional (Phase 8, Step 2/18): existing callers that
// never supply one keep sending exactly as before, one message per call,
// no idempotency protection — nothing about their behavior changes. A
// caller that does supply one gets the existing message back, unchanged,
// on a retry with the same (instance, ClientMessageId) pair instead of a
// second send. See Message.ClientMessageId's doc comment for the database-
// level guarantee behind this.
public sealed record SendTextRequest(string To, string Text, string? ClientMessageId = null, DateTimeOffset? ScheduledAt = null);

public sealed record SendMediaRequest(
    string To,
    string? MediaUrl,
    string? Caption,
    string? FileName,
    string? MimeType,
    string? ClientMessageId = null, DateTimeOffset? ScheduledAt = null);

public sealed record SendMessageResponse(bool Success, Guid MessageId, string Status);

// Phase 1 only defined SendMessageResponse (the accept-a-send-request shape).
// Retrieval needs its own read-facing DTO — added in Phase 4 for GetAsync /
// GetByInstanceAsync, which the original IMessageService didn't have either.
public sealed record MessageDto(
    Guid Id,
    Guid InstanceId,
    string RemoteJid,
    string MessageType,
    string Direction,
    string Status,
    string? Body,
    string? MediaUrl,
    string? ExternalMessageId,
    string? ErrorMessage,
    DateTime CreatedAt,
    DateTime? SentAt,
    DateTime? DeliveredAt,
    DateTime? ReadAt,
    string? ClientMessageId = null,
    int AttemptCount = 0,
    DateTime? NextAttemptAt = null);
