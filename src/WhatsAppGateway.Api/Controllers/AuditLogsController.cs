using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Api.Extensions;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Controllers;

// Read-only on purpose: IAuditLogService.RecordAsync exists (Phase 4) but is
// not exposed here. Letting external API callers directly inject their own
// "audit log" entries would undermine the log's trustworthiness — entries
// should come from the system's own actions, not a public POST endpoint.
// The Phase 5 spec's own test checklist for this resource lists only
// "retrieval, authorization, filtering" — no creation — which matches.
[ApiController]
[Authorize]
[Route("api/v1/audit-logs")]
public class AuditLogsController : TenantController
{
    private readonly IAuditLogService _auditLogService;

    public AuditLogsController(IAuditLogService auditLogService)
    {
        _auditLogService = auditLogService;
    }

    /// <summary>Retrieves the most recent audit log entries.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<AuditLogDto>), 200)]
    public async Task<IActionResult> GetRecent([FromQuery] int take = 50, CancellationToken ct = default) =>
        (await _auditLogService.GetRecentAsync(UserId, Math.Clamp(take, 1, 200), ct)).ToActionResult();
}
