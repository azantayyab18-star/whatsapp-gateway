using Microsoft.AspNetCore.Mvc;

namespace WhatsAppGateway.Api.Controllers;

[ApiController]
[Route("api/v1/health")]
public class HealthController : ControllerBase
{
    // Aggregate health is also wired through /health via AddHealthChecks() in Program.cs
    // (checks Postgres, and — once the engine client exists — the Go whatsapp-engine).
    // This endpoint gives a simple, stable JSON shape matching the spec for
    // consumers that don't want to parse the ASP.NET Core health check report format.
    [HttpGet]
    public IActionResult Get()
    {
        return Ok(new
        {
            status = "healthy",
            timestamp = DateTime.UtcNow
        });
    }
}
