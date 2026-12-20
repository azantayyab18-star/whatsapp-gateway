namespace WhatsAppGateway.Infrastructure.Configuration;

public class MessageWorkerOptions
{
    public const string SectionName = "MessageWorker";

    public int PollIntervalSeconds { get; set; } = 5;
    public int BatchSize { get; set; } = 20;
    public int PendingRecoveryMinutes { get; set; } = 5;

    public int LockLeaseSeconds { get; set; } = 60;

    public int MaxAttempts { get; set; } = 5;
}
