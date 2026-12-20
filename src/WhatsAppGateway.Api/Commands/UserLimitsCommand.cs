using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Infrastructure.Persistence;

namespace WhatsAppGateway.Api.Commands;

public static class UserLimitsCommand
{
    public static async Task<bool> ExecuteAsync(GatewayDbContext db, string[] args)
    {
        if (args.Length != 6 || string.IsNullOrWhiteSpace(args[1]) ||
            args[2] != "--max-instances" || !int.TryParse(args[3], out var instances) || instances <= 0 ||
            args[4] != "--daily-messages" || !int.TryParse(args[5], out var messages) || messages <= 0)
        {
            throw new ArgumentException("Usage: set-user-limits <email> --max-instances N --daily-messages N (positive integers)");
        }

        var email = args[1].Trim().ToUpperInvariant();
        return await db.Users.Where(u => u.NormalizedEmail == email && u.IsActive)
            .ExecuteUpdateAsync(update => update
                .SetProperty(u => u.MaxInstances, instances)
                .SetProperty(u => u.DailyMessageLimit, messages)) == 1;
    }
}
