using System.Collections.Concurrent;
using System.Text.Json;
using CommerceCore.Domain.Catalog.Products.Events;
using CommerceCore.Domain.Catalog.Products.ValueObjects;
using CommerceCore.Outbox.Worker.Configuration;
using CommerceCore.Outbox.Worker.Dispatching;
using CommerceCore.Outbox.Worker.Messaging;
using CommerceCore.Persistence;
using CommerceCore.Persistence.Outbox;
using CommerceCore.Platform.Contracts;
using CommerceCore.Platform.ControlPlane.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace CommerceCore.Outbox.Worker.IntegrationTests;

// Runs the real worker loop and delivery store against PostgreSQL, with a
// recording publisher in place of RabbitMQ.
public sealed class OutboxWorkerSessionTests
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    // The worker reads tenants in ID order, so the first tenant is served first.
    private static readonly TenantId FirstTenant =
        TenantId.From(Guid.Parse("00000000-0000-0000-0000-000000000001"));

    private static readonly TenantId SecondTenant =
        TenantId.From(Guid.Parse("00000000-0000-0000-0000-000000000002"));

    [Fact]
    public async Task CompletionFailure_RedeliversMessage_AndResumesAfterTenant()
    {
        CancellationToken token = TestContext.Current.CancellationToken;

        await using OutboxWorkerDatabase database =
            await OutboxWorkerDatabase.StartAsync(token);

        await using CommerceCoreDbContext adminDb = database.CreateAdminContext();

        Guid[] first = await SeedAsync(adminDb, FirstTenant, 2, token);
        Guid[] second = await SeedAsync(adminDb, SecondTenant, 1, token);

        var publishers = new RecordingPublisherFactory();
        var completionFailure = new FailOnce();

        using IHost host = BuildHost(
            database,
            publishers,
            services =>
            {
                services.AddScoped<OutboxDeliveryStore>();
                services.AddScoped<IOutboxDeliveryStore>(provider =>
                    new CompletionFailingStore(
                        provider.GetRequiredService<OutboxDeliveryStore>(),
                        completionFailure));
            });

        OutboxWorker worker = GetWorker(host);
        await worker.StartAsync(token);

        try
        {
            await WaitForProcessedAsync(adminDb, first[1], token);

            // The crashed session published the message but could not
            // complete it, so it stays leased and no failure is recorded.
            OutboxMessage leased = await FindAsync(adminDb, first[0], token);

            Assert.Null(leased.ProcessedOnUtc);
            Assert.NotNull(leased.LeaseId);
            Assert.Null(leased.LastError);
            Assert.Equal(1, leased.AttemptCount);

            await ExpireLeaseAsync(adminDb, first[0], token);
            await WaitForProcessedAsync(adminDb, first[0], token);
        }
        finally
        {
            await StopAsync(worker);
        }

        AssertStoppedCleanly(worker);

        // The second session starts after the tenant that crashed, and the
        // redelivery carries the same message ID.
        Delivery[] expected =
        [
            new(1, first[0]),
            new(2, second[0]),
            new(2, first[1]),
            new(2, first[0])
        ];

        Assert.Equal(expected, publishers.Deliveries);
        Assert.Equal(2, publishers.Created);
        Assert.Equal(2, publishers.Disposed);

        OutboxMessage redelivered = await FindAsync(adminDb, first[0], token);

        Assert.Equal(2, redelivered.AttemptCount);
        Assert.Null(redelivered.LastError);
    }

    [Fact]
    public async Task FullTenantBatch_ServesNextTenant_BeforeTheRest()
    {
        CancellationToken token = TestContext.Current.CancellationToken;

        await using OutboxWorkerDatabase database =
            await OutboxWorkerDatabase.StartAsync(token);

        await using CommerceCoreDbContext adminDb = database.CreateAdminContext();

        Guid[] first = await SeedAsync(
            adminDb,
            FirstTenant,
            OutboxWorker.MessagesPerTenant + 1,
            token);

        Guid[] second = await SeedAsync(adminDb, SecondTenant, 1, token);

        var publishers = new RecordingPublisherFactory();

        using IHost host = BuildHost(database, publishers);

        OutboxWorker worker = GetWorker(host);
        await worker.StartAsync(token);

        try
        {
            await WaitForProcessedAsync(adminDb, first[^1], token);
        }
        finally
        {
            await StopAsync(worker);
        }

        AssertStoppedCleanly(worker);

        // One full batch of the first tenant, then the second tenant, then
        // the rest of the first.
        Delivery[] expected =
        [
            .. first[..OutboxWorker.MessagesPerTenant].Select(id => new Delivery(1, id)),
            new(1, second[0]),
            new(1, first[^1])
        ];

        Assert.Equal(expected, publishers.Deliveries);
    }

    private static IHost BuildHost(
        OutboxWorkerDatabase database,
        RecordingPublisherFactory publishers,
        Action<IServiceCollection>? configure = null)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings
            {
                DisableDefaults = true
            });

        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:CommerceCoreDatabase"] =
                    database.RuntimeConnectionString,
                // No broker is reached; these values only pass validation.
                ["RabbitMq:HostName"] = "localhost",
                ["RabbitMq:UserName"] = "unused",
                ["RabbitMq:Password"] = "unused",
                ["RabbitMq:VirtualHost"] = "/",
                ["RabbitMq:ExchangeName"] = "unused",
                ["RabbitMq:DispatcherEnabled"] = "true",
                ["RabbitMq:IdleDelay"] = "00:00:00.050",
                ["RabbitMq:FailureDelay"] = "00:00:00.050"
            });

        builder.AddOutboxWorker();

        // Registered after the worker's own services, so these win.
        builder.Services.AddSingleton<IEventPublisherFactory>(publishers);
        configure?.Invoke(builder.Services);

        return builder.Build();
    }

    // Only the worker is started: the topology verifier would need a broker.
    private static OutboxWorker GetWorker(IHost host)
    {
        return host.Services
            .GetServices<IHostedService>()
            .OfType<OutboxWorker>()
            .Single();
    }

    private static async Task StopAsync(OutboxWorker worker)
    {
        // Not tied to the test token, so a failed test still stops the loop.
        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await worker.StopAsync(shutdown.Token);
    }

    private static void AssertStoppedCleanly(OutboxWorker worker)
    {
        Assert.NotNull(worker.ExecuteTask);
        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
    }

    private static async Task<Guid[]> SeedAsync(
        CommerceCoreDbContext db,
        TenantId tenantId,
        int count,
        CancellationToken cancellationToken)
    {
        db.Tenants.Add(Tenant.Create(
            tenantId,
            $"session-{tenantId.Value:N}",
            "Session Tenant"));

        // Distinct timestamps fix the order in which the store claims them.
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var ids = new Guid[count];

        for (int index = 0; index < count; index++)
        {
            OutboxMessage message = OutboxMessage.Create(
                new ProductCreatedDomainEvent(
                    ProductId.New(),
                    start.AddSeconds(index)),
                tenantId,
                JsonOptions);

            db.OutboxMessages.Add(message);
            ids[index] = message.Id;
        }

        await db.SaveChangesAsync(cancellationToken);

        return ids;
    }

    private static Task<OutboxMessage> FindAsync(
        CommerceCoreDbContext db,
        Guid messageId,
        CancellationToken cancellationToken)
    {
        return db.OutboxMessages
            .AsNoTracking()
            .SingleAsync(message => message.Id == messageId, cancellationToken);
    }

    private static async Task ExpireLeaseAsync(
        CommerceCoreDbContext db,
        Guid messageId,
        CancellationToken cancellationToken)
    {
        int updated = await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE outbox.messages
            SET lease_expires_on_utc = statement_timestamp() - interval '1 second'
            WHERE id = {messageId}
            """,
            cancellationToken);

        Assert.Equal(1, updated);
    }

    private static async Task WaitForProcessedAsync(
        CommerceCoreDbContext db,
        Guid messageId,
        CancellationToken cancellationToken)
    {
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        while (!await db.OutboxMessages.AnyAsync(
            message => message.Id == messageId && message.ProcessedOnUtc != null,
            timeout.Token))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
        }
    }

    private readonly record struct Delivery(int Session, Guid MessageId);

    // Records every publish with the number of the session whose publisher
    // sent it.
    private sealed class RecordingPublisherFactory : IEventPublisherFactory
    {
        private readonly ConcurrentQueue<Delivery> _deliveries = new();
        private int _created;
        private int _disposed;

        public Delivery[] Deliveries => _deliveries.ToArray();

        public int Created => Volatile.Read(ref _created);

        public int Disposed => Volatile.Read(ref _disposed);

        public Task<IEventPublisher> CreateAsync(CancellationToken cancellationToken)
        {
            int session = Interlocked.Increment(ref _created);

            return Task.FromResult<IEventPublisher>(new Publisher(this, session));
        }

        private sealed class Publisher(
            RecordingPublisherFactory owner,
            int session) : IEventPublisher
        {
            public Task PublishAsync(
                OutboundEvent message,
                CancellationToken cancellationToken)
            {
                owner._deliveries.Enqueue(new Delivery(session, message.MessageId));
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync()
            {
                Interlocked.Increment(ref owner._disposed);
                return ValueTask.CompletedTask;
            }
        }
    }

    // Lets one completion fail after its event was published, as a dropped
    // database connection would; every other call reaches the real store.
    private sealed class CompletionFailingStore(
        OutboxDeliveryStore inner,
        FailOnce failure) : IOutboxDeliveryStore
    {
        public Task<LeasedOutboxMessage?> ClaimAsync(
            TimeSpan leaseDuration,
            CancellationToken cancellationToken)
        {
            return inner.ClaimAsync(leaseDuration, cancellationToken);
        }

        public Task<bool> CompleteAsync(
            Guid messageId,
            Guid leaseId,
            CancellationToken cancellationToken)
        {
            if (failure.TryTrip())
            {
                return Task.FromException<bool>(
                    new NpgsqlException("Simulated connection loss."));
            }

            return inner.CompleteAsync(messageId, leaseId, cancellationToken);
        }

        public Task<bool> FailAsync(
            Guid messageId,
            Guid leaseId,
            string errorCode,
            CancellationToken cancellationToken)
        {
            return inner.FailAsync(messageId, leaseId, errorCode, cancellationToken);
        }
    }

    private sealed class FailOnce
    {
        private int _remaining = 1;

        public bool TryTrip() => Interlocked.Exchange(ref _remaining, 0) == 1;
    }
}
