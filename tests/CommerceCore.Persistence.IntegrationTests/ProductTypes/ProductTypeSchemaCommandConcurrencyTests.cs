using System.Diagnostics;
using CommerceCore.Domain.Catalog.ProductTypes;
using CommerceCore.Domain.Catalog.ProductTypes.Enums;
using CommerceCore.Domain.Catalog.ProductTypes.Exceptions;
using CommerceCore.Domain.Catalog.ProductTypes.Schema;
using CommerceCore.Domain.Catalog.ProductTypes.ValueObjects;
using CommerceCore.Modules.Catalog.Application.Common.Abstractions.Persistence;
using CommerceCore.Persistence.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CommerceCore.Persistence.IntegrationTests.ProductTypes;

// Runs the real commands against the real coordinator. Locks that the test holds
// decide when a command may continue, so no result depends on timing.
[Collection(nameof(PostgreSqlCollection))]
public sealed class ProductTypeSchemaCommandConcurrencyTests(
    PostgreSqlFixture fixture)
{
    // Twice this must fit into Npgsql's command timeout of 30 seconds. After that
    // EF retries the command, and a hang could end as a late success.
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task SchemaCommands_WhileTreeLockIsHeld_WaitForItsRelease()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        ProductTypeTree tree = await SeedTreeAsync(cancellationToken);

        ProductTypeId grandchildId = default;

        // The targets lie at different levels, so only a lock on the root holds
        // all three commands.
        Exception?[] outcomes = await RunBehindTreeLockAsync(
            tree.RootId,
            [
                seed => DefineSpecificationAsync(
                    seed,
                    tree.ChildId,
                    "ram_gb",
                    cancellationToken),
                seed => seed.AddAttributeOptionAsync(
                    tree.RootId,
                    tree.ColorId,
                    "silver",
                    displayOrder: 0,
                    cancellationToken),
                async seed => grandchildId = await seed.CreateProductTypeAsync(
                    $"gaming_{Guid.NewGuid():N}",
                    tree.ChildId,
                    cancellationToken)
            ],
            cancellationToken);

        Assert.All(outcomes, Assert.Null);

        EffectiveProductTypeSchema schema = await ReadSchemaAsync(
            grandchildId,
            cancellationToken);

        Assert.Equal(
            ["color", "ram_gb"],
            schema.Attributes.Select(attribute => attribute.Key.Value));

        Assert.Equal(
            "silver",
            Assert.Single(schema.Attributes[0].Options).Code.Value);
    }

    [Fact]
    public async Task DefineAttribute_ConcurrentCommandsWithSameDisplayOrder_StoresOneAndRejectsOther()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        ProductTypeTree tree = await SeedTreeAsync(cancellationToken);

        Exception?[] outcomes = await RunBehindTreeLockAsync(
            tree.RootId,
            [
                seed => DefineSpecificationAsync(
                    seed,
                    tree.RootId,
                    "ram_gb",
                    cancellationToken),
                seed => DefineSpecificationAsync(
                    seed,
                    tree.RootId,
                    "storage_gb",
                    cancellationToken)
            ],
            cancellationToken);

        ProductTypeDomainException rejection = Assert.IsType<ProductTypeDomainException>(
            Assert.Single(outcomes, outcome => outcome is not null));

        Assert.Equal("product_type.duplicate_attribute_display_order", rejection.Code);

        ProductType root = await LoadRootAsync(tree, cancellationToken);

        AttributeKey[] storedKeys =
        [
            .. root.AttributeDefinitions
                .OrderBy(attribute => attribute.DisplayOrder)
                .Select(attribute => attribute.Key)
        ];

        Assert.Equal(2, storedKeys.Length);
        Assert.Equal(2, root.OwnSchemaVersion);

        EffectiveProductTypeSchema schema = await ReadSharedSchemaAsync(
            tree,
            cancellationToken);

        Assert.Equal(
            storedKeys,
            schema.Attributes.Select(attribute => attribute.Key));
    }

    [Fact]
    public async Task AddAttributeOption_ConcurrentCommandsWithSameCode_StoresOneAndRejectsOther()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        ProductTypeTree tree = await SeedTreeAsync(cancellationToken);

        Exception?[] outcomes = await RunBehindTreeLockAsync(
            tree.RootId,
            [
                seed => seed.AddAttributeOptionAsync(
                    tree.RootId,
                    tree.ColorId,
                    "silver",
                    displayOrder: 0,
                    cancellationToken),
                seed => seed.AddAttributeOptionAsync(
                    tree.RootId,
                    tree.ColorId,
                    "silver",
                    displayOrder: 1,
                    cancellationToken)
            ],
            cancellationToken);

        ProductTypeDomainException rejection = Assert.IsType<ProductTypeDomainException>(
            Assert.Single(outcomes, outcome => outcome is not null));

        Assert.Equal("attribute_definition.duplicate_option_code", rejection.Code);

        ProductType root = await LoadRootAsync(tree, cancellationToken);

        AttributeOption storedOption = Assert.Single(
            Assert.Single(root.AttributeDefinitions).Options);

        Assert.Equal(2, root.OwnSchemaVersion);

        EffectiveProductTypeSchema schema = await ReadSharedSchemaAsync(
            tree,
            cancellationToken);

        Assert.Equal(
            storedOption.Code,
            Assert.Single(Assert.Single(schema.Attributes).Options).Code);
    }

    [Fact]
    public async Task CreateProductType_ConcurrentCommandsWithSameCode_StoresOneAndRejectsOther()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        ProductTypeTree tree = await SeedTreeAsync(cancellationToken);

        string code = $"tablets_{Guid.NewGuid():N}";
        ProductTypeId createdId = default;

        Func<CatalogSeed, Task> create = async seed =>
            createdId = await seed.CreateProductTypeAsync(
                code,
                tree.RootId,
                cancellationToken);

        Exception?[] outcomes = await RunBehindTreeLockAsync(
            tree.RootId,
            [create, create],
            cancellationToken);

        // Both commands look for the code before they wait for the lock, so it is
        // the unique index that rejects the second one.
        DbUpdateException rejection = Assert.IsType<DbUpdateException>(
            Assert.Single(outcomes, outcome => outcome is not null));

        PostgresException postgres = Assert.IsType<PostgresException>(
            rejection.InnerException);

        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgres.SqlState);
        Assert.Equal("ux_product_types_tenant_code", postgres.ConstraintName);

        EffectiveProductTypeSchema schema = await ReadSchemaAsync(
            createdId,
            cancellationToken);

        Assert.Equal("color", Assert.Single(schema.Attributes).Key.Value);
    }

    [Fact]
    public async Task DefineAttribute_WhileChildIsBeingCreated_ReachesNewChild()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        fixture.SetTenantForCurrentTest();

        ProductTypeTree tree = await SeedTreeAsync(cancellationToken);

        ProductTypeId newChildId = default;

        await using NpgsqlConnection session = new(fixture.AdminConnectionString);
        await session.OpenAsync(cancellationToken);

        await using NpgsqlTransaction transaction =
            await session.BeginTransactionAsync(cancellationToken);

        // Stops the creation after it inserted the child and before it commits.
        await using NpgsqlCommand lockTable = new(
            "LOCK TABLE catalog.product_type_effective_schema IN SHARE MODE",
            session,
            transaction);

        await lockTable.ExecuteNonQueryAsync(cancellationToken);

        Task<Exception?> creation = RunAsync(
            async seed => newChildId = await seed.CreateProductTypeAsync(
                $"tablets_{Guid.NewGuid():N}",
                tree.RootId,
                cancellationToken));

        int creationSessionId = Assert.Single(await WaitUntilBlockedAsync(
            session,
            session.ProcessID,
            [creation],
            cancellationToken));

        Task<Exception?> definition = RunAsync(
            seed => DefineSpecificationAsync(
                seed,
                tree.RootId,
                "ram_gb",
                cancellationToken));

        await WaitUntilBlockedAsync(
            session,
            creationSessionId,
            [definition],
            cancellationToken);

        await transaction.RollbackAsync(cancellationToken);

        Exception?[] outcomes = await Task.WhenAll(creation, definition)
            .WaitAsync(WaitLimit, cancellationToken);

        Assert.All(outcomes, Assert.Null);

        EffectiveProductTypeSchema schema = await ReadSchemaAsync(
            newChildId,
            cancellationToken);

        Assert.Equal(
            ["color", "ram_gb"],
            schema.Attributes.Select(attribute => attribute.Key.Value));
    }

    private async Task<ProductTypeTree> SeedTreeAsync(
        CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();

        CatalogSeed seed = new(scope.ServiceProvider);

        ProductTypeId rootId = await seed.CreateProductTypeAsync(
            $"electronics_{Guid.NewGuid():N}",
            parentId: null,
            cancellationToken);

        AttributeDefinitionId colorId = await seed.DefineAttributeAsync(
            rootId,
            "color",
            AttributeDataType.SingleSelect,
            AttributeScope.VariantOption,
            displayOrder: 0,
            cancellationToken);

        ProductTypeId childId = await seed.CreateProductTypeAsync(
            $"laptops_{Guid.NewGuid():N}",
            rootId,
            cancellationToken);

        return new ProductTypeTree(rootId, childId, colorId);
    }

    private static Task<AttributeDefinitionId> DefineSpecificationAsync(
        CatalogSeed seed,
        ProductTypeId productTypeId,
        string key,
        CancellationToken cancellationToken) =>
        seed.DefineAttributeAsync(
            productTypeId,
            key,
            AttributeDataType.Integer,
            AttributeScope.ProductSpecification,
            displayOrder: 1,
            cancellationToken);

    // Holds the tree's lock until every command waits for it, then releases them
    // together and returns how each one ended.
    private async Task<Exception?[]> RunBehindTreeLockAsync(
        ProductTypeId treeRootId,
        Func<CatalogSeed, Task>[] commands,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection session = new(fixture.AdminConnectionString);
        await session.OpenAsync(cancellationToken);

        await using NpgsqlTransaction transaction =
            await session.BeginTransactionAsync(cancellationToken);

        // The same key as in ProductTypeSchemaCoordinator.
        await using NpgsqlCommand takeLock = new(
            "SELECT pg_advisory_xact_lock(hashtextextended(@tree_root_id::text, 0))",
            session,
            transaction);

        takeLock.Parameters.AddWithValue("tree_root_id", treeRootId.Value);

        await takeLock.ExecuteNonQueryAsync(cancellationToken);

        Task<Exception?>[] running = [.. commands.Select(RunAsync)];

        await WaitUntilBlockedAsync(
            session,
            session.ProcessID,
            running,
            cancellationToken);

        await transaction.RollbackAsync(cancellationToken);

        return await Task.WhenAll(running)
            .WaitAsync(WaitLimit, cancellationToken);
    }

    // Gives the command its own scope, like a request.
    private Task<Exception?> RunAsync(Func<CatalogSeed, Task> command) =>
        Record.ExceptionAsync(async () =>
        {
            await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();

            await command(new CatalogSeed(scope.ServiceProvider));
        }).AsTask();

    // Returns the sessions that wait for a lock of the blocking session once there
    // is one for each command. A command that ends before that did not wait.
    private static async Task<int[]> WaitUntilBlockedAsync(
        NpgsqlConnection session,
        int blockingSessionId,
        Task<Exception?>[] commands,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand findBlocked = new(
            """
            SELECT ARRAY(
                SELECT pid
                FROM pg_locks
                WHERE NOT granted
                  AND @blocking_session_id = ANY(pg_blocking_pids(pid)))
            """,
            session);

        findBlocked.Parameters.AddWithValue("blocking_session_id", blockingSessionId);

        long startedAt = Stopwatch.GetTimestamp();

        while (true)
        {
            int[] blocked = (int[])(await findBlocked.ExecuteScalarAsync(cancellationToken))!;

            if (blocked.Length == commands.Length)
            {
                return blocked;
            }

            if (Array.Find(commands, command => command.IsCompleted) is { } ended)
            {
                Assert.Fail(
                    "A command ended without waiting for the lock. " +
                    $"Its error: {(await ended)?.Message ?? "none"}");
            }

            Assert.True(
                Stopwatch.GetElapsedTime(startedAt) < WaitLimit,
                $"{blocked.Length} of {commands.Length} commands wait for the lock.");

            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
        }
    }

    private async Task<ProductType> LoadRootAsync(
        ProductTypeTree tree,
        CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<CommerceCoreDbContext>()
            .ProductTypes
            .AsNoTracking()
            .Include(item => item.AttributeDefinitions)
            .ThenInclude(item => item.Options)
            .SingleAsync(item => item.Id == tree.RootId, cancellationToken);
    }

    // The child adds nothing of its own, so one recompile must leave both types
    // with the same version.
    private async Task<EffectiveProductTypeSchema> ReadSharedSchemaAsync(
        ProductTypeTree tree,
        CancellationToken cancellationToken)
    {
        EffectiveProductTypeSchema rootSchema = await ReadSchemaAsync(
            tree.RootId,
            cancellationToken);

        EffectiveProductTypeSchema childSchema = await ReadSchemaAsync(
            tree.ChildId,
            cancellationToken);

        Assert.Equal(
            rootSchema.EffectiveSchemaVersion,
            childSchema.EffectiveSchemaVersion);

        return childSchema;
    }

    private async Task<EffectiveProductTypeSchema> ReadSchemaAsync(
        ProductTypeId productTypeId,
        CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();

        EffectiveProductTypeSchema? schema = await scope.ServiceProvider
            .GetRequiredService<IProductTypeEffectiveSchemaReader>()
            .GetAsync(productTypeId, cancellationToken);

        Assert.NotNull(schema);

        return schema;
    }

    private sealed record ProductTypeTree(
        ProductTypeId RootId,
        ProductTypeId ChildId,
        AttributeDefinitionId ColorId);
}