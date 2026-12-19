using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Infrastructure.Configuration;

namespace WhatsAppGateway.Infrastructure.BackgroundServices;

// Delivers scheduled messages and transient retries from the durable queue.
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
        using (var sweepScope = _scopeFactory.CreateScope())
        {
            var messages = sweepScope.ServiceProvider.GetRequiredService<IMessageRepository>();
            var recovered = await messages.RecoverPendingAsync(DateTime.UtcNow,
                TimeSpan.FromMinutes(Math.Max(1, _options.PendingRecoveryMinutes)), ct);
            if (recovered > 0)
            {
                _logger.LogWarning("Recovered {Count} interrupted outbound messages", recovered);
            }
        }

        // Claim immediately before each send so slow earlier sends cannot consume
        // the processing lease of later messages in the same poll.
        for (var processed = 0; processed < _options.BatchSize; processed++)
        {
            ct.ThrowIfCancellationRequested();
            using var scope = _scopeFactory.CreateScope();
            var messages = scope.ServiceProvider.GetRequiredService<IMessageRepository>();
            var claimed = await messages.ClaimDueForRetryAsync(DateTime.UtcNow, 1, _workerId,
                TimeSpan.FromSeconds(_options.LockLeaseSeconds), ct);
            if (claimed.Count == 0) return;
            var message = claimed[0];
            try
            {
                var service = scope.ServiceProvider.GetRequiredService<IMessageService>();
                await service.RetryPendingAsync(message.UserId, message.Id, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Unexpected error processing message {MessageId}", message.Id);
            }
        }
    }
}
