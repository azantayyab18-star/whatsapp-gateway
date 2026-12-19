using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Infrastructure.Configuration;

namespace WhatsAppGateway.Infrastructure.BackgroundServices;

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
