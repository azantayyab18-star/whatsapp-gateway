using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace WhatsAppGateway.Infrastructure.Persistence;

// Lets `dotnet ef` tooling (migrations add/remove, database update, script)
// construct GatewayDbContext directly, without running the full ASP.NET Core
// host in Program.cs — which requires a real, reachable connection string
// just to start. `dotnet ef migrations add` only needs to build the model to
// diff against the last snapshot; it doesn't need a live database at all.
// `dotnet ef database update` does need one — supplied the same way
// production does (ConnectionStrings:Default / DATABASE_CONNECTION_STRING),
// read directly here since design-time tooling runs outside of Program.cs
// and can't reuse its guard clause.
public class GatewayDbContextFactory : IDesignTimeDbContextFactory<GatewayDbContext>
{
    public GatewayDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? Environment.GetEnvironmentVariable("DATABASE_CONNECTION_STRING");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Design-time-only placeholder, never dialed, so `dotnet ef
            // migrations add` can build the model with zero environment
            // configuration. Not a real credential, and Program.cs's own
            // guard clause is untouched — the running application still
            // throws if this isn't set. `dotnet ef database update` DOES
            // need a real, reachable connection string via one of the
            // environment variables above.
            connectionString =
                "Host=localhost;Port=5432;Database=whatsapp_gateway_design;Username=design_time;Password=design_time";
        }

        var optionsBuilder = new DbContextOptionsBuilder<GatewayDbContext>();
        optionsBuilder.UseNpgsql(connectionString);

        return new GatewayDbContext(optionsBuilder.Options);
    }
}
