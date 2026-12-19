using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

public interface IAuditLogRepository
{
    Task AddAsync(Guid userId, AuditLog entry, CancellationToken ct);
    Task<IReadOnlyList<AuditLog>> GetRecentAsync(Guid userId, int take, CancellationToken ct);
}
