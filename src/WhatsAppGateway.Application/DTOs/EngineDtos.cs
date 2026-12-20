namespace WhatsAppGateway.Application.DTOs;

public sealed record EngineInstanceHandle(string EngineInstanceId);

// QrImage: optional data:image/png;base64 rendering of QrCode (real engine only).
public sealed record EngineQrResult(string QrCode, DateTime ExpiresAt, bool Ready, string? QrImage = null);

public sealed record EngineStatusResult(string Status, string? PhoneNumber);

public sealed record EngineSendResult(string ExternalMessageId, string Status);

public sealed record EngineSendMediaRequest(
    string ToJid,
    string? MediaUrl,
    string? Caption,
    string? FileName,
    string? MimeType,
    bool AsDocument);

public sealed record EngineEvent(string Id, Guid InstanceId, string Type, string PayloadJson, DateTime OccurredAt);
