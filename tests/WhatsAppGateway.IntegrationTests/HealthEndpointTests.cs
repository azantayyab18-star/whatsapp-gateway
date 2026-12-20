using System.Net;
using FluentAssertions;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

// Requires Docker running locally — see GatewayApiFactory for why.
//
// This targets ASP.NET Core's built-in /health endpoint (app.MapHealthChecks
// in Program.cs), which actually runs the "postgres" AddNpgSql check against
// GatewayApiFactory's real Testcontainers-backed database — unlike the
// custom, static /api/v1/health controller, this one genuinely exercises
// PostgreSQL connectivity. With no custom ResponseWriter configured, ASP.NET
// Core's default health check response is a plain-text body equal to the
// aggregate status ("Healthy"/"Degraded"/"Unhealthy"), with HTTP 200 for
// Healthy and 503 for Unhealthy — so asserting both the status code and the
// body confirms Postgres was reachable, not just that the process is up.
public class HealthEndpointTests : IClassFixture<GatewayApiFactory>
{
    private readonly GatewayApiFactory _factory;

    public HealthEndpointTests(GatewayApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Health_endpoint_reports_postgres_healthy()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().Be("Healthy");
    }

    [Fact]
    public async Task Api_responses_include_security_headers()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/health");
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("camera=()", response.Headers.GetValues("Permissions-Policy").Single());
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", policy);
        Assert.Contains("img-src 'self' data:", policy);
    }
}
