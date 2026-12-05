using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Repositories;

public class WebhookRepository : IWebhookRepository
{
    private readonly GatewayDbContext _context;

    public WebhookRepository(GatewayDbContext context)
    {
        _context = context;
    }

    public Task<Webhook?> GetByIdAsync(Guid id, CancellationToken ct) =>
        _context.Webhooks.FirstOrDefaultAsync(w => w.Id == id, ct);

    public async Task<IReadOnlyList<Webhook>> GetAllAsync(CancellationToken ct) =>
        await _context.Webhooks
            .AsNoTracking()
            .OrderBy(w => w.CreatedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Webhook>> GetActiveAsync(CancellationToken ct) =>
        await _context.Webhooks
            .AsNoTracking()
            .Where(w => w.IsActive)
            .ToListAsync(ct);

    public async Task AddAsync(Webhook webhook, CancellationToken ct)
    {
        _context.Webhooks.Add(webhook);
        await _context.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(Webhook webhook, CancellationToken ct)
    {
        _context.Webhooks.Update(webhook);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct)
    {
        var webhook = await _context.Webhooks.FirstOrDefaultAsync(w => w.Id == id, ct);
        if (webhook is null)
        {
            return false;
        }

        _context.Webhooks.Remove(webhook);
        await _context.SaveChangesAsync(ct);
        return true;
    }
}
