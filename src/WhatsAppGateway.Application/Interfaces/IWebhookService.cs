using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IWebhookService
{
    Task<Result<WebhookDto>> RegisterAsync(RegisterWebhookRequest request, CancellationToken ct);
    Task<Result<IReadOnlyList<WebhookDto>>> ListAsync(CancellationToken ct);
    Task<Result<bool>> DeleteAsync(Guid webhookId, CancellationToken ct);

    // Added in Phase 4: Phase 1 covered register/list/delete/dispatch but
    // not single-item retrieval or enable/disable, both explicitly in
    // Phase 4's scope. Note there is no instance-association method here —
    // Webhook has no InstanceId in the current domain model (webhooks are
    // global, per Phase 2's deliberate decision), so none is added.
    Task<Result<WebhookDto>> GetAsync(Guid webhookId, CancellationToken ct);
    Task<Result<WebhookDto>> SetActiveAsync(Guid webhookId, bool isActive, CancellationToken ct);

    // Enqueues a delivery for every active webhook subscribed to eventType; the
    // background worker (Infrastructure) does the actual signed HTTP delivery + retries.
    Task DispatchEventAsync(string eventType, string instanceId, object payload, CancellationToken ct);
}
