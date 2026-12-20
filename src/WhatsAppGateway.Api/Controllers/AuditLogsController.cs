using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Api.Extensions;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Controllers;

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
