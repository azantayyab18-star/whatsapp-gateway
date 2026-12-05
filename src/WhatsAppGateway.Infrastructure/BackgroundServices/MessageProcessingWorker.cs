using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Infrastructure.Configuration;

namespace WhatsAppGateway.Infrastructure.BackgroundServices;

// Phase 8, Steps 3/4/6 — the message-retry worker. Deliberately narrow in
// scope: it does NOT send every outbound message (the first attempt stays
// synchronous inside MessageService.SendTextAsync/SendMediaAsync — see
// that class's doc comment for why); it only retries messages whose first
// attempt failed *transiently* and were scheduled for a later retry
// (Status=Queued, NextAttemptAt set). Structurally this is the same hosted-
// service pattern as WebhookDeliveryWorker (Phase 7): a BackgroundService
// owned by the ASP.NET Core host, PeriodicTimer loop, fresh DI scope per
// poll, one bad iteration/message never kills the worker.
public class MessageProcessingWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MessageWorkerOptions _options;
    private readonly WorkerHeartbeat _heartbeat;
    private readonly ILogger<MessageProcessingWorker> _logger;
    private readonly string _workerId;

    public MessageProcessingWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<MessageWorkerOptions> options,
        WorkerHeartbeat heartbeat,
        ILogger<MessageProcessingWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _heartbeat = heartbeat;
        _logger = logger;
        // Host name + process id — same purpose as WebhookDeliveryWorker's:
        // tells claims apart across worker instances/restarts in logs and
        // in Message.LockedBy; never parsed back.
        _workerId = $"{Environment.MachineName}:{Environment.ProcessId}";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Message processing worker {WorkerId} started (poll interval {IntervalSeconds}s, batch size {BatchSize})",
            _workerId, _options.PollIntervalSeconds, _options.BatchSize);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _options.PollIntervalSeconds)));
        try
        {
            do
            {
                try
                {
                    await ProcessDueMessagesAsync(stoppingToken);
                    _heartbeat.Beat("message-processing");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A single bad poll/message must not kill the worker
                    // permanently (Step 3) — log and try again next tick.
                    _logger.LogError(ex, "Message processing worker {WorkerId} poll failed", _workerId);
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Expected on graceful shutdown — not an error.
        }

        _logger.LogInformation("Message processing worker {WorkerId} stopped", _workerId);
    }

    private async Task ProcessDueMessagesAsync(CancellationToken ct)
    {
        // Fresh DI scope per poll — see WebhookDeliveryWorker's identical
        // rationale (a singleton hosted service must never pin one scoped
        // DbContext/connection open for its entire lifetime).
        using var scope = _scopeFactory.CreateScope();
        var messages = scope.ServiceProvider.GetRequiredService<IMessageRepository>();

        // Claim: one short, atomic transaction (FOR UPDATE SKIP LOCKED),
        // no engine call inside it (Step 3/6) — identical shape to
        // WebhookDeliveryRepository.ClaimDueAsync.
        var claimed = await messages.ClaimDueForRetryAsync(
            DateTime.UtcNow, _options.BatchSize, _workerId, TimeSpan.FromSeconds(_options.LockLeaseSeconds), ct);

        if (claimed.Count == 0)
        {
            return;
        }

        _logger.LogInformation(
            "Message processing worker {WorkerId} claimed {Count} due messages", _workerId, claimed.Count);

        // Resolved only once there's actually something to retry — an idle
        // poll (the common case) never needs IMessageService or anything
        // it depends on.
        var messageService = scope.ServiceProvider.GetRequiredService<IMessageService>();

        foreach (var message in claimed)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await messageService.RetryPendingAsync(message.Id, ct);
                _logger.LogInformation("Message processing worker retried message {MessageId}", message.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Never log message Body/MediaUrl (Step 11/20 — no message
                // bodies in logs) — only the id, which is enough to
                // correlate. This delivery's own lease will simply expire
                // (LockLeaseSeconds) and become reclaimable again — no
                // separate cleanup needed (Step 6/7's recovery path).
                _logger.LogError(ex, "Unexpected error retrying message {MessageId}", message.Id);
            }
        }
    }
}
