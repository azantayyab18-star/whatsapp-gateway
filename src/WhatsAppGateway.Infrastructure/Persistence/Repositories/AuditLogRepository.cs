using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Repositories;

public class AuditLogRepository : IAuditLogRepository
{
    private readonly GatewayDbContext _context;

    public AuditLogRepository(GatewayDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(AuditLog entry, CancellationToken ct)
    {
        _context.AuditLogs.Add(entry);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AuditLog>> GetRecentAsync(int take, CancellationToken ct) =>
        await _context.AuditLogs
            .AsNoTracking()
            .OrderByDescending(a => a.CreatedAt)
            .Take(take)
            .ToListAsync(ct);
}
