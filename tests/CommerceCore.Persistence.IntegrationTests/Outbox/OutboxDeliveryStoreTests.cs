using System.Diagnostics;
using System.Text.Json;
using CommerceCore.Domain.Common.Events;
using CommerceCore.Persistence.IntegrationTests.Infrastructure;
using CommerceCore.Persistence.Outbox;
using CommerceCore.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CommerceCore.Persistence.IntegrationTests.Outbox;

[Collection(nameof(PostgreSqlCollection))]
public sealed class OutboxDeliveryStoreTests(PostgreSqlFixture fixture)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // Bounds a claim that neither ends nor waits for the row lock. A claim that
    // skips the locked row ends within milliseconds.
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Lease_ProtectsConcurrentClaimsAndRejectsPreviousOwner()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        TenantId tenantId = await fixture.CreateTenantAsync(cancellationToken);
        TenantId otherTenantId =
            await fixture.CreateTenantAsync(cancellationToken);

        var tenantContext = fixture.Services.GetRequiredService<TestTenantContext>();
        tenantContext.SetTenant(tenantId);

        try
        {
            await using var scope = fixture.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CommerceCoreDbContext>();

            Guid messageId = Guid.NewGuid();

            db.OutboxMessages.Add(OutboxMessage.Create(
                new TestEvent(messageId, DateTimeOffset.UtcNow),
                tenantId,
                JsonOptions));

            await db.SaveChangesAsync(cancellationToken);

            LeasedOutboxMessage?[] claims = await Task.WhenAll(
                ClaimAsync(cancellationToken),
                ClaimAsync(cancellationToken));

            LeasedOutboxMessage first = Assert.Single(
                claims.OfType<LeasedOutboxMessage>());

            Assert.Equal(messageId, first.Id);
            Assert.Equal(1, first.AttemptCount);

            tenantContext.SetTenant(otherTenantId);

            Assert.Null(await ClaimAsync(cancellationToken));

            Assert.False(await CompleteAsync(
                messageId,
                first.LeaseId,
                cancellationToken));

            Assert.False(await FailAsync(
                messageId,
                first.LeaseId,
                cancellationToken));

            tenantContext.SetTenant(tenantId);

            Assert.Null(await ClaimAsync(cancellationToken));

            Assert.False(await CompleteAsync(
                messageId,
                Guid.NewGuid(),
                cancellationToken));

            // Vaxt gözləmədən lease-in bitməsini simulyasiya edir.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE outbox.messages
                SET lease_expires_on_utc = clock_timestamp() - interval '1 second'
                WHERE id = {messageId}
                """,
                cancellationToken);

            Assert.False(await CompleteAsync(
                messageId,
                first.LeaseId,
                cancellationToken));

            LeasedOutboxMessage? second = await ClaimAsync(cancellationToken);
            Assert.NotNull(second);
            Assert.Equal(messageId, second.Id);
            Assert.NotEqual(first.LeaseId, second.LeaseId);
            Assert.Equal(2, second.AttemptCount);

            Assert.False(await CompleteAsync(
                messageId,
                first.LeaseId,
                cancellationToken));

            Assert.True(await CompleteAsync(
                messageId,
                second.LeaseId,
                cancellationToken));

            Assert.Null(await ClaimAsync(cancellationToken));

            var persisted = await db.OutboxMessages
                .AsNoTracking()
                .SingleAsync(
                    message => message.Id == messageId,
                    cancellationToken);

            Assert.NotNull(persisted.ProcessedOnUtc);
            Assert.Null(persisted.LeaseId);
            Assert.Null(persisted.LeaseExpiresOnUtc);
            Assert.Null(persisted.NextAttemptOnUtc);
            Assert.Equal(2, persisted.AttemptCount);
        }
        finally
        {
            tenantContext.Clear();
        }
    }

    // Another transaction holds the only due row, as a worker that is claiming it
    // would. The lock is taken before the claim starts, so the outcome does not
    // depend on how the two sessions interleave.
    [Fact]
    public async Task Claim_WhenRowLockedByOtherTransaction_ReturnsNullWithoutBlocking()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        TenantId tenantId = await fixture.CreateTenantAsync(cancellationToken);

        var tenantContext = fixture.Services.GetRequiredService<TestTenantContext>();
        tenantContext.SetTenant(tenantId);

        try
        {
            Guid messageId = await AddMessageAsync(tenantId, cancellationToken);

            LeasedOutboxMessage? whileLocked = await ClaimWhileRowIsLockedAsync(
                tenantId,
                messageId,
                cancellationToken);

            Assert.Null(whileLocked);

            // Once the lock is gone the same row is claimed, so only the lock kept
            // the first claim away from it.
            LeasedOutboxMessage? afterRelease = await ClaimAsync(cancellationToken);

            Assert.NotNull(afterRelease);
            Assert.Equal(messageId, afterRelease.Id);
            Assert.Equal(1, afterRelease.AttemptCount);
        }
        finally
        {
            tenantContext.Clear();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry_StopsAfterMaximumAttempts(
        bool crashOnLastAttempt)
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        TenantId tenantId =
            await fixture.CreateTenantAsync(cancellationToken);

        var tenantContext =
            fixture.Services.GetRequiredService<TestTenantContext>();

        tenantContext.SetTenant(tenantId);

        try
        {
            await using var scope = fixture.Services.CreateAsyncScope();
            var db = scope.ServiceProvider
                .GetRequiredService<CommerceCoreDbContext>();

            Guid messageId = Guid.NewGuid();

            db.OutboxMessages.Add(OutboxMessage.Create(
                new TestEvent(messageId, DateTimeOffset.UtcNow),
                tenantId,
                JsonOptions));

            await db.SaveChangesAsync(cancellationToken);

            for (int attempt = 1; attempt <= OutboxDeliveryStore.MaximumAttempts; attempt++)
            {
                var claimed = await ClaimAsync(cancellationToken);

                Assert.NotNull(claimed);
                Assert.Equal(messageId, claimed.Id);
                Assert.Equal(attempt, claimed.AttemptCount);

                if (crashOnLastAttempt && attempt == OutboxDeliveryStore.MaximumAttempts)
                {
                    // Aktiv son lease vaxtından əvvəl dead edilməməlidir.
                    Assert.Null(await ClaimAsync(cancellationToken));

                    var active = await db.OutboxMessages
                        .AsNoTracking()
                        .SingleAsync(m => m.Id == messageId, cancellationToken);

                    Assert.Null(active.DeadLetteredOnUtc);

                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"""
                        UPDATE outbox.messages
                        SET lease_expires_on_utc =
                            clock_timestamp() - interval '1 second'
                        WHERE id = {messageId}
                        """,
                        cancellationToken);

                    Assert.False(await FailAsync(
                        messageId,
                        claimed.LeaseId,
                        cancellationToken));

                    break;
                }

                Assert.True(await FailAsync(
                    messageId,
                    claimed.LeaseId,
                    cancellationToken));

                // İstifadə olunmuş lease artıq keçərli deyil.
                Assert.False(await FailAsync(
                    messageId,
                    claimed.LeaseId,
                    cancellationToken));

                var failed = await db.OutboxMessages
                    .AsNoTracking()
                    .SingleAsync(m => m.Id == messageId, cancellationToken);

                Assert.Null(failed.LeaseId);
                Assert.Null(failed.LeaseExpiresOnUtc);

                if (attempt < OutboxDeliveryStore.MaximumAttempts)
                {
                    Assert.NotNull(failed.NextAttemptOnUtc);
                    Assert.Null(failed.DeadLetteredOnUtc);

                    // Retry vaxtına hələ çatılmayıb.
                    Assert.Null(await ClaimAsync(cancellationToken));

                    // Testdə real vaxt gözləmirik.
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"""
                        UPDATE outbox.messages
                        SET next_attempt_on_utc =
                            clock_timestamp() - interval '1 second'
                        WHERE id = {messageId}
                        """,
                        cancellationToken);
                }
                else
                {
                    // Son xəta sətri özü dead-letter edir və öz kodunu saxlayır.
                    Assert.Null(failed.NextAttemptOnUtc);
                    Assert.NotNull(failed.DeadLetteredOnUtc);
                    Assert.Equal("broker_unavailable", failed.LastError);
                }
            }

            Assert.Null(await ClaimAsync(cancellationToken));

            var terminal = await db.OutboxMessages
                .AsNoTracking()
                .SingleAsync(m => m.Id == messageId, cancellationToken);

            Assert.Equal(OutboxDeliveryStore.MaximumAttempts, terminal.AttemptCount);
            Assert.NotNull(terminal.DeadLetteredOnUtc);
            Assert.Null(terminal.ProcessedOnUtc);
            Assert.Null(terminal.NextAttemptOnUtc);
            Assert.Null(terminal.LeaseId);
            Assert.Null(terminal.LeaseExpiresOnUtc);

            // Son cəhd çökəndə sətri sweep dead-letter edir və öz kodunu yazır.
            Assert.Equal(
                crashOnLastAttempt ? "delivery_attempts_exhausted" : "broker_unavailable",
                terminal.LastError);
        }
        finally
        {
            tenantContext.Clear();
        }
    }

    public static TheoryData<int> AttemptsWithRetryLeft()
    {
        var attempts = new TheoryData<int>();

        for (int attempt = 1; attempt < OutboxDeliveryStore.MaximumAttempts; attempt++)
        {
            attempts.Add(attempt);
        }

        return attempts;
    }

    // FailAsync stores its statement time plus the backoff delay. The database clock
    // is read right before and right after the call, so the check needs no tolerance.
    [Theory]
    [MemberData(nameof(AttemptsWithRetryLeft))]
    public async Task Fail_WithAttemptsLeft_SchedulesNextAttemptAfterBackoffDelay(
        int attempt)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        TenantId tenantId = await fixture.CreateTenantAsync(cancellationToken);

        var tenantContext = fixture.Services.GetRequiredService<TestTenantContext>();
        tenantContext.SetTenant(tenantId);

        try
        {
            await using var scope = fixture.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CommerceCoreDbContext>();

            Guid messageId = await AddMessageAsync(tenantId, cancellationToken);

            // Records the earlier attempts instead of failing the row that many times.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE outbox.messages
                SET attempt_count = {attempt - 1}
                WHERE id = {messageId}
                """,
                cancellationToken);

            LeasedOutboxMessage? claimed = await ClaimAsync(cancellationToken);

            Assert.NotNull(claimed);
            Assert.Equal(attempt, claimed.AttemptCount);

            DateTimeOffset beforeFail = await ReadDatabaseClockAsync(db, cancellationToken);

            Assert.True(await FailAsync(
                messageId,
                claimed.LeaseId,
                cancellationToken));

            DateTimeOffset afterFail = await ReadDatabaseClockAsync(db, cancellationToken);

            var failed = await db.OutboxMessages
                .AsNoTracking()
                .SingleAsync(m => m.Id == messageId, cancellationToken);

            Assert.Null(failed.DeadLetteredOnUtc);
            Assert.NotNull(failed.NextAttemptOnUtc);

            TimeSpan delay = ExpectedRetryDelay(attempt);

            // The statement time of FailAsync lies between the two clock readings.
            Assert.InRange(
                failed.NextAttemptOnUtc.Value,
                beforeFail + delay,
                afterFail + delay);
        }
        finally
        {
            tenantContext.Clear();
        }
    }

    private async Task<LeasedOutboxMessage?> ClaimAsync(
        CancellationToken cancellationToken)
    {
        await using var scope = fixture.Services.CreateAsyncScope();

        var store = new OutboxDeliveryStore(
            scope.ServiceProvider.GetRequiredService<CommerceCoreDbContext>(),
            scope.ServiceProvider.GetRequiredService<ITenantContext>());

        return await store.ClaimAsync(
            TimeSpan.FromMinutes(5),
            cancellationToken);
    }

    private async Task<bool> CompleteAsync(
        Guid messageId,
        Guid leaseId,
        CancellationToken cancellationToken)
    {
        await using var scope = fixture.Services.CreateAsyncScope();

        var store = new OutboxDeliveryStore(
            scope.ServiceProvider.GetRequiredService<CommerceCoreDbContext>(),
            scope.ServiceProvider.GetRequiredService<ITenantContext>());

        return await store.CompleteAsync(
            messageId,
            leaseId,
            cancellationToken);
    }

    private async Task<bool> FailAsync(
        Guid messageId,
        Guid leaseId,
        CancellationToken cancellationToken)
    {
        await using var scope = fixture.Services.CreateAsyncScope();

        var store = new OutboxDeliveryStore(
            scope.ServiceProvider.GetRequiredService<CommerceCoreDbContext>(),
            scope.ServiceProvider.GetRequiredService<ITenantContext>());

        return await store.FailAsync(
            messageId,
            leaseId,
            "broker_unavailable",
            cancellationToken);
    }

    private async Task<Guid> AddMessageAsync(
        TenantId tenantId,
        CancellationToken cancellationToken)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CommerceCoreDbContext>();

        Guid messageId = Guid.NewGuid();

        db.OutboxMessages.Add(OutboxMessage.Create(
            new TestEvent(messageId, DateTimeOffset.UtcNow),
            tenantId,
            JsonOptions));

        await db.SaveChangesAsync(cancellationToken);

        return messageId;
    }

    // Locks the row in a transaction of its own, claims while the lock is held, and
    // releases the lock before it returns what the claim returned.
    private async Task<LeasedOutboxMessage?> ClaimWhileRowIsLockedAsync(
        TenantId tenantId,
        Guid messageId,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection session = new(fixture.ApplicationConnectionString);
        await session.OpenAsync(cancellationToken);

        await using NpgsqlTransaction transaction =
            await session.BeginTransactionAsync(cancellationToken);

        await using NpgsqlCommand setTenant = new(
            "SELECT set_config('app.tenant_id', @tenant_id, true)",
            session,
            transaction);

        setTenant.Parameters.AddWithValue("tenant_id", tenantId.Value.ToString());

        await setTenant.ExecuteNonQueryAsync(cancellationToken);

        await using NpgsqlCommand lockRow = new(
            """
            SELECT id
            FROM outbox.messages
            WHERE id = @message_id
            FOR UPDATE
            """,
            session,
            transaction);

        lockRow.Parameters.AddWithValue("message_id", messageId);

        // Row-level security hides the row from a session without the tenant, and a
        // hidden row is not locked.
        object? lockedId = await lockRow.ExecuteScalarAsync(cancellationToken);

        Assert.Equal(messageId, Assert.IsType<Guid>(lockedId));

        Task<LeasedOutboxMessage?> claim = ClaimAsync(cancellationToken);

        try
        {
            await AssertEndsWithoutWaitingAsync(session, claim, cancellationToken);
        }
        finally
        {
            // Releases a claim that waited and lets it end before the test does. The
            // locking transaction changed nothing, so rollback equals commit.
            await transaction.RollbackAsync(cancellationToken);
            await Record.ExceptionAsync(() => claim);
        }

        return await claim;
    }

    // Polls until the claim ends and fails as soon as a session waits for a lock that
    // the locking session holds. SKIP LOCKED passes over a locked row and never
    // waits for it.
    private static async Task AssertEndsWithoutWaitingAsync(
        NpgsqlConnection lockingSession,
        Task claim,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand findWaiting = new(
            """
            SELECT count(*)
            FROM pg_locks
            WHERE NOT granted
              AND @locking_session_id = ANY(pg_blocking_pids(pid))
            """,
            lockingSession);

        findWaiting.Parameters.AddWithValue(
            "locking_session_id",
            lockingSession.ProcessID);

        long startedAt = Stopwatch.GetTimestamp();

        while (!claim.IsCompleted)
        {
            long waiting = (long)(await findWaiting.ExecuteScalarAsync(cancellationToken))!;

            if (waiting > 0)
            {
                Assert.Fail(
                    "The claim waits for the row lock instead of skipping the row.");
            }

            Assert.True(
                Stopwatch.GetElapsedTime(startedAt) < WaitLimit,
                "The claim neither ended nor waited for the row lock.");

            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
        }
    }

    // Reads the clock of the database server, which also supplies the statement
    // time that FailAsync adds the delay to.
    private static Task<DateTimeOffset> ReadDatabaseClockAsync(
        CommerceCoreDbContext db,
        CancellationToken cancellationToken) =>
        db.Database
            .SqlQueryRaw<DateTimeOffset>(
                """
                SELECT clock_timestamp() AS "Value"
                """)
            .SingleAsync(cancellationToken);

    // The schedule that FailAsync promises: the initial delay doubles with every
    // failed attempt and stops growing at the maximum.
    private static TimeSpan ExpectedRetryDelay(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(
            OutboxDeliveryStore.MaximumRetryDelaySeconds,
            OutboxDeliveryStore.InitialRetryDelaySeconds * Math.Pow(2, attempt - 1)));

    private sealed record TestEvent(
        Guid EventId,
        DateTimeOffset OccurredOnUtc) : IDomainEvent;
}
