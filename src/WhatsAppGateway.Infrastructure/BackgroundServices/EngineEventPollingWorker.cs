using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Infrastructure.Configuration;

namespace WhatsAppGateway.Infrastructure.BackgroundServices;

// Phase 7, Steps 3/10-12 — polls the (simulated) WhatsApp engine for
// pending events and hands them to IEngineEventProcessor, which persists
// them and fans out webhook deliveries. Pull-based on a timer, matching
// IWhatsAppEngine.GetPendingEventsAsync's own pull-on-read design (see that
// interface's doc comment) — this worker is what actually does the
// polling; the interface itself stays agnostic of how often that happens.
public class EngineEventPollingWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly EngineEventWorkerOptions _options;
    private readonly WorkerHeartbeat _heartbeat;
    private readonly ILogger<EngineEventPollingWorker> _logger;

    public EngineEventPollingWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<EngineEventWorkerOptions> options,
        WorkerHeartbeat heartbeat,
        ILogger<EngineEventPollingWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _heartbeat = heartbeat;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Engine event polling worker started (poll interval {IntervalSeconds}s, batch size {BatchSize})",
            _options.PollIntervalSeconds, _options.BatchSize);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _options.PollIntervalSeconds)));
        try
        {
            do
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var processor = scope.ServiceProvider.GetRequiredService<IEngineEventProcessor>();
                    var processed = await processor.ProcessPendingEventsAsync(_options.BatchSize, stoppingToken);
                    _heartbeat.Beat("engine-events");
                    if (processed > 0)
                    {
                        _logger.LogInformation("Engine event polling worker processed {Count} events", processed);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One bad poll must not kill this worker permanently
                    // (Step 3) — same rule as WebhookDeliveryWorker.
                    _logger.LogError(ex, "Engine event polling worker poll failed");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Expected on graceful shutdown.
        }

        _logger.LogInformation("Engine event polling worker stopped");
    }
}
