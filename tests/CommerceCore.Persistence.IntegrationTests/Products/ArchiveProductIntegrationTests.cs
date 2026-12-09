using System.Text.Json;
using CommerceCore.Application.Catalog.Products.Commands.ArchiveProduct;
using CommerceCore.Application.Common.Abstractions;
using CommerceCore.Domain.Catalog.Products;
using CommerceCore.Domain.Catalog.Products.Events;
using CommerceCore.Domain.Catalog.ProductTypes;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
using CommerceCore.Domain.Common.ValueObjects;
using CommerceCore.Domain.Common.ValueObjects.Localization;
using CommerceCore.Persistence.IntegrationTests.Infrastructure;
using CommerceCore.Persistence.Outbox;
using CommerceCore.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceCore.Persistence.IntegrationTests.Products;

// Runs the handler as the application role, so row-level security and the
// auditing and outbox interceptors take part. Each test uses a new tenant, so
// it sees only its own rows.
[Collection(nameof(PostgreSqlCollection))]
public sealed class ArchiveProductIntegrationTests(
    PostgreSqlFixture fixture)
{
    [Fact]
    public async Task Handle_WhenProductExists_ArchivesAndWritesProductArchivedOutboxRow()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        TenantId tenantId = await fixture.CreateTenantAsync(cancellationToken);
        var tenantContext = fixture.Services.GetRequiredService<TestTenantContext>();
        tenantContext.SetTenant(tenantId);

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        DateTimeOffset now = scope.ServiceProvider
            .GetRequiredService<IClock>()
            .UtcNow;

        Product seeded = await SeedProductAsync(
            dbContext,
            tenantId,
            createdAtUtc: now.AddHours(-1),
            cancellationToken);

        dbContext.ChangeTracker.Clear();

        ArchiveProductCommandHandler handler = CreateHandler(
            scope.ServiceProvider,
            dbContext);

        ArchiveProductResult? result = await handler.Handle(
            new ArchiveProductCommand(seeded.Id.Value),
            cancellationToken);

        Assert.NotNull(result);
        Assert.Equal(seeded.Id.Value, result.ProductId);
        Assert.Equal(now, result.ArchivedAtUtc);

        dbContext.ChangeTracker.Clear();

        // The global query filter hides archived products.
        Assert.False(await dbContext.Products.AnyAsync(
            item => item.Id == seeded.Id,
            cancellationToken));

        Product product = await dbContext.Products
            .IgnoreQueryFilters()
            .SingleAsync(item => item.Id == seeded.Id, cancellationToken);

        Assert.True(product.IsDeleted);
        Assert.Equal(now, product.DeletedAtUtc);
        Assert.Equal("integration-test", product.DeletedBy);

        List<OutboxMessage> messages = await dbContext.Set<OutboxMessage>()
            .OrderBy(message => message.OccurredOnUtc)
            .ToListAsync(cancellationToken);

        Assert.Collection(
            messages,
            message => Assert.Equal(
                typeof(ProductCreatedDomainEvent).FullName,
                message.Type),
            message => Assert.Equal(
                typeof(ProductArchivedDomainEvent).FullName,
                message.Type));

        // The worker publishes this row as catalog.product.archived.v1.
        OutboxMessage archived = messages[1];

        Assert.Equal(tenantId, archived.TenantId);
        Assert.Equal(now, archived.OccurredOnUtc);

        using JsonDocument content = JsonDocument.Parse(archived.Content);

        JsonElement root = content.RootElement;

        Assert.Equal(
            seeded.Id.Value,
            root.GetProperty("productId").GetProperty("value").GetGuid());

        Assert.Equal(
            now,
            root.GetProperty("archivedAtUtc").GetDateTimeOffset());

        Assert.Equal(
            "integration-test",
            root.GetProperty("archivedBy").GetString());
    }

    [Fact]
    public async Task Handle_WhenProductIsAlreadyArchived_ReturnsNullAndKeepsFirstArchive()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        TenantId tenantId = await fixture.CreateTenantAsync(cancellationToken);
        var tenantContext = fixture.Services.GetRequiredService<TestTenantContext>();
        tenantContext.SetTenant(tenantId);

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        DateTimeOffset now = scope.ServiceProvider
            .GetRequiredService<IClock>()
            .UtcNow;

        Product seeded = await SeedProductAsync(
            dbContext,
            tenantId,
            createdAtUtc: now.AddHours(-2),
            cancellationToken);

        DateTimeOffset firstArchivedAtUtc = now.AddHours(-1);

        seeded.Archive(firstArchivedAtUtc, "first-archiver");

        await dbContext.SaveChangesAsync(cancellationToken);

        dbContext.ChangeTracker.Clear();

        ArchiveProductCommandHandler handler = CreateHandler(
            scope.ServiceProvider,
            dbContext);

        ArchiveProductResult? result = await handler.Handle(
            new ArchiveProductCommand(seeded.Id.Value),
            cancellationToken);

        // The global query filter hides the product from the handler, so the
        // API answers 404 instead of archiving it again.
        Assert.Null(result);

        Product product = await dbContext.Products
            .IgnoreQueryFilters()
            .SingleAsync(item => item.Id == seeded.Id, cancellationToken);

        Assert.Equal(firstArchivedAtUtc, product.DeletedAtUtc);
        Assert.Equal("first-archiver", product.DeletedBy);

        Assert.Collection(
            await dbContext.Set<OutboxMessage>()
                .OrderBy(message => message.OccurredOnUtc)
                .Select(message => message.Type)
                .ToListAsync(cancellationToken),
            type => Assert.Equal(
                typeof(ProductCreatedDomainEvent).FullName,
                type),
            type => Assert.Equal(
                typeof(ProductArchivedDomainEvent).FullName,
                type));
    }

    private static ArchiveProductCommandHandler CreateHandler(
        IServiceProvider serviceProvider,
        CommerceCoreDbContext dbContext)
    {
        return new ArchiveProductCommandHandler(
            dbContext,
            serviceProvider.GetRequiredService<IClock>(),
            serviceProvider.GetRequiredService<ICurrentUser>());
    }

    private static async Task<Product> SeedProductAsync(
        CommerceCoreDbContext dbContext,
        TenantId tenantId,
        DateTimeOffset createdAtUtc,
        CancellationToken cancellationToken)
    {
        ProductType productType = ProductType.CreateRoot(
            tenantId,
            ProductTypeCode.Create($"type_{Guid.NewGuid():N}"[..12]),
            isAssignable: true);

        dbContext.ProductTypes.Add(productType);

        await dbContext.SaveChangesAsync(cancellationToken);

        LanguageCode language = LanguageCode.Create("en");

        LocalizedText name = LocalizedText.Create(
            language,
            [
                new KeyValuePair<LanguageCode, string>(
                    language,
                    "Desk lamp")
            ]);

        Product product = Product.Create(
            tenantId,
            name,
            Money.Create(25.5m, "AZN"),
            productType.Id,
            createdAtUtc);

        dbContext.Products.Add(product);

        await dbContext.SaveChangesAsync(cancellationToken);

        return product;
    }
}
