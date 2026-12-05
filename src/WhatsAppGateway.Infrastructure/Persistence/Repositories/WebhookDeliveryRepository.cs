using System.Data;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Repositories;

public class WebhookDeliveryRepository : IWebhookDeliveryRepository
{
    // A single statement (CTE + UPDATE ... FROM ... RETURNING), so the
    // FOR UPDATE SKIP LOCKED lock is held only for the instant Postgres
    // needs to pick and mark rows — not across any application-level work.
    // SKIP LOCKED means a second worker running this same query concurrently
    // never blocks on, or picks, a row a first worker is already claiming;
    // it just sees the next unlocked candidate instead. The stale-claim
    // clause ("LockedAt" IS NULL OR "LockedAt" < @staleBefore) is what lets
    // a delivery a crashed worker claimed but never finished become
    // claimable again after its lease expires, without any manual cleanup.
    private const string ClaimDueSql = """
        WITH candidates AS (
            SELECT "Id"
            FROM "WebhookDeliveries"
            WHERE "Success" = false
              AND "NextAttemptAt" IS NOT NULL
              AND "NextAttemptAt" <= @asOf
              AND ("LockedAt" IS NULL OR "LockedAt" < @staleBefore)
            ORDER BY "NextAttemptAt"
            LIMIT @take
            FOR UPDATE SKIP LOCKED
        )
        UPDATE "WebhookDeliveries" AS d
        SET "LockedAt" = @now, "LockedBy" = @workerId
        FROM candidates c
        WHERE d."Id" = c."Id"
        RETURNING d."Id", d."WebhookId", d."EventId", d."EventType", d."Payload", d."AttemptCount",
                  d."Success", d."LastHttpStatus", d."LastError", d."CreatedAt", d."NextAttemptAt",
                  d."DeliveredAt", d."LockedAt", d."LockedBy";
        """;

    private readonly GatewayDbContext _context;

    public WebhookDeliveryRepository(GatewayDbContext context)
    {
        _context = context;
    }

    public Task<WebhookDelivery?> GetByIdAsync(Guid id, CancellationToken ct) =>
        _context.WebhookDeliveries.FirstOrDefaultAsync(d => d.Id == id, ct);

    public async Task<IReadOnlyList<WebhookDelivery>> GetRetryableAsync(
        DateTime asOfUtc, int take, CancellationToken ct) =>
        await _context.WebhookDeliveries
            .AsNoTracking()
            .Where(d => !d.Success && d.NextAttemptAt != null && d.NextAttemptAt <= asOfUtc)
            .OrderBy(d => d.NextAttemptAt)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<WebhookDelivery>> ClaimDueAsync(
        DateTime asOfUtc, int take, string workerId, TimeSpan staleAfter, CancellationToken ct)
    {
        var staleBefore = asOfUtc - staleAfter;
        var claimed = new List<WebhookDelivery>();

        var connection = _context.Database.GetDbConnection();
        var ownsConnection = connection.State != ConnectionState.Open;
        if (ownsConnection)
        {
            await connection.OpenAsync(ct);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = ClaimDueSql;

            AddParameter(command, "asOf", asOfUtc);
            AddParameter(command, "staleBefore", staleBefore);
            AddParameter(command, "take", take);
            AddParameter(command, "now", asOfUtc);
            AddParameter(command, "workerId", workerId);

            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                claimed.Add(ReadDelivery(reader));
            }
        }
        finally
        {
            if (ownsConnection)
            {
                await connection.CloseAsync();
            }
        }

        return claimed;
    }

    private static void AddParameter(IDbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static WebhookDelivery ReadDelivery(IDataRecord r) => new()
    {
        Id = r.GetGuid(0),
        WebhookId = r.GetGuid(1),
        EventId = r.GetString(2),
        EventType = r.GetString(3),
        Payload = r.GetString(4),
        AttemptCount = r.GetInt32(5),
        Success = r.GetBoolean(6),
        LastHttpStatus = r.IsDBNull(7) ? null : r.GetInt32(7),
        LastError = r.IsDBNull(8) ? null : r.GetString(8),
        CreatedAt = r.GetDateTime(9),
        NextAttemptAt = r.IsDBNull(10) ? null : r.GetDateTime(10),
        DeliveredAt = r.IsDBNull(11) ? null : r.GetDateTime(11),
        LockedAt = r.IsDBNull(12) ? null : r.GetDateTime(12),
        LockedBy = r.IsDBNull(13) ? null : r.GetString(13)
    };

    public async Task AddAsync(WebhookDelivery delivery, CancellationToken ct)
    {
        _context.WebhookDeliveries.Add(delivery);
        await _context.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(WebhookDelivery delivery, CancellationToken ct)
    {
        _context.WebhookDeliveries.Update(delivery);
        await _context.SaveChangesAsync(ct);
    }
}
