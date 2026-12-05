using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

public interface IWebhookRepository
{
    Task<Webhook?> GetByIdAsync(Guid id, CancellationToken ct);

    // Added in Phase 4: IWebhookService.ListAsync needs every registered
    // webhook (so it can be managed/toggled), not just active ones —
    // GetActiveAsync below is a separate, narrower query for the delivery
    // fan-out path, not a substitute for this.
    Task<IReadOnlyList<Webhook>> GetAllAsync(CancellationToken ct);

    // The future delivery fan-out worker's primary read — matches the
    // existing IsActive index. Not implemented this phase.
    Task<IReadOnlyList<Webhook>> GetActiveAsync(CancellationToken ct);

    Task AddAsync(Webhook webhook, CancellationToken ct);
    Task UpdateAsync(Webhook webhook, CancellationToken ct);
    Task<bool> DeleteAsync(Guid id, CancellationToken ct);
}
