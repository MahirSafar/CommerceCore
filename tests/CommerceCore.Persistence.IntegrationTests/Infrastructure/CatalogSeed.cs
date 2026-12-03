using CommerceCore.Application.Catalog.ProductTypes.Commands.CreateProductType;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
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
}