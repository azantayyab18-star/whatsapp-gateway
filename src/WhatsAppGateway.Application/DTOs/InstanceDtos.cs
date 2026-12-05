namespace WhatsAppGateway.Application.DTOs;

public sealed record CreateInstanceRequest(string Name);

public sealed record InstanceDto(
    Guid Id,
    string Name,
    string? PhoneNumber,
    string Status,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? LastConnectedAt,
    string? LastError);

// QrImage is a data:image/png;base64 URL of the same code, ready to display
// (paste it into a browser address bar, or use it as an <img src>).
public sealed record QrDto(string QrCode, DateTime ExpiresAt, string? QrImage = null);

public sealed record InstanceStatusDto(Guid InstanceId, string Status, string? PhoneNumber, DateTime? LastConnectedAt);
