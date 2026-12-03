using System.Text.Json;
using CommerceCore.Application.Catalog.ProductTypes.Commands.CreateProductType;
using CommerceCore.Application.Catalog.ProductTypes.Commands.DefineAttribute;
using CommerceCore.Domain.Catalog.ProductTypes;
using CommerceCore.Domain.Catalog.ProductTypes.Enums;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
using CommerceCore.Modules.Catalog.Application.Common.Abstractions.Persistence;
using CommerceCore.Persistence.IntegrationTests.Infrastructure;
using CommerceCore.Persistence.ProductTypes;
using CommerceCore.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceCore.Persistence.IntegrationTests.ProductTypes;

[Collection(nameof(PostgreSqlCollection))]
public sealed class DefineAttributeIntegrationTests(
    PostgreSqlFixture fixture)
{
    [Fact]
    public async Task Handle_OnParent_RefreshesChildEffectiveSchema()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        IProductTypeSchemaCoordinator schemaCoordinator = scope.ServiceProvider
            .GetRequiredService<IProductTypeSchemaCoordinator>();

        IAttributeDefinitionRegistry attributeDefinitionRegistry = scope.ServiceProvider
            .GetRequiredService<IAttributeDefinitionRegistry>();

        ITenantContext tenantContext = scope.ServiceProvider
            .GetRequiredService<ITenantContext>();

        CreateProductTypeCommandHandler createProductTypeHandler = new(
            dbContext,
            schemaCoordinator,
            tenantContext);

        CreateProductTypeResult rootResult = await createProductTypeHandler.Handle(
            new CreateProductTypeCommand(
                $"electronics_{Guid.NewGuid():N}",
                ParentProductTypeId: null,
                IsAssignable: false),
            cancellationToken);

        CreateProductTypeResult childResult = await createProductTypeHandler.Handle(
            new CreateProductTypeCommand(
                $"laptop_{Guid.NewGuid():N}",
                rootResult.ProductTypeId,
                IsAssignable: true),
            cancellationToken);

        dbContext.ChangeTracker.Clear();

        ProductType rootBeforeChange = await dbContext.ProductTypes.SingleAsync(
            item => item.Id == ProductTypeId.From(rootResult.ProductTypeId),
            cancellationToken);

        ProductType childBeforeChange = await dbContext.ProductTypes.SingleAsync(
            item => item.Id == ProductTypeId.From(childResult.ProductTypeId),
            cancellationToken);

        long rootPreviousVersion = rootBeforeChange.OwnSchemaVersion;
        long childPreviousVersion = childBeforeChange.OwnSchemaVersion;

        ProductTypeEffectiveSchema childEffectiveSchemaBefore = await dbContext
            .Set<ProductTypeEffectiveSchema>()
            .SingleAsync(
                item => item.ProductTypeId == childBeforeChange.Id,
                cancellationToken);

        DefineAttributeCommandHandler defineAttributeHandler = new(
            dbContext,
            schemaCoordinator,
            attributeDefinitionRegistry);

        DefineAttributeResult result = await defineAttributeHandler.Handle(
            new DefineAttributeCommand(
                rootResult.ProductTypeId,
                Key: "ram_gb",
                DataType: AttributeDataType.Integer,
                Scope: AttributeScope.ProductSpecification,
                IsRequired: false,
                DisplayOrder: 0,
                MinimumValue: 4,
                MaximumValue: 256,
                MinimumLength: null,
                MaximumLength: null,
                MeasurementUnitFamily: null),
            cancellationToken);

        dbContext.ChangeTracker.Clear();

        ProductType rootAfterChange = await dbContext.ProductTypes.SingleAsync(
            item => item.Id == ProductTypeId.From(rootResult.ProductTypeId),
            cancellationToken);

        ProductType childAfterChange = await dbContext.ProductTypes.SingleAsync(
            item => item.Id == ProductTypeId.From(childResult.ProductTypeId),
            cancellationToken);

        ProductTypeEffectiveSchema childEffectiveSchema = await dbContext
            .Set<ProductTypeEffectiveSchema>()
            .SingleAsync(
                item => item.ProductTypeId == childAfterChange.Id,
                cancellationToken);

        Assert.NotEqual(Guid.Empty, result.AttributeDefinitionId);

        Assert.True(rootAfterChange.OwnSchemaVersion > rootPreviousVersion);
        Assert.Equal(
            rootPreviousVersion + 1,
            rootAfterChange.OwnSchemaVersion);

        Assert.Equal(
            childPreviousVersion,
            childAfterChange.OwnSchemaVersion);

        Assert.True(childEffectiveSchema.EffectiveSchemaVersion > 0);
        Assert.True(
            childEffectiveSchema.EffectiveSchemaVersion >
            childEffectiveSchemaBefore.EffectiveSchemaVersion);

        ProductTypeEffectiveSchema rootEffectiveSchema = await dbContext
            .Set<ProductTypeEffectiveSchema>()
            .SingleAsync(
                item => item.ProductTypeId == rootAfterChange.Id,
                cancellationToken);

        Assert.Equal(
            rootEffectiveSchema.EffectiveSchemaVersion,
            childEffectiveSchema.EffectiveSchemaVersion);

        using JsonDocument document = JsonDocument.Parse(childEffectiveSchema.Schema);

        JsonElement attributes = document.RootElement.GetProperty("attributes");

        Assert.Equal(JsonValueKind.Array, attributes.ValueKind);

        JsonElement attribute = Assert.Single(attributes.EnumerateArray());

        Assert.Equal(result.AttributeDefinitionId.ToString(), attribute.GetProperty("id").GetString());
        Assert.Equal("ram_gb", attribute.GetProperty("key").GetString());
        Assert.Equal("Integer", attribute.GetProperty("dataType").GetString());
        Assert.Equal(
            "ProductSpecification",
            attribute.GetProperty("scope").GetString());

        Assert.False(attribute.GetProperty("isRequired").GetBoolean());
        Assert.Equal(0, attribute.GetProperty("displayOrder").GetInt32());
        Assert.Equal(4, attribute.GetProperty("minimumValue").GetDecimal());
        Assert.Equal(256, attribute.GetProperty("maximumValue").GetDecimal());
    }

    [Fact]
    public async Task Handle_OnRoot_RecompilesGrandchildrenAndLeavesOtherTreesUntouched()
    {
        const string rootCode = "electronics";
        const string midCode = "computers";
        const string leafCode = "laptops";
        const string siblingLeafCode = "desktops";

        // Starts with the root's code, so matching on path text would include it.
        const string otherRootCode = "electronics_outlet";

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        TenantId tenantId = await fixture.CreateTenantAsync(cancellationToken);

        fixture.Services.GetRequiredService<TestTenantContext>()
            .SetTenant(tenantId);

        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();

        CommerceCoreDbContext dbContext = scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>();

        CatalogSeed seed = new(scope.ServiceProvider);

        ProductTypeId rootId = await seed.CreateProductTypeAsync(
            rootCode,
            parentId: null,
            cancellationToken);

        ProductTypeId midId = await seed.CreateProductTypeAsync(
            midCode,
            rootId,
            cancellationToken);

        await seed.CreateProductTypeAsync(leafCode, midId, cancellationToken);
        await seed.CreateProductTypeAsync(siblingLeafCode, midId, cancellationToken);
        await seed.CreateProductTypeAsync(otherRootCode, parentId: null, cancellationToken);

        Dictionary<string, SchemaState> before =
            await LoadSchemaStatesAsync(dbContext, cancellationToken);

        DefineAttributeCommandHandler handler = ActivatorUtilities
            .CreateInstance<DefineAttributeCommandHandler>(scope.ServiceProvider);

        DefineAttributeResult result = await handler.Handle(
            new DefineAttributeCommand(
                rootId.Value,
                Key: "ram_gb",
                DataType: AttributeDataType.Integer,
                Scope: AttributeScope.ProductSpecification,
                IsRequired: false,
                DisplayOrder: 0,
                MinimumValue: 4,
                MaximumValue: 256,
                MinimumLength: null,
                MaximumLength: null,
                MeasurementUnitFamily: null),
            cancellationToken);

        Dictionary<string, SchemaState> after =
            await LoadSchemaStatesAsync(dbContext, cancellationToken);

        string[] treeCodes = [rootCode, midCode, leafCode, siblingLeafCode];

        Assert.Equal(
            treeCodes.Order(),
            after.Keys
                .Where(code =>
                    after[code].EffectiveVersion != before[code].EffectiveVersion)
                .Order());

        long newVersion = after[rootCode].EffectiveVersion;

        Assert.True(
            newVersion > before.Values.Max(state => state.EffectiveVersion));

        Assert.All(
            treeCodes,
            code =>
            {
                Assert.Equal(newVersion, after[code].EffectiveVersion);
                Assert.Equal(
                    result.AttributeDefinitionId,
                    Assert.Single(ReadAttributeIds(after[code].Schema)));
            });

        Assert.Equal(before[otherRootCode], after[otherRootCode]);

        Assert.Equal(
            [rootCode],
            after.Keys.Where(code =>
                after[code].OwnVersion != before[code].OwnVersion));

        Assert.Equal(
            before[rootCode].OwnVersion + 1,
            after[rootCode].OwnVersion);
    }

    private static Task<Dictionary<string, SchemaState>> LoadSchemaStatesAsync(
        CommerceCoreDbContext dbContext,
        CancellationToken cancellationToken) =>
        dbContext.ProductTypes
            .AsNoTracking()
            .Join(
                dbContext.ProductTypeEffectiveSchemas,
                productType => productType.Id,
                schema => schema.ProductTypeId,
                (productType, schema) => new
                {
                    ProductType = productType,
                    EffectiveSchema = schema
                })
            .ToDictionaryAsync(
                row => row.ProductType.Code.Value,
                row => new SchemaState(
                    row.ProductType.OwnSchemaVersion,
                    row.EffectiveSchema.EffectiveSchemaVersion,
                    row.EffectiveSchema.Schema,
                    row.EffectiveSchema.UpdatedAtUtc),
                cancellationToken);

    private static Guid[] ReadAttributeIds(string schema)
    {
        using JsonDocument document = JsonDocument.Parse(schema);

        return [.. document.RootElement
            .GetProperty("attributes")
            .EnumerateArray()
            .Select(attribute => attribute.GetProperty("id").GetGuid())];
    }

    private sealed record SchemaState(
        long OwnVersion,
        long EffectiveVersion,
        string Schema,
        DateTimeOffset UpdatedAtUtc);
}