using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

public interface IApiKeyRepository
{
    // Added in Phase 4: ApiKeyRepository.RevokeAsync's bool return collapses
    // "key doesn't exist" and "key already revoked" into the same false —
    // fine for the repository's own idempotency test, but the service needs
    // to tell those apart (404 vs a no-op success). Fetching first lets it.
    Task<ApiKey?> GetByIdAsync(Guid id, CancellationToken ct);

    // KeyPrefix is a non-unique lookup accelerator (see Phase 2 report), not
    // a uniqueness guarantee — so this can legitimately return more than one
    // candidate. The caller (future auth flow) is expected to hash-compare
    // the presented key against each candidate's KeyHash, not assume a
    // single match. Only active candidates are returned: an inactive
    // (revoked or expired) key should never be usable to authenticate, so
    // there's no reason to hand back ones that are.
    Task<IReadOnlyList<ApiKey>> GetActiveByPrefixAsync(string keyPrefix, CancellationToken ct);

    Task AddAsync(ApiKey apiKey, CancellationToken ct);

    // Sets RevokedAt if not already revoked. Returns false if the key
    // doesn't exist or was already revoked (idempotent no-op either way).
    Task<bool> RevokeAsync(Guid id, CancellationToken ct);
}
