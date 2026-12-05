using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IApiKeyService
{
    // Returns the plaintext key exactly once, in CreateApiKeyResponse.PlaintextKey.
    Task<Result<CreateApiKeyResponse>> CreateAsync(CreateApiKeyRequest request, CancellationToken ct);
    Task<Result<bool>> RevokeAsync(Guid apiKeyId, CancellationToken ct);
    Task<Result<Guid>> ValidateAsync(string presentedKey, CancellationToken ct);
}
