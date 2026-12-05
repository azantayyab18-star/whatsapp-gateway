namespace WhatsAppGateway.Infrastructure.Configuration;

// Phase 7 — configurable knobs for EngineEventPollingWorker.
public class EngineEventWorkerOptions
{
    public const string SectionName = "EngineEventWorker";

    public int PollIntervalSeconds { get; set; } = 3;
    public int BatchSize { get; set; } = 50;
}
