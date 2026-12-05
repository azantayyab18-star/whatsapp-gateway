using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;

namespace WhatsAppGateway.Infrastructure.Persistence.Repositories;

public class MessageRepository : IMessageRepository
{
    // Phase 8 — identical shape/rationale to WebhookDeliveryRepository's
    // ClaimDueSql: a single CTE + UPDATE ... FROM ... RETURNING statement,
    // so FOR UPDATE SKIP LOCKED only holds its lock for the instant
    // Postgres needs to pick and mark rows. "Queued" is this table's
    // equivalent of WebhookDelivery's "Success = false" — a message only
    // ever becomes Queued (see MessageService.ApplySendResultAsync) once a
    // transient engine failure has scheduled it for retry, so this query's
    // WHERE clause is naturally exactly the messages that need one.
    private const string ClaimDueForRetrySql = """
        WITH candidates AS (
            SELECT "Id"
            FROM "Messages"
            WHERE "Status" = 'Queued'
              AND "NextAttemptAt" IS NOT NULL
              AND "NextAttemptAt" <= @asOf
              AND ("LockedAt" IS NULL OR "LockedAt" < @staleBefore)
            ORDER BY "NextAttemptAt"
            LIMIT @take
            FOR UPDATE SKIP LOCKED
        )
        UPDATE "Messages" AS m
        SET "LockedAt" = @now, "LockedBy" = @workerId
        FROM candidates c
        WHERE m."Id" = c."Id"
        RETURNING m."Id", m."InstanceId", m."RemoteJid", m."MessageType", m."Direction", m."Status",
                  m."Body", m."MediaUrl", m."ExternalMessageId", m."ErrorMessage", m."ClientMessageId",
                  m."AttemptCount", m."NextAttemptAt", m."LockedAt", m."LockedBy",
                  m."CreatedAt", m."SentAt", m."DeliveredAt", m."ReadAt";
        """;

    private readonly GatewayDbContext _context;

    public MessageRepository(GatewayDbContext context)
    {
        _context = context;
    }

    public Task<Message?> GetByIdAsync(Guid id, CancellationToken ct) =>
        _context.Messages.FirstOrDefaultAsync(m => m.Id == id, ct);

    public Task<Message?> GetByExternalMessageIdAsync(string externalMessageId, CancellationToken ct) =>
        _context.Messages.FirstOrDefaultAsync(m => m.ExternalMessageId == externalMessageId, ct);

    public Task<Message?> GetByClientMessageIdAsync(Guid instanceId, string clientMessageId, CancellationToken ct) =>
        _context.Messages.FirstOrDefaultAsync(
            m => m.InstanceId == instanceId && m.ClientMessageId == clientMessageId, ct);

    public async Task<IReadOnlyList<Message>> GetByInstanceAsync(
        Guid instanceId, int skip, int take, CancellationToken ct) =>
        await _context.Messages
            .AsNoTracking()
            .Where(m => m.InstanceId == instanceId)
            .OrderByDescending(m => m.CreatedAt)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Message>> GetByStatusAsync(
        MessageStatus status, int take, CancellationToken ct) =>
        await _context.Messages
            .AsNoTracking()
            .Where(m => m.Status == status)
            .OrderBy(m => m.CreatedAt) // FIFO — oldest first, deterministic
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Message>> ClaimDueForRetryAsync(
        DateTime asOfUtc, int take, string workerId, TimeSpan staleAfter, CancellationToken ct)
    {
        var staleBefore = asOfUtc - staleAfter;
        var claimed = new List<Message>();

        var connection = _context.Database.GetDbConnection();
        var ownsConnection = connection.State != ConnectionState.Open;
        if (ownsConnection)
        {
            await connection.OpenAsync(ct);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = ClaimDueForRetrySql;

            AddParameter(command, "asOf", asOfUtc);
            AddParameter(command, "staleBefore", staleBefore);
            AddParameter(command, "take", take);
            AddParameter(command, "now", asOfUtc);
            AddParameter(command, "workerId", workerId);

            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                claimed.Add(ReadMessage(reader));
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

    private static Message ReadMessage(IDataRecord r) => new()
    {
        Id = r.GetGuid(0),
        InstanceId = r.GetGuid(1),
        RemoteJid = r.GetString(2),
        MessageType = Enum.Parse<MessageType>(r.GetString(3)),
        Direction = Enum.Parse<MessageDirection>(r.GetString(4)),
        Status = Enum.Parse<MessageStatus>(r.GetString(5)),
        Body = r.IsDBNull(6) ? null : r.GetString(6),
        MediaUrl = r.IsDBNull(7) ? null : r.GetString(7),
        ExternalMessageId = r.IsDBNull(8) ? null : r.GetString(8),
        ErrorMessage = r.IsDBNull(9) ? null : r.GetString(9),
        ClientMessageId = r.IsDBNull(10) ? null : r.GetString(10),
        AttemptCount = r.GetInt32(11),
        NextAttemptAt = r.IsDBNull(12) ? null : r.GetDateTime(12),
        LockedAt = r.IsDBNull(13) ? null : r.GetDateTime(13),
        LockedBy = r.IsDBNull(14) ? null : r.GetString(14),
        CreatedAt = r.GetDateTime(15),
        SentAt = r.IsDBNull(16) ? null : r.GetDateTime(16),
        DeliveredAt = r.IsDBNull(17) ? null : r.GetDateTime(17),
        ReadAt = r.IsDBNull(18) ? null : r.GetDateTime(18)
    };

    public async Task AddAsync(Message message, CancellationToken ct)
    {
        _context.Messages.Add(message);
        await _context.SaveChangesAsync(ct);
    }

    // "IX_Messages_InstanceId_ClientMessageId" is EF's default name for
    // the composite unique index HasIndex(m => new { m.InstanceId,
    // m.ClientMessageId}) in MessageConfiguration — <Table>_<Col1>_<Col2>.
    // Matched by name (not just SqlState) so this only ever swallows
    // *this* specific constraint's violation, not some other unrelated
    // unique constraint that happens to also raise 23505.
    private const string ClientMessageIdUniqueIndexName = "IX_Messages_InstanceId_ClientMessageId";

    public async Task<bool> TryAddAsync(Message message, CancellationToken ct)
    {
        _context.Messages.Add(message);
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (
            ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg &&
            pg.ConstraintName == ClientMessageIdUniqueIndexName)
        {
            // The losing side of a genuine concurrent-insert race — not an
            // error from the caller's point of view (see this method's doc
            // comment on IMessageRepository). Detach the entity this
            // context tried and failed to insert, so it doesn't linger in
            // the change tracker in a broken state if this context/scope
            // is reused for anything else afterward.
            _context.Entry(message).State = EntityState.Detached;
            return false;
        }
    }

    public async Task UpdateAsync(Message message, CancellationToken ct)
    {
        _context.Messages.Update(message);
        await _context.SaveChangesAsync(ct);
    }
}
