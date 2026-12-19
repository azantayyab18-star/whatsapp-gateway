using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

public interface IUserRepository
{
    Task<User?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<User?> GetByNormalizedEmailAsync(string normalizedEmail, CancellationToken ct);
    Task<bool> TryAddAsync(User user, CancellationToken ct);
    Task UpdateAsync(User user, CancellationToken ct);
}
