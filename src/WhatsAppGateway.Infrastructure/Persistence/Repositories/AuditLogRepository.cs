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

    public async Task AddAsync(Guid userId, AuditLog entry, CancellationToken ct)
    {
        if (entry.UserId != userId)
        {
            throw new InvalidOperationException("The audit log owner does not match the current user.");
        }

        _context.AuditLogs.Add(entry);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AuditLog>> GetRecentAsync(Guid userId, int take, CancellationToken ct) =>
        await _context.AuditLogs
            .AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderByDescending(a => a.CreatedAt)
            .Take(take)
            .ToListAsync(ct);
}
