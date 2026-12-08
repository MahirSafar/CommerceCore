using System.Globalization;
using System.Text;
using System.Text.Json;
using CommerceCore.Domain.Catalog.Products.Events;
using CommerceCore.Domain.Catalog.Products.ValueObjects;
using CommerceCore.Domain.Common.Events;
using CommerceCore.Outbox.Worker.Configuration;
using CommerceCore.Persistence;
using CommerceCore.Persistence.Outbox;
using CommerceCore.Platform.Contracts;
using CommerceCore.Platform.ControlPlane.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using RabbitMQ.Client;

namespace CommerceCore.Outbox.Worker.IntegrationTests;

public sealed class OutboxWorkerEndToEndTests(RabbitMqFixture rabbitMq)
    : IClassFixture<RabbitMqFixture>
{
    private const string ProductCreatedRoutingKey = "catalog.product.created.v1";

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Worker_PublishesActiveTenants_AndLeavesInactiveTenantPending(
        bool delayedBinding)
    {
        CancellationToken token = TestContext.Current.CancellationToken;

        await using OutboxWorkerDatabase database =
            await OutboxWorkerDatabase.StartAsync(token);

        await using var adminDb = database.CreateAdminContext();

        OutboxMessage[] seeded = await SeedAsync(adminDb, token);
        string runtimeConnection = database.RuntimeConnectionString;

        // Runtime rolu tenant sessiyası olmadan mesajları görə bilməməlidir.
        var runtimeOptions = new DbContextOptionsBuilder<CommerceCoreDbContext>()
            .UseNpgsql(runtimeConnection)
            .Options;

        await using (var unscopedDb = new CommerceCoreDbContext(runtimeOptions))
        {
            Assert.Equal(0, await unscopedDb.OutboxMessages.CountAsync(token));
        }

        string exchangeName = $"e2e.events.{Guid.NewGuid():N}";
        string queueName = $"e2e.queue.{Guid.NewGuid():N}";

        await using IConnection connection = await rabbitMq.ConnectAsync(token);
        await using IChannel channel = await connection.CreateChannelAsync(
            cancellationToken: token);

        await DeclareExchangeAndQueueAsync(channel, exchangeName, queueName, token);

        if (!delayedBinding)
        {
            await BindQueueAsync(channel, exchangeName, queueName, token);
        }

        RabbitMqOptions rabbitOptions =
            await rabbitMq.CreateRestrictedPublisherAsync(exchangeName, token);

        using IHost host = BuildHost(runtimeConnection, rabbitOptions);

        try
        {
            await host.StartAsync(token);

            if (delayedBinding)
            {
                OutboxMessage failed = await WaitForRetryAsync(
                    adminDb,
                    seeded[0].Id,
                    token);

                Assert.Null(failed.ProcessedOnUtc);
                Assert.Null(failed.DeadLetteredOnUtc);
                Assert.Null(failed.LeaseId);
                Assert.Null(failed.LeaseExpiresOnUtc);
                Assert.NotNull(failed.NextAttemptOnUtc);
                Assert.Equal("publish_failed", failed.LastError);
                Assert.True(failed.AttemptCount >= 1);

                Assert.Null(await channel.BasicGetAsync(
                    queue: queueName,
                    autoAck: true,
                    cancellationToken: token));

                await BindQueueAsync(channel, exchangeName, queueName, token);
            }

            await WaitForCompletionAsync(
                adminDb,
                seeded[0].Id,
                seeded[2].Id,
                token);
        }
        finally
        {
            using var shutdown =
                new CancellationTokenSource(TimeSpan.FromSeconds(20));

            await host.StopAsync(shutdown.Token);
        }

        OutboxMessage[] persisted = await adminDb.OutboxMessages
            .AsNoTracking()
            .ToArrayAsync(token);

        foreach (OutboxMessage message in persisted)
        {
            Assert.Null(message.LeaseId);
            Assert.Null(message.LeaseExpiresOnUtc);
            Assert.Null(message.DeadLetteredOnUtc);

            if (message.Id == seeded[1].Id)
            {
                Assert.Null(message.ProcessedOnUtc);
                Assert.Equal(0, message.AttemptCount);
            }
            else
            {
                Assert.NotNull(message.ProcessedOnUtc);
                Assert.Null(message.LastError);
                Assert.Null(message.NextAttemptOnUtc);

                if (!delayedBinding)
                {
                    Assert.Equal(1, message.AttemptCount);
                }
                else
                {
                    int minimumAttempts = message.Id == seeded[0].Id ? 2 : 1;
                    Assert.InRange(
                        message.AttemptCount,
                        minimumAttempts,
                        OutboxDeliveryStore.MaximumAttempts);
                }
            }
        }

        var expected = new Dictionary<Guid, TenantId>
        {
            [seeded[0].Id] = seeded[0].TenantId,
            [seeded[2].Id] = seeded[2].TenantId
        };

        for (int index = 0; index < 2; index++)
        {
            BasicGetResult? received = await channel.BasicGetAsync(
                queue: queueName,
                autoAck: true,
                cancellationToken: token);

            Assert.NotNull(received);

            using JsonDocument document = JsonDocument.Parse(received.Body);
            JsonElement body = document.RootElement;
            Guid messageId = body.GetProperty("messageId").GetGuid();

            Assert.True(expected.Remove(messageId, out TenantId tenantId));
            Assert.Equal(tenantId.Value, body.GetProperty("tenantId").GetGuid());
            Assert.Equal(messageId.ToString("D"), received.BasicProperties.MessageId);

            Assert.NotNull(received.BasicProperties.Headers);

            byte[] header = Assert.IsType<byte[]>(
                received.BasicProperties.Headers["tenant-id"]);

            Assert.Equal(
                tenantId.Value.ToString("D"),
                Encoding.UTF8.GetString(header));
        }

        Assert.Empty(expected);

        Assert.Null(await channel.BasicGetAsync(
            queue: queueName,
            autoAck: true,
            cancellationToken: token));
    }

    [Fact]
    public async Task Worker_DeadLettersUnmappedEvent_AndDeliversTheRest()
    {
        CancellationToken token = TestContext.Current.CancellationToken;

        await using OutboxWorkerDatabase database =
            await OutboxWorkerDatabase.StartAsync(token);

        await using var adminDb = database.CreateAdminContext();

        OutboxMessage[] seeded = await SeedAsync(adminDb, token);

        // Older than the first tenant's deliverable row, so the worker claims
        // it first; the deliverable row must still get through.
        OutboxMessage unmapped = OutboxMessage.Create(
            new UnmappedDomainEvent(
                Guid.CreateVersion7(),
                seeded[0].OccurredOnUtc.AddSeconds(-1)),
            seeded[0].TenantId,
            JsonOptions);

        adminDb.OutboxMessages.Add(unmapped);
        await adminDb.SaveChangesAsync(token);

        string exchangeName = $"e2e.events.{Guid.NewGuid():N}";
        string queueName = $"e2e.queue.{Guid.NewGuid():N}";

        await using IConnection connection = await rabbitMq.ConnectAsync(token);
        await using IChannel channel = await connection.CreateChannelAsync(
            cancellationToken: token);

        await DeclareExchangeAndQueueAsync(channel, exchangeName, queueName, token);
        await BindQueueAsync(channel, exchangeName, queueName, token);

        RabbitMqOptions rabbitOptions =
            await rabbitMq.CreateRestrictedPublisherAsync(exchangeName, token);

        // Short pauses between sessions. The store computes its backoff in
        // SQL, so the test moves each recorded failure forward instead.
        using IHost host = BuildHost(
            database.RuntimeConnectionString,
            rabbitOptions,
            TimeSpan.FromMilliseconds(50));

        try
        {
            await host.StartAsync(token);

            await SkipBackoffUntilDeadLetteredAsync(adminDb, unmapped.Id, token);

            await WaitForCompletionAsync(
                adminDb,
                seeded[0].Id,
                seeded[2].Id,
                token);
        }
        finally
        {
            using var shutdown =
                new CancellationTokenSource(TimeSpan.FromSeconds(20));

            await host.StopAsync(shutdown.Token);
        }

        Dictionary<Guid, OutboxMessage> persisted = await adminDb.OutboxMessages
            .AsNoTracking()
            .ToDictionaryAsync(message => message.Id, token);

        // The last attempt dead-letters the row with its own error code; the
        // sweep for exhausted rows would write delivery_attempts_exhausted.
        OutboxMessage deadLettered = persisted[unmapped.Id];

        Assert.NotNull(deadLettered.DeadLetteredOnUtc);
        Assert.Equal("unsupported_event_type", deadLettered.LastError);
        Assert.Equal(OutboxDeliveryStore.MaximumAttempts, deadLettered.AttemptCount);
        Assert.Null(deadLettered.ProcessedOnUtc);
        Assert.Null(deadLettered.LeaseId);
        Assert.Null(deadLettered.LeaseExpiresOnUtc);
        Assert.Null(deadLettered.NextAttemptOnUtc);

        Guid[] deliverable = [seeded[0].Id, seeded[2].Id];

        foreach (Guid id in deliverable)
        {
            OutboxMessage delivered = persisted[id];

            Assert.NotNull(delivered.ProcessedOnUtc);
            Assert.Null(delivered.LastError);
            Assert.Equal(1, delivered.AttemptCount);
        }

        // The inactive tenant's row is never claimed.
        Assert.Equal(0, persisted[seeded[1].Id].AttemptCount);

        // Only the deliverable rows reach the broker.
        var expected = new HashSet<Guid>(deliverable);

        for (int index = 0; index < deliverable.Length; index++)
        {
            BasicGetResult? received = await channel.BasicGetAsync(
                queue: queueName,
                autoAck: true,
                cancellationToken: token);

            Assert.NotNull(received);

            using JsonDocument document = JsonDocument.Parse(received.Body);

            Assert.True(expected.Remove(
                document.RootElement.GetProperty("messageId").GetGuid()));
        }

        Assert.Empty(expected);

        Assert.Null(await channel.BasicGetAsync(
            queue: queueName,
            autoAck: true,
            cancellationToken: token));
    }

    private static async Task DeclareExchangeAndQueueAsync(
        IChannel channel,
        string exchangeName,
        string queueName,
        CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(
            exchange: exchangeName,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: queueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum"
            },
            cancellationToken: cancellationToken);
    }

    private static Task BindQueueAsync(
        IChannel channel,
        string exchangeName,
        string queueName,
        CancellationToken cancellationToken)
    {
        return channel.QueueBindAsync(
            queue: queueName,
            exchange: exchangeName,
            routingKey: ProductCreatedRoutingKey,
            cancellationToken: cancellationToken);
    }

    private static IHost BuildHost(
        string runtimeConnection,
        RabbitMqOptions rabbitOptions,
        TimeSpan? loopDelay = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:CommerceCoreDatabase"] = runtimeConnection,
            ["RabbitMq:HostName"] = rabbitOptions.HostName,
            ["RabbitMq:Port"] =
                rabbitOptions.Port.ToString(CultureInfo.InvariantCulture),
            ["RabbitMq:UserName"] = rabbitOptions.UserName,
            ["RabbitMq:Password"] = rabbitOptions.Password,
            ["RabbitMq:VirtualHost"] = rabbitOptions.VirtualHost,
            ["RabbitMq:ExchangeName"] = rabbitOptions.ExchangeName,
            ["RabbitMq:DispatcherEnabled"] = "true"
        };

        if (loopDelay is { } delay)
        {
            string value = delay.ToString("c", CultureInfo.InvariantCulture);

            settings["RabbitMq:IdleDelay"] = value;
            settings["RabbitMq:FailureDelay"] = value;
        }

        HostApplicationBuilder builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings
            {
                DisableDefaults = true
            });

        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddOutboxWorker();

        return builder.Build();
    }

    private static async Task<OutboxMessage[]> SeedAsync(
        CommerceCoreDbContext db,
        CancellationToken token)
    {
        // Qeyri-aktiv tenant sıralamada iki aktiv tenantın arasındadır.
        TenantId[] ids =
        [
            TenantId.From(Guid.Parse("00000000-0000-0000-0000-000000000001")),
            TenantId.From(Guid.Parse("00000000-0000-0000-0000-000000000002")),
            TenantId.From(Guid.Parse("00000000-0000-0000-0000-000000000003"))
        ];

        var messages = new OutboxMessage[ids.Length];

        for (int index = 0; index < ids.Length; index++)
        {
            Tenant tenant = Tenant.Create(
                ids[index],
                $"e2e-{ids[index].Value:N}",
                "E2E Tenant");

            if (index == 1)
                tenant.Deactivate();

            db.Tenants.Add(tenant);

            messages[index] = OutboxMessage.Create(
                new ProductCreatedDomainEvent(
                    ProductId.New(),
                    DateTimeOffset.UtcNow),
                ids[index],
                JsonOptions);

            db.OutboxMessages.Add(messages[index]);
        }

        await db.SaveChangesAsync(token);

        return messages;
    }

    private static async Task WaitForCompletionAsync(
        CommerceCoreDbContext db,
        Guid firstId,
        Guid secondId,
        CancellationToken cancellationToken)
    {
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(45));

        while (true)
        {
            int completed = await db.OutboxMessages.CountAsync(
                message =>
                    (message.Id == firstId || message.Id == secondId) &&
                    message.ProcessedOnUtc != null,
                timeout.Token);

            if (completed == 2)
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
    }

    private static async Task<OutboxMessage> WaitForRetryAsync(
        CommerceCoreDbContext db,
        Guid messageId,
        CancellationToken cancellationToken)
    {
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(45));

        while (true)
        {
            OutboxMessage message = await db.OutboxMessages
                .AsNoTracking()
                .SingleAsync(
                    candidate => candidate.Id == messageId,
                    timeout.Token);

            if (message.ProcessedOnUtc is not null ||
                message.DeadLetteredOnUtc is not null)
            {
                throw new InvalidOperationException(
                    "Expected a pending retry before the queue was bound.");
            }

            if (message.LastError == "publish_failed" &&
                message.NextAttemptOnUtc is not null)
            {
                return message;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
    }

    // The store waits 5, 10, 20 and 40 seconds before the later attempts.
    // Each recorded failure is moved forward, so the row reaches its last
    // attempt in seconds while the worker still decides every outcome.
    private static async Task SkipBackoffUntilDeadLetteredAsync(
        CommerceCoreDbContext db,
        Guid messageId,
        CancellationToken cancellationToken)
    {
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(45));

        while (true)
        {
            OutboxMessage message = await db.OutboxMessages
                .AsNoTracking()
                .SingleAsync(
                    candidate => candidate.Id == messageId,
                    timeout.Token);

            if (message.ProcessedOnUtc is not null)
            {
                throw new InvalidOperationException(
                    "Expected the unmapped event to be dead-lettered, not delivered.");
            }

            if (message.DeadLetteredOnUtc is not null)
            {
                return;
            }

            // A leased row belongs to the worker; only a failure that waits
            // for its next attempt is moved forward.
            await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE outbox.messages
                SET next_attempt_on_utc = statement_timestamp() - interval '1 second'
                WHERE id = {messageId}
                    AND lease_id IS NULL
                    AND next_attempt_on_utc > statement_timestamp()
                """,
                timeout.Token);

            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
    }

    // A domain event without an integration contract, like one renamed
    // after its rows were written.
    private sealed record UnmappedDomainEvent(
        Guid EventId,
        DateTimeOffset OccurredOnUtc) : IDomainEvent;
}
