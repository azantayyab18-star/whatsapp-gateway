using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Caching.Memory;
using WhatsAppGateway.Application.Repositories;

namespace WhatsAppGateway.Api.Authentication;

public sealed class SessionValidation : JwtBearerEvents
{
    private sealed record AccountStatus(bool IsActive, bool IsAdmin)
    {
        public bool Allows(bool admin) => IsActive && IsAdmin == admin;
    }

    public override async Task TokenValidated(TokenValidatedContext context)
    {
        var principal = context.Principal!;
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
        {
            context.Fail("Missing account identifier.");
            return;
        }

        var admin = principal.IsInRole("Admin");
        var services = context.HttpContext.RequestServices;
        var cache = services.GetRequiredService<IMemoryCache>();
        var key = (typeof(SessionValidation), id);
        if (!cache.TryGetValue<AccountStatus>(key, out var account) || !account!.Allows(admin))
        {
            // A freshly issued token can carry a role change made during the cache window.
            var user = await services.GetRequiredService<IUserRepository>()
                .GetByIdAsync(id, context.HttpContext.RequestAborted);
            account = new AccountStatus(user?.IsActive == true, user?.IsAdmin == true);
            cache.Set(key, account, TimeSpan.FromSeconds(30));
        }

        if (!account.Allows(admin))
        {
            context.Fail("The account is inactive or its role has changed.");
        }
    }
}
