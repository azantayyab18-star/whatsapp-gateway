using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Infrastructure.Persistence;

namespace WhatsAppGateway.Api.Controllers;

[ApiController, Authorize(Roles = "Admin"), Route("api/v1/admin")]
public class AdminController(GatewayDbContext db) : ControllerBase
{
    [HttpGet("users")]
    public async Task<IActionResult> Users(CancellationToken ct)
    {
        var users = await db.Users.Where(u => u.Id != Guid.Empty).OrderBy(u => u.Email)
            .Select(u => new { u.Id, u.DisplayName, u.Email, u.IsAdmin, u.CreatedAt,
                Instances = db.Instances.Count(i => i.UserId == u.Id),
                Queued = db.Messages.Count(m => m.UserId == u.Id && m.Status == WhatsAppGateway.Domain.Enums.MessageStatus.Queued) })
            .ToListAsync(ct);
        return Ok(new { success = true, data = users });
    }
}
