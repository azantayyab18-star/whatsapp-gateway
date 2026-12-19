namespace WhatsAppGateway.Application.DTOs;

public sealed record CreateApiKeyRequest(string Name, DateTime? ExpiresAt);

public sealed record CreateApiKeyResponse(
    Guid Id,
    string Name,
    string PlaintextKey,
    DateTime CreatedAt,
    DateTime? ExpiresAt);

public sealed record ApiKeyDto(
    Guid Id,
    string Name,
    string KeyPrefix,
    DateTime CreatedAt,
    DateTime? ExpiresAt,
    DateTime? RevokedAt);

public sealed record ValidatedApiKey(Guid ApiKeyId, Guid UserId);
