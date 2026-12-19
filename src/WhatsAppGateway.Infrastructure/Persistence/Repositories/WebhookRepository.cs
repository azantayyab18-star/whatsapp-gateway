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

    public Task<Webhook?> GetByIdAsync(Guid userId, Guid id, CancellationToken ct) =>
        _context.Webhooks.FirstOrDefaultAsync(w => w.Id == id && w.UserId == userId, ct);

    public async Task<IReadOnlyList<Webhook>> GetAllAsync(Guid userId, CancellationToken ct) =>
        await _context.Webhooks
            .AsNoTracking()
            .Where(w => w.UserId == userId)
            .OrderBy(w => w.CreatedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Webhook>> GetActiveAsync(Guid userId, CancellationToken ct) =>
        await _context.Webhooks
            .AsNoTracking()
            .Where(w => w.UserId == userId && w.IsActive)
            .ToListAsync(ct);

    public async Task AddAsync(Guid userId, Webhook webhook, CancellationToken ct)
    {
        EnsureOwner(userId, webhook.UserId);
        _context.Webhooks.Add(webhook);
        await _context.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(Guid userId, Webhook webhook, CancellationToken ct)
    {
        EnsureOwner(userId, webhook.UserId);
        _context.Webhooks.Update(webhook);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var webhook = await _context.Webhooks.FirstOrDefaultAsync(w => w.Id == id && w.UserId == userId, ct);
        if (webhook is null)
        {
            return false;
        }

        _context.Webhooks.Remove(webhook);
        await _context.SaveChangesAsync(ct);
        return true;
    }

    private static void EnsureOwner(Guid userId, Guid entityUserId)
    {
        if (entityUserId != userId)
        {
            throw new InvalidOperationException("The webhook owner does not match the current user.");
        }
    }
}
