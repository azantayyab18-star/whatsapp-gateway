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

// Phase 7 — one event the engine has produced (currently only
// "message.received" is actually acted on; see IEngineEventProcessor).
// PayloadJson is left as raw JSON text rather than a strongly-typed shape
// here, since different event types will have different payload shapes and
// this DTO is the one common envelope across all of them — the processor
// deserializes PayloadJson per event Type.
public sealed record EngineEvent(string Id, Guid InstanceId, string Type, string PayloadJson, DateTime OccurredAt);
