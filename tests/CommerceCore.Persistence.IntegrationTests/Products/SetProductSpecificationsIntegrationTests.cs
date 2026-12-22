using CommerceCore.Application.Catalog.Products.Commands.SetProductSpecifications;
using CommerceCore.Domain.Catalog.Attributes.ValueObjects;
using CommerceCore.Domain.Catalog.Products;
using CommerceCore.Domain.Catalog.Products.Enums;
using CommerceCore.Domain.Catalog.Products.ValueObjects;
using CommerceCore.Domain.Catalog.ProductTypes.Enums;
using CommerceCore.Domain.Catalog.ProductTypes.Schema;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
using CommerceCore.Modules.Catalog.Application.Common.Abstractions.Persistence;
using CommerceCore.Persistence.IntegrationTests.Infrastructure;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceCore.Persistence.IntegrationTests.Products;

[Collection(nameof(PostgreSqlCollection))]
public sealed class SetProductSpecificationsIntegrationTests(
    PostgreSqlFixture fixture)
{
    private static readonly AttributeSpec RamGbAttribute = new(
        "ram_gb",
        AttributeDataType.Integer,
        AttributeScope.ProductSpecification,
        MinimumValue: 4,
        MaximumValue: 256);

    private static readonly AttributeSpec WeightAttribute = new(
        "weight",
        AttributeDataType.Measurement,
        AttributeScope.ProductSpecification,
        MinimumValue: 100,
        MaximumValue: 10000,
        MeasurementUnitFamily: "mass");

    [Fact]
    public async Task Handle_WithValidSpecifications_PersistsJsonbAndSchemaVersion()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        CatalogSeed seed = new(scope.ServiceProvider);

        SeededProductType productType = await seed.SeedProductTypeAsync(
            cancellationToken,
            RamGbAttribute);

        ProductId productId = await seed.CreateProductAsync(
            productType.Id,
            cancellationToken);

        IProductTypeEffectiveSchemaReader schemaReader =
            scope.ServiceProvider.GetRequiredService<
                IProductTypeEffectiveSchemaReader>();

        ICatalogSchemaValidator schemaValidator =
            scope.ServiceProvider.GetRequiredService<
                ICatalogSchemaValidator>();

        SetProductSpecificationsCommandHandler handler = new(
            dbContext,
            schemaReader,
            schemaValidator);

        AttributeValueBag specifications = AttributeValueBag.Empty.With(
            AttributeKey.Create("ram_gb"),
            AttributeValue.Integer.Create(16));

        SetProductSpecificationsResult result = await handler.Handle(
            new SetProductSpecificationsCommand(
                productId.Value,
                specifications),
            cancellationToken);

        Assert.True(result.Changed);
        Assert.Equal(productId.Value, result.ProductId);
        Assert.Equal(
            productType.EffectiveSchemaVersion,
            result.ValidatedAgainstVersion);

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products.SingleAsync(
            item => item.Id == productId,
            cancellationToken);

        Assert.Equal(
            productType.EffectiveSchemaVersion,
            persistedProduct.ValidatedAgainstVersion);

        Assert.True(
            persistedProduct.Specifications.TryGetValue(
                AttributeKey.Create("ram_gb"),
                out AttributeValue? value));

        AttributeValue.Integer ram = Assert.IsType<AttributeValue.Integer>(
            value);

        Assert.Equal(16, ram.Value);
    }

    [Fact]
    public async Task Handle_WithMassMeasurement_NormalizesAndPersistsCanonicalValue()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        CatalogSeed seed = new(scope.ServiceProvider);

        SeededProductType productType = await seed.SeedProductTypeAsync(
            cancellationToken,
            WeightAttribute);

        ProductId productId = await seed.CreateProductAsync(
            productType.Id,
            cancellationToken);

        IProductTypeEffectiveSchemaReader schemaReader =
            scope.ServiceProvider.GetRequiredService<
                IProductTypeEffectiveSchemaReader>();

        ICatalogSchemaValidator schemaValidator =
            scope.ServiceProvider.GetRequiredService<
                ICatalogSchemaValidator>();

        SetProductSpecificationsCommandHandler handler = new(
            dbContext,
            schemaReader,
            schemaValidator);

        ProductSpecificationsInput specifications = new(
            new Dictionary<AttributeKey, ProductSpecificationInputValue>
            {
                [AttributeKey.Create("weight")] =
                    new ProductSpecificationInputValue.Measurement(
                        1.5m,
                        "kg")
            });

        SetProductSpecificationsResult result = await handler.Handle(
            new SetProductSpecificationsCommand(
                productId.Value,
                specifications),
            cancellationToken);

        Assert.True(result.Changed);
        Assert.Equal(
            productType.EffectiveSchemaVersion,
            result.ValidatedAgainstVersion);

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products.SingleAsync(
            item => item.Id == productId,
            cancellationToken);

        Assert.True(
            persistedProduct.Specifications.TryGetValue(
                AttributeKey.Create("weight"),
                out AttributeValue? value));

        AttributeValue.Measurement weight = Assert.IsType<
            AttributeValue.Measurement>(value);

        Assert.Equal(1.5m, weight.Value);
        Assert.Equal("kg", weight.Unit);
        Assert.Equal(1500m, weight.CanonicalValue);
        Assert.Equal("g", weight.CanonicalUnit);
    }

    [Fact]
    public async Task Handle_WithUnitOutsideSchemaFamily_ThrowsValidationException()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        CatalogSeed seed = new(scope.ServiceProvider);

        SeededProductType productType = await seed.SeedProductTypeAsync(
            cancellationToken,
            WeightAttribute);

        ProductId productId = await seed.CreateProductAsync(
            productType.Id,
            cancellationToken);

        IProductTypeEffectiveSchemaReader schemaReader =
            scope.ServiceProvider.GetRequiredService<
                IProductTypeEffectiveSchemaReader>();

        ICatalogSchemaValidator schemaValidator =
            scope.ServiceProvider.GetRequiredService<
                ICatalogSchemaValidator>();

        SetProductSpecificationsCommandHandler handler = new(
            dbContext,
            schemaReader,
            schemaValidator);

        ProductSpecificationsInput specifications = new(
            new Dictionary<AttributeKey, ProductSpecificationInputValue>
            {
                [AttributeKey.Create("weight")] =
                    new ProductSpecificationInputValue.Measurement(
                        15m,
                        "cm")
            });

        ValidationException exception = await Assert.ThrowsAsync<
            ValidationException>(() => handler.Handle(
                new SetProductSpecificationsCommand(
                    productId.Value,
                    specifications),
                cancellationToken).AsTask());

        Assert.Contains(
            exception.Errors,
            error => error.ErrorCode ==
                "catalog_schema.measurement_unit_not_supported");

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products.SingleAsync(
            item => item.Id == productId,
            cancellationToken);

        Assert.Empty(persistedProduct.Specifications.Values);
        Assert.Equal(0, persistedProduct.ValidatedAgainstVersion);
    }

    [Fact]
    public async Task Handle_WithInvalidSpecifications_ThrowsValidationException()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        CatalogSeed seed = new(scope.ServiceProvider);

        SeededProductType productType = await seed.SeedProductTypeAsync(
            cancellationToken,
            RamGbAttribute);

        ProductId productId = await seed.CreateProductAsync(
            productType.Id,
            cancellationToken);

        IProductTypeEffectiveSchemaReader schemaReader =
            scope.ServiceProvider.GetRequiredService<
                IProductTypeEffectiveSchemaReader>();

        ICatalogSchemaValidator schemaValidator =
            scope.ServiceProvider.GetRequiredService<
                ICatalogSchemaValidator>();

        SetProductSpecificationsCommandHandler handler = new(
            dbContext,
            schemaReader,
            schemaValidator);

        ValidationException exception = await Assert.ThrowsAsync<
            ValidationException>(() => handler.Handle(
                new SetProductSpecificationsCommand(
                    productId.Value,
                    AttributeValueBag.Empty.With(
                        AttributeKey.Create("ram_gb"),
                        AttributeValue.Text.Create("sixteen"))),
                cancellationToken).AsTask());

        Assert.Contains(
            exception.Errors,
            error => error.ErrorCode ==
                "catalog_schema.attribute_type_mismatch");

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products.SingleAsync(
            item => item.Id == productId,
            cancellationToken);

        Assert.Empty(persistedProduct.Specifications.Values);
        Assert.Equal(0, persistedProduct.ValidatedAgainstVersion);
    }
}