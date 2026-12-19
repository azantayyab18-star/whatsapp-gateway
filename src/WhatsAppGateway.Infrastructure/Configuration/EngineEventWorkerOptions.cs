namespace WhatsAppGateway.Infrastructure.Configuration;

public class EngineEventWorkerOptions
{
    public const string SectionName = "EngineEventWorker";

    public int PollIntervalSeconds { get; set; } = 3;
    public int BatchSize { get; set; } = 50;
}
