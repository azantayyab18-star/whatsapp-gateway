using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace WhatsAppGateway.Api.HealthChecks;

// Deferred in Phase 1/5 comments until IWhatsAppEngine had a real
// HTTP-backed implementation — Phase 6 is that point. Uses its own small
// named HttpClient (registered in Program.cs) rather than reusing
// WhatsMeowEngineClient's typed client, so a health-check failure can never
// be confused with (or interfere with) an actual engine operation's
// HttpClient state.
public class EngineHealthCheck : IHealthCheck
{
    private readonly HttpClient _http;

    public EngineHealthCheck(IHttpClientFactory httpClientFactory)
    {
        _http = httpClientFactory.CreateClient("engine-health");
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _http.GetAsync("/internal/health", cancellationToken);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy($"WhatsApp engine responded with {(int)response.StatusCode}.");
        }
        catch (Exception)
        {
            // Never surface the raw exception (could include the internal
            // base URL in its message) — a generic description is enough
            // for a health check consumer.
            return HealthCheckResult.Unhealthy("WhatsApp engine is unreachable.");
        }
    }
}
