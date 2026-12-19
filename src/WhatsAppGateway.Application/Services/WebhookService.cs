using System.Text.Json;
using FluentValidation;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Services;

public class WebhookService : IWebhookService
{
    private readonly IWebhookRepository _webhooks;
    private readonly IWebhookDeliveryRepository _deliveries;
    private readonly IValidator<RegisterWebhookRequest> _registerValidator;
    private readonly IWebhookSecretProtector _secretProtector;

    public WebhookService(
        IWebhookRepository webhooks,
        IWebhookDeliveryRepository deliveries,
        IValidator<RegisterWebhookRequest> registerValidator,
        IWebhookSecretProtector secretProtector)
    {
        _webhooks = webhooks;
        _deliveries = deliveries;
        _registerValidator = registerValidator;
        _secretProtector = secretProtector;
    }

    public async Task<Result<WebhookDto>> RegisterAsync(
        Guid userId, RegisterWebhookRequest request, CancellationToken ct)
    {
        var validation = await _registerValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return AppError.BadRequest(ErrorCodes.ValidationFailed, validation.ToString());
        }

        var webhook = new Webhook
        {
            UserId = userId,
            Url = request.Url,
            Events = string.Join(",", request.Events),
            SecretHash = _secretProtector.Protect(request.Secret),
            IsActive = true
        };

        await _webhooks.AddAsync(userId, webhook, ct);
        return Result<WebhookDto>.Success(ToDto(webhook));
    }

    public async Task<Result<IReadOnlyList<WebhookDto>>> ListAsync(Guid userId, CancellationToken ct)
    {
        var webhooks = await _webhooks.GetAllAsync(userId, ct);
        return Result<IReadOnlyList<WebhookDto>>.Success(webhooks.Select(ToDto).ToList());
    }

    public async Task<Result<WebhookDto>> GetAsync(Guid userId, Guid webhookId, CancellationToken ct)
    {
        var webhook = await _webhooks.GetByIdAsync(userId, webhookId, ct);
        return webhook is null
            ? AppError.NotFound(ErrorCodes.WebhookNotFound, $"Webhook '{webhookId}' was not found.")
            : Result<WebhookDto>.Success(ToDto(webhook));
    }

    public async Task<Result<WebhookDto>> SetActiveAsync(
        Guid userId, Guid webhookId, bool isActive, CancellationToken ct)
    {
        var webhook = await _webhooks.GetByIdAsync(userId, webhookId, ct);
        if (webhook is null)
        {
            return AppError.NotFound(ErrorCodes.WebhookNotFound, $"Webhook '{webhookId}' was not found.");
        }

        webhook.IsActive = isActive;
        await _webhooks.UpdateAsync(userId, webhook, ct);
        return Result<WebhookDto>.Success(ToDto(webhook));
    }

    public async Task<Result<bool>> DeleteAsync(Guid userId, Guid webhookId, CancellationToken ct)
    {
        var deleted = await _webhooks.DeleteAsync(userId, webhookId, ct);
        return deleted
            ? Result<bool>.Success(true)
            : AppError.NotFound(ErrorCodes.WebhookNotFound, $"Webhook '{webhookId}' was not found.");
    }

    public async Task DispatchEventAsync(
        Guid userId, string eventType, string instanceId, object payload, CancellationToken ct)
    {
        var activeWebhooks = await _webhooks.GetActiveAsync(userId, ct);
        var subscribed = activeWebhooks.Where(w => w.Events.Split(',').Contains(eventType));
        var envelope = new { @event = eventType, instanceId, timestamp = DateTime.UtcNow, data = payload };
        var payloadJson = JsonSerializer.Serialize(envelope);

        foreach (var webhook in subscribed)
        {
            var delivery = new WebhookDelivery
            {
                UserId = userId,
                WebhookId = webhook.Id,
                EventId = Guid.NewGuid().ToString("N"),
                EventType = eventType,
                Payload = payloadJson,
                Success = false,
                NextAttemptAt = DateTime.UtcNow
            };

            await _deliveries.AddAsync(userId, delivery, ct);
        }
    }

    private static WebhookDto ToDto(Webhook w) => new(
        w.Id, w.Url, w.Events.Split(',', StringSplitOptions.RemoveEmptyEntries), w.IsActive, w.CreatedAt);
}
