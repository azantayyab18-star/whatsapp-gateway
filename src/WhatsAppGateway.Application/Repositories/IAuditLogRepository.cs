using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

public interface IAuditLogRepository
{
    Task AddAsync(AuditLog entry, CancellationToken ct);

    // Most-recent-first, bounded by take — matches the existing CreatedAt
    // index. Never loads the whole table.
    Task<IReadOnlyList<AuditLog>> GetRecentAsync(int take, CancellationToken ct);
}
