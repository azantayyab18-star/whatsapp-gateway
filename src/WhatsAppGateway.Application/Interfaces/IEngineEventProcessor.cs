namespace WhatsAppGateway.Application.Interfaces;

public interface IEngineEventProcessor
{
    // Processes up to `take` pending engine events in this call and
    // returns how many were successfully processed (for the worker's
    // logging) — a single malformed/unexpected event is logged and
    // skipped rather than aborting the rest of the batch.
    Task<int> ProcessPendingEventsAsync(int take, CancellationToken ct);
}
