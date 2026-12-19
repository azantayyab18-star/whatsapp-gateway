using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Services;

public class WebhookDeliveryService : IWebhookDeliveryService
{
    private static readonly TimeSpan BaseDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromHours(1);

    private readonly int _maxAttempts;
    private readonly IWebhookDeliveryRepository _deliveries;

    public WebhookDeliveryService(IWebhookDeliveryRepository deliveries, int maxAttempts = 8)
    {
        _deliveries = deliveries;
        _maxAttempts = maxAttempts;
    }

    public async Task<Result<WebhookDeliveryDto>> GetAsync(Guid userId, Guid deliveryId, CancellationToken ct)
    {
        var delivery = await _deliveries.GetByIdAsync(userId, deliveryId, ct);
        return delivery is null
            ? AppError.NotFound(ErrorCodes.WebhookDeliveryNotFound, $"Webhook delivery '{deliveryId}' was not found.")
            : Result<WebhookDeliveryDto>.Success(ToDto(delivery));
    }

    public async Task<Result<IReadOnlyList<WebhookDeliveryDto>>> GetRetryableAsync(
        Guid userId, int take, CancellationToken ct)
    {
        var retryable = await _deliveries.GetRetryableAsync(userId, DateTime.UtcNow, take, ct);
        return Result<IReadOnlyList<WebhookDeliveryDto>>.Success(retryable.Select(ToDto).ToList());
    }

    public async Task<Result<WebhookDeliveryDto>> RecordAttemptResultAsync(
        Guid userId, Guid deliveryId, RecordDeliveryAttemptRequest request, CancellationToken ct)
    {
        var delivery = await _deliveries.GetByIdAsync(userId, deliveryId, ct);
        if (delivery is null)
        {
            return AppError.NotFound(ErrorCodes.WebhookDeliveryNotFound, $"Webhook delivery '{deliveryId}' was not found.");
        }

        delivery.AttemptCount++;
        delivery.LastHttpStatus = request.HttpStatus;
        delivery.LastError = request.ErrorMessage;
        delivery.Success = request.Success;
        delivery.LockedAt = null;
        delivery.LockedBy = null;

        if (request.Success)
        {
            delivery.DeliveredAt = DateTime.UtcNow;
            delivery.NextAttemptAt = null;
        }
        else if (!request.IsTransient || delivery.AttemptCount >= _maxAttempts)
        {
            delivery.NextAttemptAt = null;
        }
        else
        {
            var backoff = TimeSpan.FromSeconds(
                Math.Min(BaseDelay.TotalSeconds * Math.Pow(2, delivery.AttemptCount - 1), MaxDelay.TotalSeconds));
            delivery.NextAttemptAt = DateTime.UtcNow.Add(backoff);
        }

        await _deliveries.UpdateAsync(userId, delivery, ct);
        return Result<WebhookDeliveryDto>.Success(ToDto(delivery));
    }

    private static WebhookDeliveryDto ToDto(WebhookDelivery d) => new(
        d.Id, d.WebhookId, d.EventId, d.EventType, d.AttemptCount, d.Success,
        d.LastHttpStatus, d.LastError, d.CreatedAt, d.NextAttemptAt, d.DeliveredAt);
}
