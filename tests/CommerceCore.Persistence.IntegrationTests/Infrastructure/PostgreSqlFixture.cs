using CommerceCore.Application;
using CommerceCore.Application.Catalog;
using CommerceCore.Application.Catalog.Products.Commands.CreateProduct;
using CommerceCore.Application.Common.Abstractions;
using CommerceCore.Application.Common.Behaviors;
using CommerceCore.Platform.Contracts;
using CommerceCore.Platform.ControlPlane.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CommerceCore.Persistence.IntegrationTests.Infrastructure;

public sealed class PostgreSqlFixture : IAsyncLifetime
{
    private const string AppRolePassword = "TestAppPassword123!";

    // TestClock returns this instant. Tests compare audit timestamps with it,
    // which shows that the auditing interceptor stamps the time from IClock.
    public static readonly DateTimeOffset FixedNow =
        new(2026, 8, 15, 15, 0, 0, TimeSpan.Zero);

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18.6")
        .WithDatabase("commercecore_integration")
        .WithUsername("postgres")
        .WithPassword("TestPassword123!")
        .Build();

    private DbContextOptions<CommerceCoreDbContext> _adminDbContextOptions = null!;

    public TenantId PrimaryTenantId { get; } = TenantId.New();

    public TenantId SecondaryTenantId { get; } = TenantId.New();

    public IServiceProvider Services { get; private set; } = null!;

    public string ApplicationConnectionString { get; private set; } = null!;

    public string AdminConnectionString => _postgres.GetConnectionString();

    // Runs the script the Compose database runs on first start, so that tests
    // connect with the privileges a real deployment gets.
    public static async Task ProvisionAppRoleAsync(
        string adminConnectionString,
        CancellationToken cancellationToken)
    {
        string script = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "00-provision-app-role.sql"),
            cancellationToken);

        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new NpgsqlCommand(script, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public TenantId SetTenantForCurrentTest()
    {
        TenantId tenantId = PrimaryTenantId;

        Services.GetRequiredService<TestTenantContext>()
            .SetTenant(tenantId);

        return tenantId;
    }

    public async Task<TenantId> CreateTenantAsync(
        CancellationToken cancellationToken)
    {
        TenantId tenantId = TenantId.New();

        await using var dbContext =
            new CommerceCoreDbContext(_adminDbContextOptions);

        dbContext.Tenants.Add(Tenant.Create(
            tenantId,
            $"integration-{tenantId.Value:N}",
            "Integration Test Tenant"));

        await dbContext.SaveChangesAsync(cancellationToken);

        return tenantId;
    }

    public async Task CreateMembershipAsync(
        TenantId tenantId,
        string userSubject,
        string role = TenantMembershipRoles.Admin,
        string status = TenantMembershipStatuses.Active,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext =
            new CommerceCoreDbContext(_adminDbContextOptions);

        var membership = TenantMembership.Create(
            tenantId,
            userSubject,
            role);

        if (status == TenantMembershipStatuses.Active)
        {
            membership.Activate();
        }
        else if (status == TenantMembershipStatuses.Inactive)
        {
            membership.Deactivate();
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }

        dbContext.TenantMemberships.Add(membership);

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task SetTenantStatusAsync(
        TenantId tenantId,
        string status,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext =
            new CommerceCoreDbContext(_adminDbContextOptions);

        var tenant = await dbContext.Tenants.SingleAsync(
            t => t.Id == tenantId,
            cancellationToken);

        if (status == TenantStatuses.Active)
            tenant.Activate();
        else if (status == TenantStatuses.Inactive)
            tenant.Deactivate();
        else
            throw new ArgumentOutOfRangeException(nameof(status));

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task CreateStorefrontAsync(
        TenantId tenantId,
        string hostName,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext =
            new CommerceCoreDbContext(_adminDbContextOptions);

        dbContext.Storefronts.Add(Storefront.Create(
            StorefrontId.New(),
            tenantId,
            hostName,
            MarketId.From("AZ"),
            "az-AZ"));

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();

        string adminConnectionString = _postgres.GetConnectionString();

        var migrationOptions = new DbContextOptionsBuilder<CommerceCoreDbContext>()
            .UseNpgsql(adminConnectionString)
            .Options;

        _adminDbContextOptions = migrationOptions;

        await using (var migrationDb = new CommerceCoreDbContext(migrationOptions))
        {
            await migrationDb.Database.MigrateAsync();

            migrationDb.Tenants.AddRange(
                Tenant.Create(
                    PrimaryTenantId,
                    "integration-primary",
                    "Integration Primary Tenant"),
                Tenant.Create(
                    SecondaryTenantId,
                    "integration-secondary",
                    "Integration Secondary Tenant"));

            await migrationDb.SaveChangesAsync();
        }

        await ProvisionAppRoleAsync(
            adminConnectionString,
            TestContext.Current.CancellationToken);

        await using (var adminConnection = new NpgsqlConnection(adminConnectionString))
        {
            await adminConnection.OpenAsync();

            await using var command = new NpgsqlCommand(
                $"ALTER ROLE commercecore_app PASSWORD '{AppRolePassword}'",
                adminConnection);

            await command.ExecuteNonQueryAsync();
        }

        ApplicationConnectionString =
            new NpgsqlConnectionStringBuilder(adminConnectionString)
            {
                Username = "commercecore_app",
                Password = AppRolePassword
            }.ConnectionString;

        var services = new ServiceCollection();

        services.AddSingleton<IClock, TestClock>();
        services.AddSingleton<ICurrentUser, TestCurrentUser>();
        services.AddSingleton<TestTenantContext>();
        services.AddSingleton<ITenantContext>(sp => sp.GetRequiredService<TestTenantContext>());

        services.AddPersistence(ApplicationConnectionString);

        services.AddCatalogApplication();

        // The same mediator setup as Program.cs in the API. A test that sends a
        // command through ISender runs ValidationBehavior and the handler that
        // the source generator registered.
        services.AddMediator(options =>
        {
            options.Assemblies = [typeof(CreateProductCommand)];
            options.ServiceLifetime = ServiceLifetime.Scoped;
            options.PipelineBehaviors = [typeof(ValidationBehavior<,>)];
        });

        Services = services.BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        if (Services is IAsyncDisposable disposable)
            await disposable.DisposeAsync();

        await _postgres.DisposeAsync();
    }

    private sealed class TestClock : IClock
    {
        public DateTimeOffset UtcNow => FixedNow;
    }

    private sealed class TestCurrentUser : ICurrentUser
    {
        public string? UserId => "integration-test";
    }
}