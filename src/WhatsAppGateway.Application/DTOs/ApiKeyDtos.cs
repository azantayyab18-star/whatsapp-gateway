namespace WhatsAppGateway.Application.DTOs;

public sealed record CreateApiKeyRequest(string Name, DateTime? ExpiresAt);

// PlaintextKey is populated only on this one response, right after creation.
public sealed record CreateApiKeyResponse(Guid Id, string Name, string PlaintextKey, DateTime CreatedAt, DateTime? ExpiresAt);
