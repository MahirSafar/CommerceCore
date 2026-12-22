using CommerceCore.Application.Catalog.Products.Commands.ChangeProductPrice;
using CommerceCore.Domain.Catalog.Products;
using CommerceCore.Domain.Catalog.ProductTypes;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
using CommerceCore.Domain.Common.ValueObjects;
using CommerceCore.Domain.Common.ValueObjects.Localization;
using CommerceCore.Persistence.IntegrationTests.Infrastructure;
using CommerceCore.Platform.Contracts;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceCore.Persistence.IntegrationTests.Products;

[Collection(nameof(PostgreSqlCollection))]
public sealed class ChangeProductPriceIntegrationTests(
    PostgreSqlFixture fixture)
{
    [Fact]
    public async Task Send_WhenPriceChanges_UpdatesPriceAndAuditFields()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        TenantId tenantId = await fixture.CreateTenantAsync(cancellationToken);
        var tenantContext = fixture.Services.GetRequiredService<TestTenantContext>();
        tenantContext.SetTenant(tenantId);

        await using var scope = fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        Product product = await SeedProductAsync(dbContext, tenantId, cancellationToken);

        ISender sender = scope.ServiceProvider.GetRequiredService<ISender>();

        ChangeProductPriceResult? result = await sender.Send(
            new ChangeProductPriceCommand(
                product.Id.Value,
                169.99m,
                "USD"),
            cancellationToken);

        Assert.NotNull(result);
        Assert.Equal(product.Id.Value, result.ProductId);
        Assert.Equal(169.99m, result.PriceAmount);
        Assert.Equal("USD", result.Currency);
        Assert.Equal("Draft", result.Status);

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products
            .SingleAsync(
                entity => entity.Id == product.Id,
                cancellationToken);

        Assert.Equal(169.99m, persistedProduct.Price.Amount);
        Assert.Equal("USD", persistedProduct.Price.Currency);
        Assert.Equal(PostgreSqlFixture.FixedNow, persistedProduct.UpdatedAtUtc);
        Assert.Equal("integration-test", persistedProduct.UpdatedBy);
    }

    [Fact]
    public async Task Send_WithNegativePrice_ThrowsValidationExceptionAndKeepsPrice()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        TenantId tenantId = await fixture.CreateTenantAsync(cancellationToken);
        var tenantContext = fixture.Services.GetRequiredService<TestTenantContext>();
        tenantContext.SetTenant(tenantId);

        await using var scope = fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        Product product = await SeedProductAsync(dbContext, tenantId, cancellationToken);

        ISender sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // Without validation the handler would fail in Money.Create with an
        // ArgumentOutOfRangeException. A ValidationException shows that
        // ValidationBehavior rejected the command before the handler ran.
        ValidationException exception = await Assert.ThrowsAsync<ValidationException>(
            () => sender.Send(
                new ChangeProductPriceCommand(
                    product.Id.Value,
                    -1m,
                    "USD"),
                cancellationToken).AsTask());

        Assert.Contains(
            exception.Errors,
            error => error.PropertyName == nameof(ChangeProductPriceCommand.PriceAmount));

        dbContext.ChangeTracker.Clear();

        Product persistedProduct = await dbContext.Products
            .SingleAsync(
                entity => entity.Id == product.Id,
                cancellationToken);

        Assert.Equal(100m, persistedProduct.Price.Amount);
        Assert.Null(persistedProduct.UpdatedAtUtc);
    }

    private static async Task<Product> SeedProductAsync(
        CommerceCoreDbContext dbContext,
        TenantId tenantId,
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
                    "Price update test product")
            ]);

        Product product = Product.Create(
            tenantId,
            name,
            Money.Create(100m, "USD"),
            productType.Id,
            new DateTimeOffset(2026, 8, 16, 9, 0, 0, TimeSpan.Zero));

        dbContext.Products.Add(product);
        await dbContext.SaveChangesAsync(cancellationToken);

        return product;
    }
}