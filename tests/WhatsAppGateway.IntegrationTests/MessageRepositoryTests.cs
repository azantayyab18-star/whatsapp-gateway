using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;
using WhatsAppGateway.Infrastructure.Persistence;
using WhatsAppGateway.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(RepositoryTestCollection))]
public class MessageRepositoryTests : IAsyncLifetime
{
    private readonly PostgresContainerFixture _fixture;
    private GatewayDbContext _context = default!;
    private MessageRepository _repository = default!;
    private Instance _instance = default!;

    public MessageRepositoryTests(PostgresContainerFixture fixture)
    {
        _fixture = fixture;
    }

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseNpgsql(_fixture.Container.GetConnectionString())
            .Options;
        _context = new GatewayDbContext(options);
        await _context.Database.MigrateAsync();
        _repository = new MessageRepository(_context);

        // Every message needs a parent Instance (FK) — one per test class
        // instance (xUnit creates a fresh class instance per [Fact]).
        _instance = new Instance { Name = $"test-{Guid.NewGuid():N}" };
        _context.Instances.Add(_instance);
        await _context.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _context.DisposeAsync();

    private Message NewMessage(
        MessageStatus status = MessageStatus.Pending,
        string? externalId = null,
        DateTime? createdAt = null) => new()
    {
        InstanceId = _instance.Id,
        RemoteJid = "923001234567@s.whatsapp.net",
        MessageType = MessageType.Text,
        Direction = MessageDirection.Outbound,
        Status = status,
        Body = "Your Bimbo order has been confirmed.",
        ExternalMessageId = externalId,
        CreatedAt = createdAt ?? DateTime.UtcNow
    };

    [Fact]
    public async Task Recovery_requeues_unattempted_outbound_and_fails_attempted_outbound()
    {
        var now = DateTime.UtcNow;
        var older = now.AddMinutes(-6);
        var queued = NewMessage(createdAt: older);
        var failed = NewMessage(createdAt: older);
        failed.AttemptCount = 1;
        var inbound = NewMessage(createdAt: older);
        inbound.Direction = MessageDirection.Inbound;
        var fresh = NewMessage(createdAt: now);
        _context.Messages.AddRange(queued, failed, inbound, fresh);
        await _context.SaveChangesAsync();

        await _repository.RecoverPendingAsync(now, TimeSpan.FromMinutes(5), default);
        _context.ChangeTracker.Clear();
        var after = await _context.Messages.Where(m => m.InstanceId == _instance.Id).ToDictionaryAsync(m => m.Id);
        Assert.Equal(MessageStatus.Queued, after[queued.Id].Status);
        Assert.NotNull(after[queued.Id].NextAttemptAt);
        Assert.Equal(MessageStatus.Failed, after[failed.Id].Status);
        Assert.Contains("interrupted", after[failed.Id].ErrorMessage);
        Assert.Null(after[failed.Id].NextAttemptAt);
        Assert.Equal(MessageStatus.Pending, after[inbound.Id].Status);
        Assert.Equal(MessageStatus.Pending, after[fresh.Id].Status);
    }

    [Fact]
    public async Task Create_then_retrieve_message()
    {
        var message = NewMessage();
        await _repository.AddAsync(Guid.Empty, message, default);

        var retrieved = await _repository.GetByIdAsync(Guid.Empty, message.Id, default);

        retrieved.Should().NotBeNull();
        retrieved!.Body.Should().Be(message.Body);
    }

    [Fact]
    public async Task GetByInstanceAsync_filters_by_instance_and_orders_most_recent_first()
    {
        var older = NewMessage(createdAt: DateTime.UtcNow.AddMinutes(-10));
        var newer = NewMessage(createdAt: DateTime.UtcNow);
        await _repository.AddAsync(Guid.Empty, older, default);
        await _repository.AddAsync(Guid.Empty, newer, default);

        var otherInstance = new Instance { Name = $"other-{Guid.NewGuid():N}" };
        _context.Instances.Add(otherInstance);
        await _context.SaveChangesAsync();
        await _repository.AddAsync(Guid.Empty, new Message
        {
            InstanceId = otherInstance.Id,
            RemoteJid = "923009999999@s.whatsapp.net",
            MessageType = MessageType.Text,
            Direction = MessageDirection.Outbound
        }, default);

        var page = await _repository.GetByInstanceAsync(Guid.Empty, _instance.Id, 0, 10, default);

        page.Select(m => m.Id).Should().Equal(newer.Id, older.Id); // newest first
        page.Should().OnlyContain(m => m.InstanceId == _instance.Id);
    }

    [Fact]
    public async Task GetByStatusAsync_filters_by_status_only()
    {
        var pending = NewMessage(MessageStatus.Pending);
        var sent = NewMessage(MessageStatus.Sent);
        await _repository.AddAsync(Guid.Empty, pending, default);
        await _repository.AddAsync(Guid.Empty, sent, default);

        var pendingOnly = await _repository.GetByStatusAsync(Guid.Empty, MessageStatus.Pending, 100, default);

        pendingOnly.Should().Contain(m => m.Id == pending.Id);
        pendingOnly.Should().NotContain(m => m.Id == sent.Id);
    }

    [Fact]
    public async Task GetByStatusAsync_orders_oldest_first_fifo()
    {
        var first = NewMessage(MessageStatus.Queued, createdAt: DateTime.UtcNow.AddMinutes(-5));
        var second = NewMessage(MessageStatus.Queued, createdAt: DateTime.UtcNow);
        await _repository.AddAsync(Guid.Empty, second, default); // inserted out of order on purpose
        await _repository.AddAsync(Guid.Empty, first, default);

        var queued = await _repository.GetByStatusAsync(Guid.Empty, MessageStatus.Queued, 100, default);

        // Filtered to just the two messages this test created before
        // asserting exact order — this file's tests all run against one
        // shared, uncleaned database (see DisposeAsync), and
        // GetByStatusAsync deliberately has no instance scoping (it's a
        // system-wide worker query, by design), so Queued rows from other
        // tests in this class (e.g. the Phase 8 ClaimDueForRetryAsync
        // tests below) are legitimately present here too. The ordering
        // guarantee itself is still fully verified for this test's own
        // messages.
        queued.Where(m => m.Id == first.Id || m.Id == second.Id)
            .Select(m => m.Id).Should().Equal(first.Id, second.Id); // oldest first
    }

    [Fact]
    public async Task GetByExternalMessageIdAsync_finds_the_matching_message()
    {
        var externalId = $"wamid.{Guid.NewGuid():N}";
        var message = NewMessage(externalId: externalId);
        await _repository.AddAsync(Guid.Empty, message, default);

        var retrieved = await _repository.GetByExternalMessageIdAsync(Guid.Empty, _instance.Id, externalId, default);

        retrieved.Should().NotBeNull();
        retrieved!.Id.Should().Be(message.Id);
    }

    [Fact]
    public async Task Update_persists_status_transition()
    {
        var message = NewMessage(MessageStatus.Pending);
        await _repository.AddAsync(Guid.Empty, message, default);

        message.Status = MessageStatus.Sent;
        message.SentAt = DateTime.UtcNow;
        await _repository.UpdateAsync(Guid.Empty, message, default);

        var retrieved = await _repository.GetByIdAsync(Guid.Empty, message.Id, default);
        retrieved!.Status.Should().Be(MessageStatus.Sent);
        retrieved.SentAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Already_cancelled_token_stops_the_query()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = async () => await _repository.GetByIdAsync(Guid.Empty, Guid.NewGuid(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // --- Phase 8, Step 2: idempotency (database-level uniqueness) ---

    [Fact]
    public async Task GetByClientMessageIdAsync_finds_the_matching_message_for_this_instance()
    {
        var key = $"order-{Guid.NewGuid():N}";
        var message = NewMessage();
        message.ClientMessageId = key;
        await _repository.AddAsync(Guid.Empty, message, default);

        var retrieved = await _repository.GetByClientMessageIdAsync(Guid.Empty, _instance.Id, key, default);

        retrieved.Should().NotBeNull();
        retrieved!.Id.Should().Be(message.Id);
    }

    [Fact]
    public async Task GetByClientMessageIdAsync_does_not_match_the_same_key_on_a_different_instance()
    {
        var key = $"order-{Guid.NewGuid():N}";
        var message = NewMessage();
        message.ClientMessageId = key;
        await _repository.AddAsync(Guid.Empty, message, default);

        var otherInstance = new Instance { Name = $"other-{Guid.NewGuid():N}" };
        _context.Instances.Add(otherInstance);
        await _context.SaveChangesAsync();

        var retrieved = await _repository.GetByClientMessageIdAsync(Guid.Empty, otherInstance.Id, key, default);

        // Scoped per-instance (MessageConfiguration) — two different
        // instances legitimately may reuse overlapping client-generated keys.
        retrieved.Should().BeNull();
    }

    [Fact]
    public async Task TryAddAsync_a_second_insert_with_the_same_ClientMessageId_returns_false_not_an_exception()
    {
        // A key unique to this test (not a shared literal like "order-42")
        // — this file's tests all run against one shared, uncleaned
        // database (see DisposeAsync — it only disposes the DbContext, it
        // never truncates rows), so a literal reused across multiple test
        // methods would make this count assertion see every other test's
        // rows too, not just this test's own two inserts.
        var key = $"order-{Guid.NewGuid():N}";
        var first = NewMessage();
        first.ClientMessageId = key;
        (await _repository.TryAddAsync(Guid.Empty, first, default)).Should().BeTrue();

        var second = NewMessage();
        second.ClientMessageId = key;
        var insertedSecond = await _repository.TryAddAsync(Guid.Empty, second, default);

        insertedSecond.Should().BeFalse(
            "the database's unique constraint (not just application logic) must reject the duplicate key");
        var countInDb = await _context.Messages.CountAsync(m => m.ClientMessageId == key);
        countInDb.Should().Be(1, "exactly one row must exist for this idempotency key, however many inserts were attempted");
    }

    [Fact]
    public async Task TryAddAsync_the_same_ClientMessageId_on_two_different_instances_both_succeed()
    {
        var key = $"order-{Guid.NewGuid():N}";
        var otherInstance = new Instance { Name = $"other-{Guid.NewGuid():N}" };
        _context.Instances.Add(otherInstance);
        await _context.SaveChangesAsync();

        var first = NewMessage();
        first.ClientMessageId = key;
        var second = NewMessage();
        second.InstanceId = otherInstance.Id;
        second.ClientMessageId = key;

        (await _repository.TryAddAsync(Guid.Empty, first, default)).Should().BeTrue();
        (await _repository.TryAddAsync(Guid.Empty, second, default)).Should().BeTrue(
            "uniqueness is scoped per instance, not global");
    }

    [Fact]
    public async Task TryAddAsync_a_null_ClientMessageId_never_collides_with_another_null()
    {
        var first = NewMessage(); // ClientMessageId left null
        var second = NewMessage();

        (await _repository.TryAddAsync(Guid.Empty, first, default)).Should().BeTrue();
        (await _repository.TryAddAsync(Guid.Empty, second, default)).Should().BeTrue(
            "the unique index is filtered to ClientMessageId IS NOT NULL — most messages have no idempotency key at all (Step 18 backward compatibility)");
    }

    [Fact]
    public async Task TryAddAsync_two_genuinely_concurrent_requests_with_the_same_key_only_one_wins()
    {
        // Two separate DbContext/repository instances — mimicking two
        // separate concurrent HTTP requests, each with their own scoped
        // DbContext, not two calls sharing one (which EF's change tracker
        // doesn't support concurrently at all, and wouldn't prove
        // anything about a real race). This is the "concurrent duplicate
        // requests must also be safe" requirement (Step 2/13) exercised
        // against the real database, not simulated in-process.
        var key = $"order-race-{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseNpgsql(_fixture.Container.GetConnectionString())
            .Options;
        await using var contextA = new GatewayDbContext(options);
        await using var contextB = new GatewayDbContext(options);
        var repoA = new MessageRepository(contextA);
        var repoB = new MessageRepository(contextB);

        var messageA = NewMessage();
        messageA.ClientMessageId = key;
        var messageB = NewMessage();
        messageB.ClientMessageId = key;

        var resultsTask = Task.WhenAll(
            repoA.TryAddAsync(Guid.Empty, messageA, default),
            repoB.TryAddAsync(Guid.Empty, messageB, default));
        var results = await resultsTask;

        results.Count(r => r).Should().Be(1, "exactly one of the two genuinely concurrent inserts must win");
        var countInDb = await _context.Messages.CountAsync(m => m.ClientMessageId == key);
        countInDb.Should().Be(1);
    }

    // --- Phase 8, Step 3/4/6: safe concurrent claiming for retry ---

    [Fact]
    public async Task ClaimDueForRetryAsync_returns_only_Queued_messages_that_are_due()
    {
        var due = NewMessage(MessageStatus.Queued);
        due.NextAttemptAt = DateTime.UtcNow.AddMinutes(-1);
        var notYetDue = NewMessage(MessageStatus.Queued);
        notYetDue.NextAttemptAt = DateTime.UtcNow.AddHours(1);
        var sent = NewMessage(MessageStatus.Sent); // never queued for retry at all
        await _repository.AddAsync(Guid.Empty, due, default);
        await _repository.AddAsync(Guid.Empty, notYetDue, default);
        await _repository.AddAsync(Guid.Empty, sent, default);

        var claimed = await _repository.ClaimDueForRetryAsync(
            DateTime.UtcNow, take: 10, workerId: "worker-1", staleAfter: TimeSpan.FromMinutes(1), ct: default);

        // Contain/NotContain rather than an exhaustive equivalence check —
        // this file's tests share one uncleaned database (see
        // DisposeAsync), so other due-and-unclaimed Queued rows from
        // earlier tests could legitimately also come back in `claimed`;
        // what this test actually needs to prove is that `due` is
        // included and `notYetDue`/`sent` are not.
        claimed.Select(m => m.Id).Should().Contain(due.Id);
        claimed.Select(m => m.Id).Should().NotContain(notYetDue.Id);
        claimed.Select(m => m.Id).Should().NotContain(sent.Id);
    }

    [Fact]
    public async Task ClaimDueForRetryAsync_marks_claimed_rows_with_the_worker_id_and_a_lock_timestamp()
    {
        var due = NewMessage(MessageStatus.Queued);
        due.NextAttemptAt = DateTime.UtcNow.AddMinutes(-1);
        await _repository.AddAsync(Guid.Empty, due, default);

        var claimed = await _repository.ClaimDueForRetryAsync(
            DateTime.UtcNow, take: 10, workerId: "worker-1", staleAfter: TimeSpan.FromMinutes(1), ct: default);

        // Asserted against the claim's own return value (populated by
        // ClaimDueForRetryAsync's raw ADO.NET read of the row it just
        // updated), not by re-querying `due.Id` through this same
        // GatewayDbContext afterward — that query would hit EF's identity
        // map and return the *already-tracked* `due` instance as-is
        // (still LockedBy=null in memory) rather than re-reading the row,
        // since the claim's UPDATE happened via a raw SQL connection this
        // DbContext's change tracker has no way to know about.
        var reclaimed = claimed.Should().ContainSingle().Subject;
        reclaimed.Id.Should().Be(due.Id);
        reclaimed.LockedBy.Should().Be("worker-1");
        reclaimed.LockedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task ClaimDueForRetryAsync_two_concurrent_workers_never_claim_the_same_message()
    {
        var due = NewMessage(MessageStatus.Queued);
        due.NextAttemptAt = DateTime.UtcNow.AddMinutes(-1);
        await _repository.AddAsync(Guid.Empty, due, default);

        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseNpgsql(_fixture.Container.GetConnectionString())
            .Options;
        await using var contextA = new GatewayDbContext(options);
        await using var contextB = new GatewayDbContext(options);
        var repoA = new MessageRepository(contextA);
        var repoB = new MessageRepository(contextB);

        var claimedByEach = await Task.WhenAll(
            repoA.ClaimDueForRetryAsync(DateTime.UtcNow, 10, "worker-a", TimeSpan.FromMinutes(1), default),
            repoB.ClaimDueForRetryAsync(DateTime.UtcNow, 10, "worker-b", TimeSpan.FromMinutes(1), default));

        // Checked against this specific message, not an exact total count —
        // this file's tests share one uncleaned database (see
        // DisposeAsync), so other due-and-unclaimed Queued rows from
        // earlier tests could legitimately also get swept up by `take: 10`
        // here; what actually matters for "never claim the same message"
        // is that `due` itself was claimed by exactly one worker, not
        // both.
        var claimedDueByA = claimedByEach[0].Any(m => m.Id == due.Id);
        var claimedDueByB = claimedByEach[1].Any(m => m.Id == due.Id);
        (claimedDueByA ^ claimedDueByB).Should().BeTrue(
            "FOR UPDATE SKIP LOCKED must let exactly one worker claim this row, never both and never neither");
    }

    [Fact]
    public async Task ClaimDueForRetryAsync_a_stale_lease_becomes_claimable_again()
    {
        // Simulates a worker that claimed this message and then crashed
        // before recording an outcome (Step 6/7's recovery path) — no
        // separate "unstick" operation exists; the lease simply expires.
        var stuck = NewMessage(MessageStatus.Queued);
        stuck.NextAttemptAt = DateTime.UtcNow.AddMinutes(-10);
        stuck.LockedAt = DateTime.UtcNow.AddMinutes(-5);
        stuck.LockedBy = "dead-worker";
        await _repository.AddAsync(Guid.Empty, stuck, default);

        var claimed = await _repository.ClaimDueForRetryAsync(
            DateTime.UtcNow, take: 10, workerId: "worker-recovery",
            staleAfter: TimeSpan.FromMinutes(1), ct: default);

        claimed.Select(m => m.Id).Should().Contain(stuck.Id);
    }

    [Fact]
    public async Task ClaimDueForRetryAsync_a_fresh_lease_is_not_reclaimed()
    {
        var recentlyClaimed = NewMessage(MessageStatus.Queued);
        recentlyClaimed.NextAttemptAt = DateTime.UtcNow.AddMinutes(-10);
        recentlyClaimed.LockedAt = DateTime.UtcNow;
        recentlyClaimed.LockedBy = "worker-still-working";
        await _repository.AddAsync(Guid.Empty, recentlyClaimed, default);

        var claimed = await _repository.ClaimDueForRetryAsync(
            DateTime.UtcNow, take: 10, workerId: "worker-2",
            staleAfter: TimeSpan.FromMinutes(1), ct: default);

        claimed.Select(m => m.Id).Should().NotContain(recentlyClaimed.Id);
    }
    [Fact]
    public async Task Failed_engine_event_processing_rolls_back_its_message()
    {
        var message = NewMessage(MessageStatus.Delivered);
        message.Direction = MessageDirection.Inbound;
        var transaction = new EngineEventTransaction(_context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.ExecuteAsync(async () =>
        {
            await _repository.AddAsync(Guid.Empty, message, default);
            throw new InvalidOperationException("Webhook enqueue failed.");
        }, default));

        _context.ChangeTracker.Clear();
        Assert.Null(await _repository.GetByIdAsync(Guid.Empty, message.Id, default));
    }

}
