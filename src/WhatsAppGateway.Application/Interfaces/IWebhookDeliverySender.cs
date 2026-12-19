using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IWebhookDeliverySender
{
    Task<WebhookDeliveryAttemptResult> SendAsync(
        string url, string secret, string eventId, string eventType, string payloadJson, CancellationToken ct);
}
