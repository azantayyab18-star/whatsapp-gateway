namespace WhatsAppGateway.Application.DTOs;

public sealed record SendTextRequest(string To, string Text, string? ClientMessageId = null, DateTimeOffset? ScheduledAt = null);

public sealed record SendMediaRequest(
    string To,
    string? MediaUrl,
    string? Caption,
    string? FileName,
    string? MimeType,
    string? ClientMessageId = null, DateTimeOffset? ScheduledAt = null);

public sealed record SendMessageResponse(bool Success, Guid MessageId, string Status);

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
