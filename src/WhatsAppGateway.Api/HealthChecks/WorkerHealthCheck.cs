using Microsoft.Extensions.Diagnostics.HealthChecks;
using WhatsAppGateway.Infrastructure.BackgroundServices;

namespace WhatsAppGateway.Api.HealthChecks;

// Phase 7, Step 15 — reports Unhealthy only once a worker hasn't ticked
// within a generous multiple of its configured poll interval (tolerates
// one slow poll without flapping); Healthy before the first tick too,
// since "hasn't reported yet" during startup is not the same as "has
// stopped". Registered per worker via AddTypeActivatedCheck in Program.cs,
// which supplies workerName/staleAfter as constructor args alongside the
// DI-resolved WorkerHeartbeat singleton.
public class WorkerHealthCheck : IHealthCheck
{
    private readonly WorkerHeartbeat _heartbeat;
    private readonly string _workerName;
    private readonly TimeSpan _staleAfter;

    public WorkerHealthCheck(WorkerHeartbeat heartbeat, string workerName, TimeSpan staleAfter)
    {
        _heartbeat = heartbeat;
        _workerName = workerName;
        _staleAfter = staleAfter;
    }

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!_heartbeat.TryGetLastBeat(_workerName, out var lastBeatUtc))
        {
            return Task.FromResult(HealthCheckResult.Healthy($"{_workerName} has not reported yet (starting up)."));
        }

        var age = DateTime.UtcNow - lastBeatUtc;
        return Task.FromResult(age <= _staleAfter
            ? HealthCheckResult.Healthy($"{_workerName} last ticked {age.TotalSeconds:F0}s ago.")
            : HealthCheckResult.Unhealthy($"{_workerName} has not ticked in {age.TotalSeconds:F0}s."));
    }
}
