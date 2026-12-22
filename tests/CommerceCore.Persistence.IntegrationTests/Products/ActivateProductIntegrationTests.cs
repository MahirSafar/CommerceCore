using CommerceCore.Application.Catalog.Products.Commands.ActivateProduct;
using CommerceCore.Domain.Catalog.Attributes.ValueObjects;
using CommerceCore.Domain.Catalog.Products;
using CommerceCore.Domain.Catalog.Products.Enums;
using CommerceCore.Domain.Catalog.Products.ValueObjects;
using CommerceCore.Domain.Catalog.ProductTypes.Enums;
using CommerceCore.Domain.Catalog.ProductTypes.Schema;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
using CommerceCore.Domain.Common.ValueObjects;
using CommerceCore.Domain.Common.ValueObjects.Localization;
using CommerceCore.Modules.Catalog.Application.Common.Abstractions.Persistence;
using CommerceCore.Persistence.IntegrationTests.Infrastructure;
using CommerceCore.Platform.Contracts;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceCore.Persistence.IntegrationTests.Products;

[Collection(nameof(PostgreSqlCollection))]
public sealed class ActivateProductIntegrationTests(
    PostgreSqlFixture fixture)
{
    private static readonly AttributeSpec RamGbAttribute = new(
        "ram_gb",
        AttributeDataType.Integer,
        AttributeScope.ProductSpecification,
        IsRequired: true,
        MinimumValue: 4,
        MaximumValue: 256);

    [Fact]
    public async Task Handle_WithValidSpecifications_ActivatesAndRefreshesSchemaVersion()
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

        CatalogSeed seed = new(scope.ServiceProvider);

        SeededProductType productType = await seed.SeedProductTypeAsync(
            cancellationToken,
            RamGbAttribute);

        Product product = await SeedProductAsync(
            dbContext,
            tenantId,
            productType.Id,
            hasRamSpecification: true,
            cancellationToken);

        ActivateProductCommandHandler handler = CreateHandler(
            scope.ServiceProvider,
            dbContext);

        ActivateProductResult? result = await handler.Handle(
            new ActivateProductCommand(product.Id.Value),
            cancellationToken);

        Assert.NotNull(result);
        Assert.Equal("Active", result.Status);

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products
            .Include(item => item.Variants)
            .SingleAsync(
                item => item.Id == product.Id,
                cancellationToken);

        Assert.Equal(ProductStatus.Active, persistedProduct.Status);
        Assert.Equal(
            productType.EffectiveSchemaVersion,
            persistedProduct.ValidatedAgainstVersion);
    }

    [Fact]
    public async Task Handle_WhenRequiredSpecificationIsMissing_ThrowsValidationException()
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

        CatalogSeed seed = new(scope.ServiceProvider);

        SeededProductType productType = await seed.SeedProductTypeAsync(
            cancellationToken,
            RamGbAttribute);

        Product product = await SeedProductAsync(
            dbContext,
            tenantId,
            productType.Id,
            hasRamSpecification: false,
            cancellationToken);

        ActivateProductCommandHandler handler = CreateHandler(
            scope.ServiceProvider,
            dbContext);

        ValidationException exception = await Assert.ThrowsAsync<
            ValidationException>(() => handler.Handle(
                new ActivateProductCommand(product.Id.Value),
                cancellationToken).AsTask());

        Assert.Contains(
            exception.Errors,
            error => error.ErrorCode ==
                "catalog_schema.required_attribute_missing");

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products.SingleAsync(
            item => item.Id == product.Id,
            cancellationToken);

        Assert.Equal(ProductStatus.Draft, persistedProduct.Status);
        Assert.Equal(0, persistedProduct.ValidatedAgainstVersion);
    }

    private static ActivateProductCommandHandler CreateHandler(
        IServiceProvider serviceProvider,
        CommerceCoreDbContext dbContext)
    {
        return new ActivateProductCommandHandler(
            dbContext,
            serviceProvider.GetRequiredService<
                IProductTypeEffectiveSchemaReader>(),
            serviceProvider.GetRequiredService<
                ICatalogSchemaValidator>());
    }

    private static async Task<Product> SeedProductAsync(
        CommerceCoreDbContext dbContext,
        TenantId tenantId,
        ProductTypeId productTypeId,
        bool hasRamSpecification,
        CancellationToken cancellationToken)
    {
        LanguageCode language = LanguageCode.Create("en");

        LocalizedText name = LocalizedText.Create(
            language,
            [
                new KeyValuePair<LanguageCode, string>(
                    language,
                    "Activation test product")
            ]);

        Product product = Product.Create(
            tenantId,
            name,
            Money.Create(100m, "USD"),
            productTypeId,
            new DateTimeOffset(
                2026, 8, 22, 10, 0, 0, TimeSpan.Zero));

        if (hasRamSpecification)
        {
            // Older than the seeded schema, which took at least three revisions.
            product.ApplyValidatedSpecifications(
                AttributeValueBag.Empty.With(
                    AttributeKey.Create("ram_gb"),
                    AttributeValue.Integer.Create(16)),
                effectiveSchemaVersion: 1);
        }

        ProductVariant variant = product.AddVariant(
            VariantSku.Create($"activation-variant-{Guid.NewGuid():N}"),
            Money.Create(100m, "USD"),
            AttributeValueBag.Empty,
            isDefault: true);

        product.ActivateVariant(variant.Id);

        dbContext.Products.Add(product);

        await dbContext.SaveChangesAsync(cancellationToken);

        return product;
    }
}