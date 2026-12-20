using Microsoft.Extensions.Diagnostics.HealthChecks;
using WhatsAppGateway.Infrastructure.BackgroundServices;

namespace WhatsAppGateway.Api.HealthChecks;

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
