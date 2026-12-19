using System.Data;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Repositories;

public class WebhookDeliveryRepository : IWebhookDeliveryRepository
{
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
        RETURNING d."Id", d."UserId", d."WebhookId", d."EventId", d."EventType", d."Payload", d."AttemptCount",
                  d."Success", d."LastHttpStatus", d."LastError", d."CreatedAt", d."NextAttemptAt",
                  d."DeliveredAt", d."LockedAt", d."LockedBy";
        """;

    private readonly GatewayDbContext _context;

    public WebhookDeliveryRepository(GatewayDbContext context)
    {
        _context = context;
    }

    public Task<WebhookDelivery?> GetByIdAsync(Guid userId, Guid id, CancellationToken ct) =>
        _context.WebhookDeliveries.FirstOrDefaultAsync(d => d.Id == id && d.UserId == userId, ct);

    public async Task<IReadOnlyList<WebhookDelivery>> GetRetryableAsync(
        Guid userId, DateTime asOfUtc, int take, CancellationToken ct) =>
        await _context.WebhookDeliveries
            .AsNoTracking()
            .Where(d => d.UserId == userId && !d.Success && d.NextAttemptAt != null && d.NextAttemptAt <= asOfUtc)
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

    public async Task AddAsync(Guid userId, WebhookDelivery delivery, CancellationToken ct)
    {
        if (delivery.UserId != userId)
        {
            throw new InvalidOperationException("The delivery owner does not match the current user.");
        }

        var parentOwned = await _context.Webhooks.AnyAsync(
            w => w.Id == delivery.WebhookId && w.UserId == userId, ct);
        if (!parentOwned)
        {
            throw new InvalidOperationException("The delivery webhook does not belong to the current user.");
        }

        _context.WebhookDeliveries.Add(delivery);
        await _context.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(Guid userId, WebhookDelivery delivery, CancellationToken ct)
    {
        if (delivery.UserId != userId)
        {
            throw new InvalidOperationException("The delivery owner does not match the current user.");
        }

        _context.WebhookDeliveries.Update(delivery);
        await _context.SaveChangesAsync(ct);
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
        UserId = r.GetGuid(1),
        WebhookId = r.GetGuid(2),
        EventId = r.GetString(3),
        EventType = r.GetString(4),
        Payload = r.GetString(5),
        AttemptCount = r.GetInt32(6),
        Success = r.GetBoolean(7),
        LastHttpStatus = r.IsDBNull(8) ? null : r.GetInt32(8),
        LastError = r.IsDBNull(9) ? null : r.GetString(9),
        CreatedAt = r.GetDateTime(10),
        NextAttemptAt = r.IsDBNull(11) ? null : r.GetDateTime(11),
        DeliveredAt = r.IsDBNull(12) ? null : r.GetDateTime(12),
        LockedAt = r.IsDBNull(13) ? null : r.GetDateTime(13),
        LockedBy = r.IsDBNull(14) ? null : r.GetString(14)
    };
}
