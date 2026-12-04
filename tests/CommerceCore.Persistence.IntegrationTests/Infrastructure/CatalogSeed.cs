using CommerceCore.Application.Catalog.Products.Commands.CreateProduct;
using CommerceCore.Application.Catalog.ProductTypes.Commands.AddAttributeOption;
using CommerceCore.Application.Catalog.ProductTypes.Commands.CreateProductType;
using CommerceCore.Application.Catalog.ProductTypes.Commands.DefineAttribute;
using CommerceCore.Domain.Catalog.Products.ValueObjects;
using CommerceCore.Domain.Catalog.ProductTypes;
using CommerceCore.Domain.Catalog.ProductTypes.Enums;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
using CommerceCore.Modules.Catalog.Application.Common.Abstractions.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceCore.Persistence.IntegrationTests.Infrastructure;

// Creates catalog data through the real command handlers, so that a test starts
// from the rows and compiled schemas that production code writes.
internal sealed class CatalogSeed(IServiceProvider services)
{
    public async Task<ProductTypeId> CreateProductTypeAsync(
        string code,
        ProductTypeId? parentId,
        CancellationToken cancellationToken)
    {
        CreateProductTypeCommandHandler handler = ActivatorUtilities
            .CreateInstance<CreateProductTypeCommandHandler>(services);

        CreateProductTypeResult result = await handler.Handle(
            new CreateProductTypeCommand(
                code,
                parentId?.Value,
                IsAssignable: true),
            cancellationToken);

        return ProductTypeId.From(result.ProductTypeId);
    }

    public async Task<AttributeDefinitionId> DefineAttributeAsync(
        ProductTypeId productTypeId,
        string key,
        AttributeDataType dataType,
        AttributeScope scope,
        int displayOrder,
        CancellationToken cancellationToken,
        bool isRequired = false,
        decimal? minimumValue = null,
        decimal? maximumValue = null,
        int? minimumLength = null,
        int? maximumLength = null,
        string? measurementUnitFamily = null)
    {
        DefineAttributeCommandHandler handler = ActivatorUtilities
            .CreateInstance<DefineAttributeCommandHandler>(services);

        DefineAttributeResult result = await handler.Handle(
            new DefineAttributeCommand(
                productTypeId.Value,
                key,
                dataType,
                scope,
                isRequired,
                displayOrder,
                minimumValue,
                maximumValue,
                minimumLength,
                maximumLength,
                measurementUnitFamily),
            cancellationToken);

        return AttributeDefinitionId.From(result.AttributeDefinitionId);
    }

    public async Task<AttributeOptionId> AddAttributeOptionAsync(
        ProductTypeId productTypeId,
        AttributeDefinitionId attributeDefinitionId,
        string code,
        int displayOrder,
        CancellationToken cancellationToken)
    {
        AddAttributeOptionCommandHandler handler = ActivatorUtilities
            .CreateInstance<AddAttributeOptionCommandHandler>(services);

        AddAttributeOptionResult result = await handler.Handle(
            new AddAttributeOptionCommand(
                productTypeId.Value,
                attributeDefinitionId.Value,
                code,
                displayOrder),
            cancellationToken);

        return AttributeOptionId.From(result.AttributeOptionId);
    }

    // For schema changes that the domain allows but no command offers yet.
    public Task ChangeSchemaAsync(
        ProductTypeId productTypeId,
        Action<ProductType> change,
        CancellationToken cancellationToken)
    {
        CommerceCoreDbContext dbContext = services
            .GetRequiredService<CommerceCoreDbContext>();

        IProductTypeSchemaCoordinator schemaCoordinator = services
            .GetRequiredService<IProductTypeSchemaCoordinator>();

        return schemaCoordinator.ExecuteSchemaChangeAsync(
            productTypeId,
            async token =>
            {
                ProductType productType = await dbContext.ProductTypes
                    .Include(item => item.AttributeDefinitions)
                    .ThenInclude(item => item.Options)
                    .SingleAsync(item => item.Id == productTypeId, token);

                change(productType);

                await dbContext.SaveChangesAsync(token);
            },
            cancellationToken);
    }

    public async Task<ProductId> CreateProductAsync(
        ProductTypeId productTypeId,
        CancellationToken cancellationToken)
    {
        CreateProductCommandHandler handler = ActivatorUtilities
            .CreateInstance<CreateProductCommandHandler>(services);

        CreateProductResult result = await handler.Handle(
            new CreateProductCommand(
                productTypeId.Value,
                DefaultLanguage: "en",
                NameTranslations: new Dictionary<string, string>
                {
                    ["en"] = "Seeded product"
                },
                PriceAmount: 100m,
                Currency: "USD"),
            cancellationToken);

        return ProductId.From(result.ProductId);
    }
}