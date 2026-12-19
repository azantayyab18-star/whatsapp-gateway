using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IApiKeyService
{
    Task<Result<CreateApiKeyResponse>> CreateAsync(Guid userId, CreateApiKeyRequest request, CancellationToken ct);
    Task<Result<IReadOnlyList<ApiKeyDto>>> ListAsync(Guid userId, CancellationToken ct);
    Task<Result<bool>> RevokeAsync(Guid userId, Guid apiKeyId, CancellationToken ct);
    Task<Result<ValidatedApiKey>> ValidateAsync(string presentedKey, CancellationToken ct);
}
