namespace WhatsAppGateway.Infrastructure.Configuration;

public class WebhookWorkerOptions
{
    public const string SectionName = "WebhookWorker";

    public int PollIntervalSeconds { get; set; } = 5;
    public int BatchSize { get; set; } = 20;

    public int LockLeaseSeconds { get; set; } = 60;

    public int MaxAttempts { get; set; } = 8;
}
