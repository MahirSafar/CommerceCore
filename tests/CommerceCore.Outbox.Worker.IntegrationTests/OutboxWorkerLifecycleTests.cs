using CommerceCore.Outbox.Worker.Configuration;
using CommerceCore.Outbox.Worker.Dispatching;
using CommerceCore.Outbox.Worker.Messaging;
using CommerceCore.Platform.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace CommerceCore.Outbox.Worker.IntegrationTests;

public sealed class OutboxWorkerLifecycleTests
{
    [Fact]
    public async Task DisabledWorker_DoesNotCreateDatabaseScope()
    {
        CancellationToken token = TestContext.Current.CancellationToken;

        var scopeFactory = Substitute.For<IServiceScopeFactory>();
        var publisherFactory = Substitute.For<IEventPublisherFactory>();

        using var worker = new OutboxWorker(
            scopeFactory,
            publisherFactory,
            Options.Create(new RabbitMqOptions { DispatcherEnabled = false }),
            NullLogger<OutboxWorker>.Instance);

        await worker.StartAsync(token);

        Assert.NotNull(worker.ExecuteTask);
        await worker.ExecuteTask.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);

        await worker.StopAsync(token);

        scopeFactory.DidNotReceive().CreateScope();
        await publisherFactory.DidNotReceive().CreateAsync(
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StopDuringFailureDelay_EndsWorkerCleanly()
    {
        CancellationToken token = TestContext.Current.CancellationToken;

        var publisherFactory = Substitute.For<IEventPublisherFactory>();
        var failed = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        publisherFactory.CreateAsync(Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                failed.TrySetResult();
                return Task.FromException<IEventPublisher>(
                    new IOException("Simulated broker outage."));
            });

        using var worker = new OutboxWorker(
            Substitute.For<IServiceScopeFactory>(),
            publisherFactory,
            Options.Create(new RabbitMqOptions
            {
                DispatcherEnabled = true,
                FailureDelay = TimeSpan.FromMinutes(5)
            }),
            NullLogger<OutboxWorker>.Instance);

        await worker.StartAsync(token);
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5), token);

        // Stopping must end the delay at once, not wait it out.
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(token);
        shutdown.CancelAfter(TimeSpan.FromSeconds(5));

        await worker.StopAsync(shutdown.Token);

        Assert.NotNull(worker.ExecuteTask);
        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
        await publisherFactory.Received(1).CreateAsync(
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void TenantContext_IsScopedAndCannotBeReassigned()
    {
        var services = new ServiceCollection();
        services.AddScoped<WorkerTenantContext>();
        services.AddScoped<ITenantContext>(provider => provider.GetRequiredService<WorkerTenantContext>());

        using ServiceProvider provider = services.BuildServiceProvider();

        using IServiceScope firstScope = provider.CreateScope();
        using IServiceScope secondScope = provider.CreateScope();

        var first = firstScope.ServiceProvider
            .GetRequiredService<WorkerTenantContext>();
        var second = secondScope.ServiceProvider
            .GetRequiredService<WorkerTenantContext>();

        TenantId tenantId = TenantId.New();

        first.Initialize(tenantId);

        Assert.Equal(tenantId, first.TenantId);
        Assert.Null(second.TenantId);
        Assert.Same(
            first,
            firstScope.ServiceProvider.GetRequiredService<ITenantContext>());

        Assert.Throws<InvalidOperationException>(
            () => first.Initialize(TenantId.New()));
    }
}
