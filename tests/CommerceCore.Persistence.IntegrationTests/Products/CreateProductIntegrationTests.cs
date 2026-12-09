using System.Text.Json;
using CommerceCore.Application.Catalog.Products.Commands.CreateProduct;
using CommerceCore.Application.Common.Abstractions;
using CommerceCore.Domain.Catalog.Products;
using CommerceCore.Domain.Catalog.Products.Enums;
using CommerceCore.Domain.Catalog.Products.Events;
using CommerceCore.Domain.Catalog.Products.Exceptions;
using CommerceCore.Domain.Catalog.Products.ValueObjects;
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
public sealed class CreateProductIntegrationTests(
    PostgreSqlFixture fixture)
{
    [Fact]
    public async Task Handle_WithAssignableType_PersistsDraftAndProductCreatedOutboxRow()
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

        ProductTypeId productTypeId = await SeedProductTypeAsync(
            dbContext,
            tenantId,
            isAssignable: true,
            cancellationToken);

        CreateProductCommandHandler handler = CreateHandler(
            scope.ServiceProvider,
            dbContext);

        CreateProductResult result = await handler.Handle(
            CreateCommand(productTypeId),
            cancellationToken);

        dbContext.ChangeTracker.Clear();

        ProductId productId = ProductId.From(result.ProductId);

        Product product = await dbContext.Products.SingleAsync(
            item => item.Id == productId,
            cancellationToken);

        LanguageCode english = LanguageCode.Create("en");

        Assert.Equal(tenantId, product.TenantId);
        Assert.Equal(productTypeId, product.ProductTypeId);
        Assert.Equal(ProductStatus.Draft, product.Status);
        Assert.Equal(Money.Create(25.5m, "AZN"), product.Price);
        Assert.Equal(english, product.Name.DefaultLanguage);
        Assert.Equal("Desk lamp", product.Name.Get(english));
        Assert.Equal(
            "Stolüstü lampa",
            product.Name.Get(LanguageCode.Create("az")));
        Assert.Equal(now, product.CreatedAtUtc);
        Assert.Equal("integration-test", product.CreatedBy);

        // The worker publishes this row as catalog.product.created.v1.
        OutboxMessage message = Assert.Single(
            await dbContext.Set<OutboxMessage>()
                .ToListAsync(cancellationToken));

        Assert.Equal(typeof(ProductCreatedDomainEvent).FullName, message.Type);
        Assert.Equal(tenantId, message.TenantId);
        Assert.Equal(now, message.OccurredOnUtc);

        using JsonDocument content = JsonDocument.Parse(message.Content);

        Assert.Equal(
            result.ProductId,
            content.RootElement
                .GetProperty("productId")
                .GetProperty("value")
                .GetGuid());
    }

    [Fact]
    public async Task Handle_WhenTypeIsNotAssignable_ThrowsAndWritesNothing()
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

        ProductTypeId productTypeId = await SeedProductTypeAsync(
            dbContext,
            tenantId,
            isAssignable: false,
            cancellationToken);

        CreateProductCommandHandler handler = CreateHandler(
            scope.ServiceProvider,
            dbContext);

        ProductDomainException exception = await Assert.ThrowsAsync<
            ProductDomainException>(() => handler.Handle(
                CreateCommand(productTypeId),
                cancellationToken).AsTask());

        Assert.Equal("product.product_type_not_assignable", exception.Code);

        Assert.False(await dbContext.Products
            .IgnoreQueryFilters()
            .AnyAsync(cancellationToken));

        Assert.False(await dbContext.Set<OutboxMessage>()
            .AnyAsync(cancellationToken));
    }

    private static CreateProductCommandHandler CreateHandler(
        IServiceProvider serviceProvider,
        CommerceCoreDbContext dbContext)
    {
        return new CreateProductCommandHandler(
            dbContext,
            serviceProvider.GetRequiredService<IClock>(),
            serviceProvider.GetRequiredService<ITenantContext>());
    }

    private static CreateProductCommand CreateCommand(
        ProductTypeId productTypeId)
    {
        return new CreateProductCommand(
            productTypeId.Value,
            DefaultLanguage: "en",
            NameTranslations: new Dictionary<string, string>
            {
                ["en"] = "Desk lamp",
                ["az"] = "Stolüstü lampa"
            },
            PriceAmount: 25.5m,
            Currency: "AZN");
    }

    private static async Task<ProductTypeId> SeedProductTypeAsync(
        CommerceCoreDbContext dbContext,
        TenantId tenantId,
        bool isAssignable,
        CancellationToken cancellationToken)
    {
        ProductType productType = ProductType.CreateRoot(
            tenantId,
            ProductTypeCode.Create($"type_{Guid.NewGuid():N}"[..12]),
            isAssignable);

        dbContext.ProductTypes.Add(productType);

        await dbContext.SaveChangesAsync(cancellationToken);

        return productType.Id;
    }
}
