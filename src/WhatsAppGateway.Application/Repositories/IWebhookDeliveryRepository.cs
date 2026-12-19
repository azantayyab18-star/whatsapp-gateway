using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

public interface IWebhookDeliveryRepository
{
    Task<WebhookDelivery?> GetByIdAsync(Guid userId, Guid id, CancellationToken ct);
    Task<IReadOnlyList<WebhookDelivery>> GetRetryableAsync(
        Guid userId, DateTime asOfUtc, int take, CancellationToken ct);

    // System-wide queue discovery for background workers. Each returned row
    // carries its UserId, which must scope every subsequent operation.
    Task<IReadOnlyList<WebhookDelivery>> ClaimDueAsync(
        DateTime asOfUtc, int take, string workerId, TimeSpan staleAfter, CancellationToken ct);

    Task AddAsync(Guid userId, WebhookDelivery delivery, CancellationToken ct);
    Task UpdateAsync(Guid userId, WebhookDelivery delivery, CancellationToken ct);
}
