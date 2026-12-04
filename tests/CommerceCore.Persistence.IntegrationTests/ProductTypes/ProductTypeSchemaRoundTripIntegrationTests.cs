using CommerceCore.Application.Catalog.Products.Commands.SetProductSpecifications;
using CommerceCore.Domain.Catalog.Attributes.ValueObjects;
using CommerceCore.Domain.Catalog.Products;
using CommerceCore.Domain.Catalog.Products.ValueObjects;
using CommerceCore.Domain.Catalog.ProductTypes.Enums;
using CommerceCore.Domain.Catalog.ProductTypes.Schema;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
using CommerceCore.Modules.Catalog.Application.Common.Abstractions.Persistence;
using CommerceCore.Persistence.IntegrationTests.Infrastructure;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceCore.Persistence.IntegrationTests.ProductTypes;

// The coordinator's SQL writes the compiled schema and the reader parses it.
// These tests run both, so that the two cannot drift apart unnoticed.
[Collection(nameof(PostgreSqlCollection))]
public sealed class ProductTypeSchemaRoundTripIntegrationTests(
    PostgreSqlFixture fixture)
{
    private static readonly AttributeKey WeightKey = AttributeKey.Create("weight");
    private static readonly AttributeKey ModelNameKey = AttributeKey.Create("model_name");
    private static readonly AttributeKey ColorKey = AttributeKey.Create("color");

    [Fact]
    public async Task GetAsync_AfterSchemaCommandsOnParent_ReturnsEveryInheritedProperty()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();

        ProductTypeId laptopsId = await SeedLaptopsAsync(
            new CatalogSeed(scope.ServiceProvider),
            cancellationToken);

        EffectiveProductTypeSchema schema = await ReadSchemaAsync(
            scope.ServiceProvider,
            laptopsId,
            cancellationToken);

        Assert.Equal(3, schema.Attributes.Count);

        // Checks all three even when one fails, so that a failure shows every
        // property that drifted.
        Assert.Multiple(
            () => AssertAttribute(
                new EffectiveAttributeDefinition(
                    WeightKey,
                    AttributeDataType.Measurement,
                    AttributeScope.ProductSpecification,
                    IsRequired: false,
                    AttributeEnforcementStatus.Enforced,
                    IsDeprecated: false,
                    MinimumLength: null,
                    MaximumLength: null,
                    MinimumValue: 250.5m,
                    MaximumValue: 5000m,
                    MeasurementUnitFamily.Create("mass"),
                    Options: []),
                schema.Attributes[0]),
            () => AssertAttribute(
                new EffectiveAttributeDefinition(
                    ModelNameKey,
                    AttributeDataType.Text,
                    AttributeScope.ProductSpecification,
                    IsRequired: true,
                    AttributeEnforcementStatus.Draft,
                    IsDeprecated: false,
                    MinimumLength: 3,
                    MaximumLength: 40,
                    MinimumValue: null,
                    MaximumValue: null,
                    MeasurementUnitFamily: null,
                    Options: []),
                schema.Attributes[1]),
            () => AssertAttribute(
                new EffectiveAttributeDefinition(
                    ColorKey,
                    AttributeDataType.SingleSelect,
                    AttributeScope.VariantOption,
                    IsRequired: false,
                    AttributeEnforcementStatus.Enforced,
                    IsDeprecated: true,
                    MinimumLength: null,
                    MaximumLength: null,
                    MinimumValue: null,
                    MaximumValue: null,
                    MeasurementUnitFamily: null,
                    Options:
                    [
                        new EffectiveAttributeOption(
                            AttributeOptionCode.Create("space-black"),
                            IsDeprecated: false),
                        new EffectiveAttributeOption(
                            AttributeOptionCode.Create("silver"),
                            IsDeprecated: true)
                    ]),
                schema.Attributes[2]));
    }

    [Fact]
    public async Task SetProductSpecifications_WithInheritedMeasurementInRange_PersistsCanonicalValue()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();

        CatalogSeed seed = new(scope.ServiceProvider);

        ProductTypeId laptopsId = await SeedLaptopsAsync(seed, cancellationToken);
        ProductId productId = await seed.CreateProductAsync(laptopsId, cancellationToken);

        EffectiveProductTypeSchema schema = await ReadSchemaAsync(
            scope.ServiceProvider,
            laptopsId,
            cancellationToken);

        // model_name is required but still Draft, so it may be left out.
        SetProductSpecificationsResult result = await SetSpecificationsAsync(
            scope.ServiceProvider,
            productId,
            new Dictionary<AttributeKey, ProductSpecificationInputValue>
            {
                [WeightKey] = new ProductSpecificationInputValue.Measurement(1.5m, "kg")
            },
            cancellationToken);

        Assert.True(result.Changed);
        Assert.Equal(schema.EffectiveSchemaVersion, result.ValidatedAgainstVersion);

        Product product = await ReloadProductAsync(
            scope.ServiceProvider,
            productId,
            cancellationToken);

        Assert.Equal(schema.EffectiveSchemaVersion, product.ValidatedAgainstVersion);
        Assert.Equal(
            AttributeValueBag.Empty.With(
                WeightKey,
                AttributeValue.Measurement.Create(1.5m, "kg", 1500m, "g")),
            product.Specifications);
    }

    [Fact]
    public async Task SetProductSpecifications_WithValuesOutsideInheritedSchema_ReportsEveryViolation()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();

        CatalogSeed seed = new(scope.ServiceProvider);

        ProductTypeId laptopsId = await SeedLaptopsAsync(seed, cancellationToken);
        ProductId productId = await seed.CreateProductAsync(laptopsId, cancellationToken);

        ValidationException exception = await Assert.ThrowsAsync<ValidationException>(
            () => SetSpecificationsAsync(
                scope.ServiceProvider,
                productId,
                new Dictionary<AttributeKey, ProductSpecificationInputValue>
                {
                    [WeightKey] = new ProductSpecificationInputValue.Measurement(10m, "kg"),
                    [ModelNameKey] = new ProductSpecificationInputValue.Typed(
                        AttributeValue.Text.Create("X")),
                    [ColorKey] = new ProductSpecificationInputValue.Typed(
                        AttributeValue.SingleSelect.Create("space-black"))
                },
                cancellationToken));

        Assert.Equal(
            [
                ("specifications.color", "catalog_schema.invalid_scope"),
                ("specifications.model_name", "catalog_schema.minimum_length"),
                ("specifications.weight", "catalog_schema.maximum_value")
            ],
            exception.Errors
                .Select(error => (error.PropertyName, error.ErrorCode))
                .OrderBy(error => error.PropertyName, StringComparer.Ordinal));

        Product product = await ReloadProductAsync(
            scope.ServiceProvider,
            productId,
            cancellationToken);

        Assert.Empty(product.Specifications.Values);
        Assert.Equal(0, product.ValidatedAgainstVersion);
    }

    // The child exists before any attribute, so it receives each one through a
    // recompile. Display order is the reverse of creation and alphabetical order.
    private static async Task<ProductTypeId> SeedLaptopsAsync(
        CatalogSeed seed,
        CancellationToken cancellationToken)
    {
        ProductTypeId electronicsId = await seed.CreateProductTypeAsync(
            $"electronics_{Guid.NewGuid():N}",
            parentId: null,
            cancellationToken);

        ProductTypeId laptopsId = await seed.CreateProductTypeAsync(
            $"laptops_{Guid.NewGuid():N}",
            electronicsId,
            cancellationToken);

        AttributeDefinitionId colorId = await seed.DefineAttributeAsync(
            electronicsId,
            ColorKey.Value,
            AttributeDataType.SingleSelect,
            AttributeScope.VariantOption,
            displayOrder: 2,
            cancellationToken);

        AttributeOptionId silverId = await seed.AddAttributeOptionAsync(
            electronicsId,
            colorId,
            "silver",
            displayOrder: 1,
            cancellationToken);

        await seed.AddAttributeOptionAsync(
            electronicsId,
            colorId,
            "space-black",
            displayOrder: 0,
            cancellationToken);

        await seed.ChangeSchemaAsync(
            electronicsId,
            electronics =>
            {
                electronics.DeprecateAttributeOption(colorId, silverId);
                electronics.DeprecateAttribute(colorId);
            },
            cancellationToken);

        await seed.DefineAttributeAsync(
            electronicsId,
            ModelNameKey.Value,
            AttributeDataType.Text,
            AttributeScope.ProductSpecification,
            displayOrder: 1,
            cancellationToken,
            isRequired: true,
            minimumLength: 3,
            maximumLength: 40);

        await seed.DefineAttributeAsync(
            electronicsId,
            WeightKey.Value,
            AttributeDataType.Measurement,
            AttributeScope.ProductSpecification,
            displayOrder: 0,
            cancellationToken,
            minimumValue: 250.5m,
            maximumValue: 5000m,
            measurementUnitFamily: "mass");

        return laptopsId;
    }

    private static async Task<EffectiveProductTypeSchema> ReadSchemaAsync(
        IServiceProvider services,
        ProductTypeId productTypeId,
        CancellationToken cancellationToken)
    {
        EffectiveProductTypeSchema? schema = await services
            .GetRequiredService<IProductTypeEffectiveSchemaReader>()
            .GetAsync(productTypeId, cancellationToken);

        Assert.NotNull(schema);

        return schema;
    }

    private static Task<SetProductSpecificationsResult> SetSpecificationsAsync(
        IServiceProvider services,
        ProductId productId,
        Dictionary<AttributeKey, ProductSpecificationInputValue> values,
        CancellationToken cancellationToken) =>
        ActivatorUtilities
            .CreateInstance<SetProductSpecificationsCommandHandler>(services)
            .Handle(
                new SetProductSpecificationsCommand(
                    productId.Value,
                    new ProductSpecificationsInput(values)),
                cancellationToken)
            .AsTask();

    private static Task<Product> ReloadProductAsync(
        IServiceProvider services,
        ProductId productId,
        CancellationToken cancellationToken) =>
        services
            .GetRequiredService<CommerceCoreDbContext>()
            .Products
            .AsNoTracking()
            .SingleAsync(item => item.Id == productId, cancellationToken);

    // Record equality compares Options by reference, so they are compared first
    // and then replaced. A property added to the record is compared as well.
    private static void AssertAttribute(
        EffectiveAttributeDefinition expected,
        EffectiveAttributeDefinition actual)
    {
        Assert.Equal(expected.Options, actual.Options);
        Assert.Equal(expected, actual with { Options = expected.Options });
    }
}