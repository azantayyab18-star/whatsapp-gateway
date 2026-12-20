using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

public interface IInstanceRepository
{
    Task<Instance?> GetByIdAsync(Guid userId, Guid id, CancellationToken ct);
    Task<Instance?> GetByNameAsync(Guid userId, string name, CancellationToken ct);
    Task<IReadOnlyList<Instance>> GetAllAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<Instance>> GetActiveAsync(Guid userId, CancellationToken ct);
    Task<bool> ExistsByNameAsync(Guid userId, string name, CancellationToken ct);

    // Resolves only the owner for a trusted engine event. The caller must then
    // use GetByIdAsync with that userId before reading or changing the instance.
    Task<Guid?> GetUserIdByIdAsync(Guid id, CancellationToken ct);

    Task<Result<Instance>> CreateWithinLimitAsync(Guid userId, Instance instance, CancellationToken ct);
    Task AddAsync(Guid userId, Instance instance, CancellationToken ct);
    Task UpdateAsync(Guid userId, Instance instance, CancellationToken ct);
    Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken ct);
}
