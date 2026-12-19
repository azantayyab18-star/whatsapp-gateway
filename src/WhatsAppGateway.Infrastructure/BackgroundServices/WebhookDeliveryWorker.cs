using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Infrastructure.Configuration;

namespace WhatsAppGateway.Infrastructure.BackgroundServices;

// Phase 7, Steps 3-6 — the durable webhook delivery/retry worker. A hosted
// service owned by the ASP.NET Core host (registered via AddHostedService
// in Program.cs), not a fire-and-forget Task started from a request
// handler (Step 19's explicit rule) — the host starts it after building,
// and gives it a real shutdown signal via the CancellationToken passed to
// ExecuteAsync, which PeriodicTimer honors immediately rather than
// finishing a full poll interval first.
public class WebhookDeliveryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly WebhookWorkerOptions _options;
    private readonly WorkerHeartbeat _heartbeat;
    private readonly ILogger<WebhookDeliveryWorker> _logger;
    private readonly string _workerId;

    public WebhookDeliveryWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<WebhookWorkerOptions> options,
        WorkerHeartbeat heartbeat,
        ILogger<WebhookDeliveryWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _heartbeat = heartbeat;
        _logger = logger;
        // Host name + process id — enough to tell claims apart across
        // worker instances/restarts in logs and in WebhookDelivery.LockedBy;
        // never parsed back, purely for observability (Step 14).
        _workerId = $"{Environment.MachineName}:{Environment.ProcessId}";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Webhook delivery worker {WorkerId} started (poll interval {IntervalSeconds}s, batch size {BatchSize})",
            _workerId, _options.PollIntervalSeconds, _options.BatchSize);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _options.PollIntervalSeconds)));
        try
        {
            do
            {
                try
                {
                    await ProcessDueDeliveriesAsync(stoppingToken);
                    _heartbeat.Beat("webhook-delivery");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A single bad poll/job must not kill the worker
                    // permanently (Step 3) — log and try again next tick.
                    _logger.LogError(ex, "Webhook delivery worker {WorkerId} poll failed", _workerId);
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Expected on graceful shutdown — not an error.
        }

        _logger.LogInformation("Webhook delivery worker {WorkerId} stopped", _workerId);
    }

    private async Task ProcessDueDeliveriesAsync(CancellationToken ct)
    {
        // A fresh DI scope per poll: repositories/DbContext are scoped
        // services, and this worker is a singleton hosted service, so it
        // must never hold one scope open across its entire lifetime (that
        // would pin a single DbContext/connection for as long as the app
        // runs). Short-lived scope per unit of work mirrors how a normal
        // HTTP request gets its own scope.
        using var scope = _scopeFactory.CreateScope();
        var deliveries = scope.ServiceProvider.GetRequiredService<IWebhookDeliveryRepository>();

        // Claim: one short, atomic transaction (FOR UPDATE SKIP LOCKED),
        // no HTTP work inside it (Step 4/5).
        var claimed = await deliveries.ClaimDueAsync(
            DateTime.UtcNow, _options.BatchSize, _workerId, TimeSpan.FromSeconds(_options.LockLeaseSeconds), ct);

        if (claimed.Count == 0)
        {
            return;
        }

        _logger.LogInformation(
            "Webhook delivery worker {WorkerId} claimed {Count} due deliveries", _workerId, claimed.Count);

        // Resolved only once there's actually something to deliver — an
        // idle poll (the common case) never needs IWebhookRepository,
        // IWebhookDeliveryService, IWebhookDeliverySender, or
        // IWebhookSecretProtector, so a missing/misconfigured encryption
        // key (see AesGcmWebhookSecretProtector) only ever surfaces when a
        // delivery genuinely needs signing, not on every empty tick.
        var webhooks = scope.ServiceProvider.GetRequiredService<IWebhookRepository>();
        var deliveryService = scope.ServiceProvider.GetRequiredService<IWebhookDeliveryService>();
        var sender = scope.ServiceProvider.GetRequiredService<IWebhookDeliverySender>();
        var secretProtector = scope.ServiceProvider.GetRequiredService<IWebhookSecretProtector>();

        foreach (var delivery in claimed)
        {
            ct.ThrowIfCancellationRequested();
            await ProcessOneAsync(delivery, webhooks, deliveryService, sender, secretProtector, ct);
        }
    }

    private async Task ProcessOneAsync(
        WebhookDelivery delivery,
        IWebhookRepository webhooks,
        IWebhookDeliveryService deliveryService,
        IWebhookDeliverySender sender,
        IWebhookSecretProtector secretProtector,
        CancellationToken ct)
    {
        try
        {
            var webhook = await webhooks.GetByIdAsync(delivery.UserId, delivery.WebhookId, ct);
            if (webhook is null || !webhook.IsActive)
            {
                // Subscriber was deleted/disabled after this delivery was
                // enqueued — nothing left to deliver to. Recorded as a
                // permanent (non-transient) failure so it terminates
                // immediately rather than retrying forever against a
                // webhook that no longer exists or is turned off.
                await deliveryService.RecordAttemptResultAsync(
                    delivery.UserId, delivery.Id,
                    new RecordDeliveryAttemptRequest(false, null, "Webhook no longer active.", IsTransient: false),
                    ct);
                return;
            }

            string secret;
            try
            {
                secret = secretProtector.Unprotect(webhook.SecretHash);
            }
            catch (Exception ex)
            {
                // Never log the ciphertext or any derived key material —
                // only that decryption failed (Step 14/20).
                _logger.LogError(ex,
                    "Could not decrypt secret for webhook {WebhookId} — cannot sign delivery {DeliveryId}",
                    webhook.Id, delivery.Id);
                await deliveryService.RecordAttemptResultAsync(
                    delivery.UserId, delivery.Id,
                    new RecordDeliveryAttemptRequest(
                        false, null, "Webhook secret could not be decrypted.", IsTransient: false),
                    ct);
                return;
            }

            var attempt = await sender.SendAsync(
                webhook.Url, secret, delivery.EventId, delivery.EventType, delivery.Payload, ct);

            await deliveryService.RecordAttemptResultAsync(
                delivery.UserId, delivery.Id,
                new RecordDeliveryAttemptRequest(attempt.Success, attempt.HttpStatus, attempt.ErrorMessage, attempt.IsTransient),
                ct);

            if (attempt.Success)
            {
                _logger.LogInformation("Webhook delivery {DeliveryId} succeeded", delivery.Id);
            }
            else if (attempt.IsTransient)
            {
                _logger.LogInformation(
                    "Webhook delivery {DeliveryId} failed transiently (HTTP {Status}) — retry scheduled",
                    delivery.Id, attempt.HttpStatus);
            }
            else
            {
                _logger.LogWarning(
                    "Webhook delivery {DeliveryId} failed permanently (HTTP {Status})", delivery.Id, attempt.HttpStatus);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Anything unexpected (not an HTTP-classified failure) — record
            // it as transient so it gets a normal backoff retry, and either
            // way this clears the claim (RecordAttemptResultAsync always
            // clears LockedAt/LockedBy) rather than leaving it locked
            // (Step 13).
            _logger.LogError(ex, "Unexpected error processing webhook delivery {DeliveryId}", delivery.Id);
            await deliveryService.RecordAttemptResultAsync(
                delivery.UserId, delivery.Id,
                new RecordDeliveryAttemptRequest(false, null, "Unexpected worker error.", IsTransient: true),
                ct);
        }
    }
}
