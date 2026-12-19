using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IWebhookService
{
    Task<Result<WebhookDto>> RegisterAsync(Guid userId, RegisterWebhookRequest request, CancellationToken ct);
    Task<Result<IReadOnlyList<WebhookDto>>> ListAsync(Guid userId, CancellationToken ct);
    Task<Result<bool>> DeleteAsync(Guid userId, Guid webhookId, CancellationToken ct);
    Task<Result<WebhookDto>> GetAsync(Guid userId, Guid webhookId, CancellationToken ct);
    Task<Result<WebhookDto>> SetActiveAsync(Guid userId, Guid webhookId, bool isActive, CancellationToken ct);
    Task DispatchEventAsync(
        Guid userId, string eventType, string instanceId, object payload, CancellationToken ct);
}
