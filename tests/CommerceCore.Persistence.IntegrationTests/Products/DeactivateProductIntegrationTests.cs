using CommerceCore.Application.Catalog.Products.Commands.DeactivateProduct;
using CommerceCore.Application.Common.Abstractions;
using CommerceCore.Domain.Catalog.Attributes.ValueObjects;
using CommerceCore.Domain.Catalog.Products;
using CommerceCore.Domain.Catalog.Products.Enums;
using CommerceCore.Domain.Catalog.Products.Events;
using CommerceCore.Domain.Catalog.Products.ValueObjects;
using CommerceCore.Domain.Catalog.ProductTypes;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
using CommerceCore.Domain.Common.ValueObjects;
using CommerceCore.Domain.Common.ValueObjects.Localization;
using CommerceCore.Persistence.IntegrationTests.Infrastructure;
using CommerceCore.Persistence.Outbox;
using CommerceCore.Platform.Contracts;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceCore.Persistence.IntegrationTests.Products;

// Runs the handler as the application role, so row-level security and the
// auditing and outbox interceptors take part. Each test uses a new tenant, so
// it sees only its own rows.
[Collection(nameof(PostgreSqlCollection))]
public sealed class DeactivateProductIntegrationTests(
    PostgreSqlFixture fixture)
{
    [Fact]
    public async Task Send_WhenProductIsActive_DeactivatesWithoutOutboxRow()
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
            activate: true,
            cancellationToken);

        dbContext.ChangeTracker.Clear();

        ISender sender = scope.ServiceProvider.GetRequiredService<ISender>();

        DeactivateProductResult? result = await sender.Send(
            new DeactivateProductCommand(seeded.Id.Value),
            cancellationToken);

        Assert.NotNull(result);
        Assert.Equal(seeded.Id.Value, result.ProductId);
        Assert.Equal("Inactive", result.Status);

        dbContext.ChangeTracker.Clear();

        Product product = await dbContext.Products.SingleAsync(
            item => item.Id == seeded.Id,
            cancellationToken);

        Assert.Equal(ProductStatus.Inactive, product.Status);
        Assert.False(product.IsDeleted);
        Assert.Equal(now, product.UpdatedAtUtc);
        Assert.Equal("integration-test", product.UpdatedBy);

        // Deactivation raises no event, so the row written when the product
        // was created is still the only one. A new event type without an
        // integration contract would be dead-lettered by the worker.
        OutboxMessage message = Assert.Single(
            await dbContext.Set<OutboxMessage>()
                .ToListAsync(cancellationToken));

        Assert.Equal(typeof(ProductCreatedDomainEvent).FullName, message.Type);
    }

    [Fact]
    public async Task Handle_WhenProductIsDraft_LeavesItUnchanged()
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

        Product seeded = await SeedProductAsync(
            dbContext,
            tenantId,
            activate: false,
            cancellationToken);

        dbContext.ChangeTracker.Clear();

        DeactivateProductCommandHandler handler = ActivatorUtilities
            .CreateInstance<DeactivateProductCommandHandler>(scope.ServiceProvider);

        DeactivateProductResult? result = await handler.Handle(
            new DeactivateProductCommand(seeded.Id.Value),
            cancellationToken);

        Assert.NotNull(result);
        Assert.Equal("Draft", result.Status);

        dbContext.ChangeTracker.Clear();

        Product product = await dbContext.Products.SingleAsync(
            item => item.Id == seeded.Id,
            cancellationToken);

        // Only an active product can be deactivated. Nothing changed, so
        // nothing was written.
        Assert.Equal(ProductStatus.Draft, product.Status);
        Assert.Null(product.UpdatedAtUtc);
    }

    private static async Task<Product> SeedProductAsync(
        CommerceCoreDbContext dbContext,
        TenantId tenantId,
        bool activate,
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
            new DateTimeOffset(2026, 8, 15, 14, 0, 0, TimeSpan.Zero));

        if (activate)
        {
            ProductVariant variant = product.AddVariant(
                VariantSku.Create($"lamp-{Guid.NewGuid():N}"),
                Money.Create(25.5m, "AZN"),
                AttributeValueBag.Empty,
                isDefault: true);

            product.ActivateVariant(variant.Id);
            product.Activate();
        }

        dbContext.Products.Add(product);

        await dbContext.SaveChangesAsync(cancellationToken);

        return product;
    }
}
