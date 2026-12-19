using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;

namespace WhatsAppGateway.Api.Controllers;

public abstract class TenantController : ControllerBase
{
    protected Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
