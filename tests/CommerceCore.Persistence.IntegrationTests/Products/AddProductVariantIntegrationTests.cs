using CommerceCore.Application.Catalog.Products.Commands.ActivateProductVariant;
using CommerceCore.Application.Catalog.Products.Commands.AddProductVariant;
using CommerceCore.Application.Catalog.Products.Commands.DeactivateProductVariant;
using CommerceCore.Application.Catalog.Products.Commands.SetProductDefaultVariant;
using CommerceCore.Application.Catalog.Products.Queries.GetProductVariants;
using CommerceCore.Domain.Catalog.Attributes.ValueObjects;
using CommerceCore.Domain.Catalog.Products;
using CommerceCore.Domain.Catalog.Products.Enums;
using CommerceCore.Domain.Catalog.Products.Exceptions;
using CommerceCore.Domain.Catalog.Products.ValueObjects;
using CommerceCore.Domain.Catalog.ProductTypes.Enums;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
using CommerceCore.Persistence.IntegrationTests.Infrastructure;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceCore.Persistence.IntegrationTests.Products;

[Collection(nameof(PostgreSqlCollection))]
public sealed class AddProductVariantIntegrationTests(
    PostgreSqlFixture fixture)
{
    private static readonly AttributeSpec ColorAttribute = new(
        "color",
        AttributeDataType.SingleSelect,
        AttributeScope.VariantOption,
        IsRequired: true,
        OptionCodes: ["space-black", "silver"]);

    [Fact]
    public async Task Send_WithValidVariantOptions_PersistsVariant()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        ProductId productId = await SeedProductAsync(
            scope.ServiceProvider,
            cancellationToken);

        ISender sender = scope.ServiceProvider.GetRequiredService<ISender>();

        AddProductVariantResult result = await sender.Send(
            new AddProductVariantCommand(
                productId.Value,
                $"laptop-black-{Guid.NewGuid():N}",
                1299.99m,
                "USD",
                Options("space-black"),
                IsDefault: true),
            cancellationToken);

        Assert.Equal(productId.Value, result.ProductId);
        Assert.Equal("Draft", result.Status);
        Assert.True(result.IsDefault);

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products
            .Include(item => item.Variants)
            .SingleAsync(
                item => item.Id == productId,
                cancellationToken);

        ProductVariant variant = Assert.Single(persistedProduct.Variants);

        Assert.Equal(result.ProductVariantId, variant.Id.Value);
        Assert.Equal(result.Sku, variant.Sku.Value);
        Assert.Equal(1299.99m, variant.Price.Amount);
        Assert.Equal("USD", variant.Price.Currency);
        Assert.True(variant.IsDefault);
        Assert.Equal("space-black", GetColor(variant));
    }

    [Fact]
    public async Task Handle_WhenRequiredVariantOptionIsMissing_ThrowsValidationException()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        ProductId productId = await SeedProductAsync(
            scope.ServiceProvider,
            cancellationToken);

        AddProductVariantCommandHandler handler = ActivatorUtilities
            .CreateInstance<AddProductVariantCommandHandler>(scope.ServiceProvider);

        ValidationException exception = await Assert.ThrowsAsync<
            ValidationException>(() => handler.Handle(
                new AddProductVariantCommand(
                    productId.Value,
                    $"laptop-no-color-{Guid.NewGuid():N}",
                    1299.99m,
                    "USD",
                    AttributeValueBag.Empty,
                    IsDefault: true),
                cancellationToken).AsTask());

        Assert.Contains(
            exception.Errors,
            error => error.ErrorCode ==
                "catalog_schema.required_attribute_missing");

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products
            .Include(item => item.Variants)
            .SingleAsync(
                item => item.Id == productId,
                cancellationToken);

        Assert.Empty(persistedProduct.Variants);
    }

    [Fact]
    public async Task Send_WithAnotherVariant_MakesItTheOnlyDefaultVariant()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        ProductId productId = await SeedProductAsync(
            scope.ServiceProvider,
            cancellationToken);

        AddProductVariantCommandHandler addHandler = ActivatorUtilities
            .CreateInstance<AddProductVariantCommandHandler>(scope.ServiceProvider);

        AddProductVariantResult first = await addHandler.Handle(
            new AddProductVariantCommand(
                productId.Value,
                $"laptop-black-{Guid.NewGuid():N}",
                1299.99m,
                "USD",
                Options("space-black"),
                IsDefault: true),
            cancellationToken);

        AddProductVariantResult second = await addHandler.Handle(
            new AddProductVariantCommand(
                productId.Value,
                $"laptop-silver-{Guid.NewGuid():N}",
                1349.99m,
                "USD",
                Options("silver"),
                IsDefault: false),
            cancellationToken);

        ISender sender = scope.ServiceProvider.GetRequiredService<ISender>();

        SetProductDefaultVariantResult? result = await sender.Send(
            new SetProductDefaultVariantCommand(
                productId.Value,
                second.ProductVariantId),
            cancellationToken);

        Assert.NotNull(result);
        Assert.True(result.DefaultChanged);
        Assert.Equal(productId.Value, result.ProductId);
        Assert.Equal(second.ProductVariantId, result.ProductVariantId);

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products
            .Include(item => item.Variants)
            .SingleAsync(
                item => item.Id == productId,
                cancellationToken);

        ProductVariant firstVariant = persistedProduct.Variants.Single(
            item => item.Id.Value == first.ProductVariantId);

        ProductVariant secondVariant = persistedProduct.Variants.Single(
            item => item.Id.Value == second.ProductVariantId);

        Assert.False(firstVariant.IsDefault);
        Assert.True(secondVariant.IsDefault);
        Assert.Single(persistedProduct.Variants, item => item.IsDefault);
    }

    [Fact]
    public async Task Send_ReturnsProductVariants_WithDefaultVariantFirst()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        ProductId productId = await SeedProductAsync(
            scope.ServiceProvider,
            cancellationToken);

        AddProductVariantCommandHandler addHandler = ActivatorUtilities
            .CreateInstance<AddProductVariantCommandHandler>(scope.ServiceProvider);

        AddProductVariantResult blackVariant =
            await addHandler.Handle(
                new AddProductVariantCommand(
                    productId.Value,
                    $"laptop-black-{Guid.NewGuid():N}",
                    1299.99m,
                    "USD",
                    Options("space-black"),
                    IsDefault: true),
                cancellationToken);

        AddProductVariantResult silverVariant =
            await addHandler.Handle(
                new AddProductVariantCommand(
                    productId.Value,
                    $"laptop-silver-{Guid.NewGuid():N}",
                    1349.99m,
                    "USD",
                    Options("silver"),
                    IsDefault: false),
                cancellationToken);

        ISender sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // The first variant must start as the default, and it also comes first
        // by SKU and by id. Once the second one is the default, only the
        // default-first rule puts it in front.
        await sender.Send(
            new SetProductDefaultVariantCommand(
                productId.Value,
                silverVariant.ProductVariantId),
            cancellationToken);

        GetProductVariantsResult? result = await sender.Send(
            new GetProductVariantsQuery(productId.Value),
            cancellationToken);

        Assert.NotNull(result);
        Assert.Equal(productId.Value, result.ProductId);
        Assert.Equal(2, result.Variants.Count);

        GetProductVariantListItem first = result.Variants[0];
        GetProductVariantListItem second = result.Variants[1];

        Assert.Equal(silverVariant.ProductVariantId, first.ProductVariantId);
        Assert.True(first.IsDefault);
        Assert.Equal("Draft", first.Status);
        Assert.Equal("silver", GetColor(first.Options));

        Assert.Equal(blackVariant.ProductVariantId, second.ProductVariantId);
        Assert.False(second.IsDefault);
        Assert.Equal("Draft", second.Status);
        Assert.Equal("space-black", GetColor(second.Options));
    }

    [Fact]
    public async Task Send_WithValidDraftVariant_ActivatesAndPersistsStatus()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        ProductId productId = await SeedProductAsync(
            scope.ServiceProvider,
            cancellationToken);

        AddProductVariantCommandHandler addHandler = ActivatorUtilities
            .CreateInstance<AddProductVariantCommandHandler>(scope.ServiceProvider);

        AddProductVariantResult added = await addHandler.Handle(
            new AddProductVariantCommand(
                productId.Value,
                $"laptop-black-{Guid.NewGuid():N}",
                1299.99m,
                "USD",
                Options("space-black"),
                IsDefault: true),
            cancellationToken);

        ISender sender = scope.ServiceProvider.GetRequiredService<ISender>();

        ActivateProductVariantResult? result = await sender.Send(
            new ActivateProductVariantCommand(
                productId.Value,
                added.ProductVariantId),
            cancellationToken);

        Assert.NotNull(result);
        Assert.True(result.Activated);
        Assert.Equal("Active", result.Status);

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products
            .Include(item => item.Variants)
            .SingleAsync(
                item => item.Id == productId,
                cancellationToken);

        ProductVariant variant = Assert.Single(persistedProduct.Variants);

        Assert.Equal(ProductVariantStatus.Active, variant.Status);
    }

    [Fact]
    public async Task Send_WhenParentIsNotActive_DeactivatesActiveVariant()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        ProductId productId = await SeedProductAsync(
            scope.ServiceProvider,
            cancellationToken);

        AddProductVariantCommandHandler addHandler = ActivatorUtilities
            .CreateInstance<AddProductVariantCommandHandler>(scope.ServiceProvider);

        AddProductVariantResult added = await addHandler.Handle(
            new AddProductVariantCommand(
                productId.Value,
                $"laptop-black-{Guid.NewGuid():N}",
                1299.99m,
                "USD",
                Options("space-black"),
                IsDefault: true),
            cancellationToken);

        ActivateProductVariantCommandHandler activateHandler = ActivatorUtilities
            .CreateInstance<ActivateProductVariantCommandHandler>(scope.ServiceProvider);

        await activateHandler.Handle(
            new ActivateProductVariantCommand(
                productId.Value,
                added.ProductVariantId),
            cancellationToken);

        ISender sender = scope.ServiceProvider.GetRequiredService<ISender>();

        DeactivateProductVariantResult? result = await sender.Send(
            new DeactivateProductVariantCommand(
                productId.Value,
                added.ProductVariantId),
            cancellationToken);

        Assert.NotNull(result);
        Assert.True(result.Deactivated);
        Assert.Equal("Inactive", result.Status);

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products
            .Include(item => item.Variants)
            .SingleAsync(
                item => item.Id == productId,
                cancellationToken);

        Assert.Equal(ProductStatus.Draft, persistedProduct.Status);
        Assert.Equal(
            ProductVariantStatus.Inactive,
            Assert.Single(persistedProduct.Variants).Status);
    }

    [Fact]
    public async Task Handle_WhenVariantIsActiveDefaultOfActiveProduct_ThrowsDomainException()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope =
            fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        ProductId productId = await SeedProductAsync(
            scope.ServiceProvider,
            cancellationToken);

        AddProductVariantCommandHandler addHandler = ActivatorUtilities
            .CreateInstance<AddProductVariantCommandHandler>(scope.ServiceProvider);

        AddProductVariantResult added = await addHandler.Handle(
            new AddProductVariantCommand(
                productId.Value,
                $"laptop-black-{Guid.NewGuid():N}",
                1299.99m,
                "USD",
                Options("space-black"),
                IsDefault: true),
            cancellationToken);

        ActivateProductVariantCommandHandler activateHandler = ActivatorUtilities
            .CreateInstance<ActivateProductVariantCommandHandler>(scope.ServiceProvider);

        await activateHandler.Handle(
            new ActivateProductVariantCommand(
                productId.Value,
                added.ProductVariantId),
            cancellationToken);

        dbContext.ChangeTracker.Clear();

        Product activeProduct = await dbContext.Products
            .Include(item => item.Variants)
            .SingleAsync(
                item => item.Id == productId,
                cancellationToken);

        activeProduct.Activate();

        await dbContext.SaveChangesAsync(cancellationToken);

        DeactivateProductVariantCommandHandler deactivateHandler = ActivatorUtilities
            .CreateInstance<DeactivateProductVariantCommandHandler>(scope.ServiceProvider);

        ProductDomainException exception = await Assert.ThrowsAsync<
            ProductDomainException>(() =>
                deactivateHandler.Handle(
                    new DeactivateProductVariantCommand(
                        productId.Value,
                        added.ProductVariantId),
                    cancellationToken).AsTask());

        Assert.Equal(
            "product.active_default_variant_cannot_be_deactivated",
            exception.Code);

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products
            .Include(item => item.Variants)
            .SingleAsync(
                item => item.Id == productId,
                cancellationToken);

        Assert.Equal(ProductStatus.Active, persistedProduct.Status);
        Assert.Equal(
            ProductVariantStatus.Active,
            Assert.Single(persistedProduct.Variants).Status);
    }

    private static async Task<ProductId> SeedProductAsync(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        CatalogSeed seed = new(services);

        SeededProductType productType = await seed.SeedProductTypeAsync(
            cancellationToken,
            ColorAttribute);

        return await seed.CreateProductAsync(
            productType.Id,
            cancellationToken);
    }

    private static AttributeValueBag Options(string color) =>
        AttributeValueBag.Empty.With(
            AttributeKey.Create("color"),
            AttributeValue.SingleSelect.Create(color));

    private static string GetColor(ProductVariant variant)
    {
        Assert.True(
            variant.Options.TryGetValue(
                AttributeKey.Create("color"),
                out AttributeValue? value));

        return Assert.IsType<AttributeValue.SingleSelect>(
            value).OptionCode;
    }

    private static string GetColor(AttributeValueBag options)
    {
        Assert.True(
            options.TryGetValue(
                AttributeKey.Create("color"),
                out AttributeValue? value));

        return Assert.IsType<AttributeValue.SingleSelect>(
            value).OptionCode;
    }
}