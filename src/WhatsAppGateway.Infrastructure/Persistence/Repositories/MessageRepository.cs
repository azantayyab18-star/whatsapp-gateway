using WhatsAppGateway.Application.Common;
using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;

namespace WhatsAppGateway.Infrastructure.Persistence.Repositories;

public class MessageRepository : IMessageRepository
{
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
        RETURNING m."Id", m."UserId", m."InstanceId", m."RemoteJid", m."MessageType", m."Direction", m."Status",
                  m."Body", m."MediaUrl", m."FileName", m."MimeType", m."ExternalMessageId", m."ErrorMessage",
                  m."ClientMessageId", m."AttemptCount", m."NextAttemptAt", m."LockedAt", m."LockedBy",
                  m."CreatedAt", m."SentAt", m."DeliveredAt", m."ReadAt";
        """;

    private const string ClientMessageIdUniqueIndexName = "IX_Messages_InstanceId_ClientMessageId";

    private readonly GatewayDbContext _context;

    public MessageRepository(GatewayDbContext context)
    {
        _context = context;
    }

    public Task<Message?> GetByIdAsync(Guid userId, Guid id, CancellationToken ct) =>
        _context.Messages.FirstOrDefaultAsync(m => m.Id == id && m.UserId == userId, ct);

    public Task<Message?> GetByExternalMessageIdAsync(
        Guid userId, Guid instanceId, string externalMessageId, CancellationToken ct) =>
        _context.Messages.FirstOrDefaultAsync(
            m => m.UserId == userId && m.InstanceId == instanceId && m.ExternalMessageId == externalMessageId, ct);

    public Task<Message?> GetByClientMessageIdAsync(
        Guid userId, Guid instanceId, string clientMessageId, CancellationToken ct) =>
        _context.Messages.FirstOrDefaultAsync(
            m => m.UserId == userId && m.InstanceId == instanceId && m.ClientMessageId == clientMessageId, ct);

    public async Task<IReadOnlyList<Message>> GetByInstanceAsync(
        Guid userId, Guid instanceId, int skip, int take, CancellationToken ct) =>
        await _context.Messages
            .AsNoTracking()
            .Where(m => m.UserId == userId && m.InstanceId == instanceId)
            .OrderByDescending(m => m.CreatedAt)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Message>> GetByStatusAsync(
        Guid userId, MessageStatus status, int take, CancellationToken ct) =>
        await _context.Messages
            .AsNoTracking()
            .Where(m => m.UserId == userId && m.Status == status)
            .OrderBy(m => m.CreatedAt)
            .Take(take)
            .ToListAsync(ct);

    public async Task<int> RecoverPendingAsync(DateTime nowUtc, TimeSpan pendingAge, CancellationToken ct)
    {
        var cutoff = nowUtc - pendingAge;
        var recovered = await _context.Database.SqlQuery<Guid>($"""
            UPDATE "Messages"
            SET "Status" = CASE WHEN "AttemptCount" = 0 THEN 'Queued' ELSE 'Failed' END,
                "NextAttemptAt" = CASE WHEN "AttemptCount" = 0 THEN {nowUtc} ELSE NULL END,
                "ErrorMessage" = CASE WHEN "AttemptCount" = 0 THEN NULL ELSE 'Delivery was interrupted before completion.' END,
                "LockedAt" = NULL, "LockedBy" = NULL
            WHERE "Status" = 'Pending' AND "Direction" = 'Outbound' AND "CreatedAt" < {cutoff}
            RETURNING "Id" AS "Value"
            """).ToListAsync(ct);
        return recovered.Count;
    }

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

    public async Task<Result<Message>> AddOutboundWithinLimitAsync(Guid userId, Message message, CancellationToken ct)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(ct);
        var user = await _context.Users
            .FromSqlInterpolated($"""SELECT * FROM "Users" WHERE "Id" = {userId} FOR UPDATE""")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (user is null || !user.IsActive)
        {
            return AppError.Unauthorized("The account is unavailable.");
        }

        if (message.ClientMessageId is { } key)
        {
            var existing = await GetByClientMessageIdAsync(userId, message.InstanceId, key, ct);
            if (existing is not null)
            {
                return Result<Message>.Success(existing);
            }
        }

        message.CreatedAt = DateTime.UtcNow;
        var today = message.CreatedAt.Date;
        var count = await _context.Messages.CountAsync(m =>
            m.UserId == userId && m.Direction == MessageDirection.Outbound && m.CreatedAt >= today, ct);
        if (count >= user.DailyMessageLimit)
        {
            return AppError.RateLimited("The account has reached its daily message limit.");
        }

        await AddAsync(userId, message, ct);
        await transaction.CommitAsync(ct);
        return Result<Message>.Success(message);
    }

    public async Task AddAsync(Guid userId, Message message, CancellationToken ct)
    {
        await EnsureParentOwnerAsync(userId, message, ct);
        _context.Messages.Add(message);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<bool> TryAddAsync(Guid userId, Message message, CancellationToken ct)
    {
        await EnsureParentOwnerAsync(userId, message, ct);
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
            _context.Entry(message).State = EntityState.Detached;
            return false;
        }
    }

    public async Task UpdateAsync(Guid userId, Message message, CancellationToken ct)
    {
        if (message.UserId != userId)
        {
            throw new InvalidOperationException("The message owner does not match the current user.");
        }

        _context.Messages.Update(message);
        await _context.SaveChangesAsync(ct);
    }

    private async Task EnsureParentOwnerAsync(Guid userId, Message message, CancellationToken ct)
    {
        if (message.UserId != userId)
        {
            throw new InvalidOperationException("The message owner does not match the current user.");
        }

        var parentOwned = await _context.Instances.AnyAsync(
            i => i.Id == message.InstanceId && i.UserId == userId, ct);
        if (!parentOwned)
        {
            throw new InvalidOperationException("The message instance does not belong to the current user.");
        }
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
        UserId = r.GetGuid(1),
        InstanceId = r.GetGuid(2),
        RemoteJid = r.GetString(3),
        MessageType = Enum.Parse<MessageType>(r.GetString(4)),
        Direction = Enum.Parse<MessageDirection>(r.GetString(5)),
        Status = Enum.Parse<MessageStatus>(r.GetString(6)),
        Body = r.IsDBNull(7) ? null : r.GetString(7),
        MediaUrl = r.IsDBNull(8) ? null : r.GetString(8),
        FileName = r.IsDBNull(9) ? null : r.GetString(9),
        MimeType = r.IsDBNull(10) ? null : r.GetString(10),
        ExternalMessageId = r.IsDBNull(11) ? null : r.GetString(11),
        ErrorMessage = r.IsDBNull(12) ? null : r.GetString(12),
        ClientMessageId = r.IsDBNull(13) ? null : r.GetString(13),
        AttemptCount = r.GetInt32(14),
        NextAttemptAt = r.IsDBNull(15) ? null : r.GetDateTime(15),
        LockedAt = r.IsDBNull(16) ? null : r.GetDateTime(16),
        LockedBy = r.IsDBNull(17) ? null : r.GetString(17),
        CreatedAt = r.GetDateTime(18),
        SentAt = r.IsDBNull(19) ? null : r.GetDateTime(19),
        DeliveredAt = r.IsDBNull(20) ? null : r.GetDateTime(20),
        ReadAt = r.IsDBNull(21) ? null : r.GetDateTime(21)
    };
}
