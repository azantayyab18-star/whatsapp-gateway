using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

public interface IRefreshTokenRepository
{
    // Credential lookup used only before a refresh request has an authenticated
    // user. All subsequent data access uses the resolved token owner's UserId.
    Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct);
    Task AddAsync(RefreshToken token, CancellationToken ct);

    // Atomically revokes the old token only if it is still active and inserts
    // its replacement. False means a concurrent refresh already rotated it.
    Task<bool> RotateAsync(RefreshToken current, RefreshToken replacement, CancellationToken ct);
    Task RevokeAllForUserAsync(Guid userId, CancellationToken ct);
    Task RevokeAsync(Guid userId, string tokenHash, CancellationToken ct);
}
