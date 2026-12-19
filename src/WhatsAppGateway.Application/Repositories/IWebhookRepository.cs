using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

public interface IWebhookRepository
{
    Task<Webhook?> GetByIdAsync(Guid userId, Guid id, CancellationToken ct);
    Task<IReadOnlyList<Webhook>> GetAllAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<Webhook>> GetActiveAsync(Guid userId, CancellationToken ct);
    Task AddAsync(Guid userId, Webhook webhook, CancellationToken ct);
    Task UpdateAsync(Guid userId, Webhook webhook, CancellationToken ct);
    Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken ct);
}
