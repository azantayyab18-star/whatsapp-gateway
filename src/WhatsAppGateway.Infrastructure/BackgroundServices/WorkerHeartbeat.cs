using System.Collections.Concurrent;

namespace WhatsAppGateway.Infrastructure.BackgroundServices;

public class WorkerHeartbeat
{
    private readonly ConcurrentDictionary<string, DateTime> _lastBeatUtc = new();

    public void Beat(string worker) => _lastBeatUtc[worker] = DateTime.UtcNow;

    public bool TryGetLastBeat(string worker, out DateTime lastBeatUtc) =>
        _lastBeatUtc.TryGetValue(worker, out lastBeatUtc);
}
