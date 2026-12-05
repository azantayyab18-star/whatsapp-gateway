using System.Collections.Concurrent;

namespace WhatsAppGateway.Infrastructure.BackgroundServices;

// Phase 7, Step 15 — minimal shared state so a health check can tell
// whether a background worker is actually still ticking, not just that the
// process is up. Each worker calls Beat(name) once per poll loop iteration
// (whether or not that iteration found any work) — WorkerHealthCheck
// compares the recorded timestamp against an expected interval. Singleton,
// in-memory only: this is liveness for the current process, not a durable
// record of anything.
public class WorkerHeartbeat
{
    private readonly ConcurrentDictionary<string, DateTime> _lastBeatUtc = new();

    public void Beat(string worker) => _lastBeatUtc[worker] = DateTime.UtcNow;

    public bool TryGetLastBeat(string worker, out DateTime lastBeatUtc) =>
        _lastBeatUtc.TryGetValue(worker, out lastBeatUtc);
}
