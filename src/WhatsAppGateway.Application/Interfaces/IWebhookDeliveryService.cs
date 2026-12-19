using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IWebhookDeliveryService
{
    Task<Result<WebhookDeliveryDto>> GetAsync(Guid userId, Guid deliveryId, CancellationToken ct);
    Task<Result<IReadOnlyList<WebhookDeliveryDto>>> GetRetryableAsync(
        Guid userId, int take, CancellationToken ct);
    Task<Result<WebhookDeliveryDto>> RecordAttemptResultAsync(
        Guid userId, Guid deliveryId, RecordDeliveryAttemptRequest request, CancellationToken ct);
}
