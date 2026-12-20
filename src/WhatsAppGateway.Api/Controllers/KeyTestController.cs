using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Api.Authentication;
using WhatsAppGateway.Api.Middleware;
using WhatsAppGateway.Infrastructure.Persistence;

namespace WhatsAppGateway.Api.Controllers;

[ApiController]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationOptions.SchemeName)]
[Route("api/v1/key-test")]
public sealed class KeyTestController(GatewayDbContext db) : TenantController
{
    [HttpGet, KeyTest]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var id = Guid.Parse(User.FindFirstValue(ApiKeyAuthenticationHandler.KeyIdClaim)!);
        var key = await db.ApiKeys.AsNoTracking().Where(k => k.UserId == UserId && k.Id == id)
            .Select(k => new { k.Id, k.Name, k.InstanceId, InstanceName = k.Instance == null ? null : k.Instance.Name })
            .SingleOrDefaultAsync(ct);
        return key is null ? Unauthorized() : Ok(new { success = true, data = key });
    }
}
