using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

// Pure persistence abstraction — no EF Core, no DbContext, no HTTP-facing
// concepts. Returns plain domain entities / null / bool, not Result<T>:
// Result<T> + AppError carries HTTP-status semantics that belong to the
// service layer (which knows what a "not found" means to a caller), not to
// a repository, which only knows about persistence.
public interface IInstanceRepository
{
    Task<Instance?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<Instance?> GetByNameAsync(string name, CancellationToken ct);

    // Added in Phase 4: IInstanceService.ListAsync (Phase 1) needs every
    // instance, not just Connected ones — GetActiveAsync below is a
    // separate, narrower query, not a substitute for this.
    Task<IReadOnlyList<Instance>> GetAllAsync(CancellationToken ct);

    // "Active" = Connected: the one status in which an instance can actually
    // send/receive messages. Documented as an assumption — see Phase 3 report.
    Task<IReadOnlyList<Instance>> GetActiveAsync(CancellationToken ct);

    // Lets the service layer return a clean INSTANCE_ALREADY_EXISTS (see
    // ErrorCodes) before attempting an insert, rather than relying on
    // catching the database's unique-constraint violation on Name.
    Task<bool> ExistsByNameAsync(string name, CancellationToken ct);

    // Each write method persists immediately (calls SaveChanges internally)
    // — see Phase 3 report for why no separate unit-of-work step exists yet.
    Task AddAsync(Instance instance, CancellationToken ct);
    Task UpdateAsync(Instance instance, CancellationToken ct);

    // Returns whether a row was actually deleted, so the service layer can
    // tell "deleted" apart from "already gone" (404 vs 200/204).
    Task<bool> DeleteAsync(Guid id, CancellationToken ct);
}
