using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

public interface IApiKeyRepository
{
    Task<ApiKey?> GetByIdAsync(Guid userId, Guid id, CancellationToken ct);
    Task<IReadOnlyList<ApiKey>> GetAllAsync(Guid userId, CancellationToken ct);

    // Authentication-only credential lookup. The owner is not known until one
    // of these candidates' secret hashes has been verified.
    Task<IReadOnlyList<ApiKey>> GetActiveByPrefixAsync(string keyPrefix, CancellationToken ct);

    Task<bool> UpgradeHashAsync(Guid id, string oldHash, string newHash, CancellationToken ct);
    Task AddAsync(Guid userId, ApiKey apiKey, CancellationToken ct);
    Task<bool> RevokeAsync(Guid userId, Guid id, CancellationToken ct);
}
