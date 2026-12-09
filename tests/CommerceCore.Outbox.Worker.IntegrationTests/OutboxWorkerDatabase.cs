using CommerceCore.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CommerceCore.Outbox.Worker.IntegrationTests;

// A migrated database whose runtime role has exactly the privileges that
// provision-outbox-role.sql grants the worker.
internal sealed class OutboxWorkerDatabase : IAsyncDisposable
{
    private readonly PostgreSqlContainer _container;
    private readonly DbContextOptions<CommerceCoreDbContext> _adminOptions;

    private OutboxWorkerDatabase(
        PostgreSqlContainer container,
        DbContextOptions<CommerceCoreDbContext> adminOptions,
        string runtimeConnectionString)
    {
        _container = container;
        _adminOptions = adminOptions;
        RuntimeConnectionString = runtimeConnectionString;
    }

    public string RuntimeConnectionString { get; }

    public static async Task<OutboxWorkerDatabase> StartAsync(
        CancellationToken cancellationToken)
    {
        PostgreSqlContainer container = new PostgreSqlBuilder("postgres:18.6")
            .WithDatabase("outbox_worker")
            .WithUsername("postgres")
            .WithPassword("DisposableAdminPassword!")
            .Build();

        try
        {
            await container.StartAsync(cancellationToken);

            var adminOptions = new DbContextOptionsBuilder<CommerceCoreDbContext>()
                .UseNpgsql(container.GetConnectionString())
                .Options;

            await using (var adminDb = new CommerceCoreDbContext(adminOptions))
            {
                await adminDb.Database.MigrateAsync(cancellationToken);
                await ProvisionRuntimeRoleAsync(adminDb, cancellationToken);
            }

            string runtimeConnectionString =
                new NpgsqlConnectionStringBuilder(container.GetConnectionString())
                {
                    Username = "commercecore_outbox",
                    Password = "DisposableWorkerPassword!"
                }.ConnectionString;

            await AssertRuntimePrivilegesAsync(
                runtimeConnectionString,
                cancellationToken);

            return new OutboxWorkerDatabase(
                container,
                adminOptions,
                runtimeConnectionString);
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }
    }

    // The admin role bypasses row-level security, so it sees every tenant.
    public CommerceCoreDbContext CreateAdminContext() => new(_adminOptions);

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private static async Task ProvisionRuntimeRoleAsync(
        CommerceCoreDbContext adminDb,
        CancellationToken cancellationToken)
    {
        string provisioningSql = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "provision-outbox-role.sql"),
            cancellationToken);

        await adminDb.Database.ExecuteSqlRawAsync(provisioningSql, cancellationToken);

        await adminDb.Database.ExecuteSqlRawAsync(
            """
            ALTER ROLE commercecore_outbox PASSWORD 'DisposableWorkerPassword!';
            """,
            cancellationToken);

        // Provisioning is repeatable and must preserve existing credentials.
        await adminDb.Database.ExecuteSqlRawAsync(provisioningSql, cancellationToken);
    }

    private static async Task AssertRuntimePrivilegesAsync(
        string runtimeConnectionString,
        CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(runtimeConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var privileges = connection.CreateCommand();
        privileges.CommandText = """
            SELECT current_user = 'commercecore_outbox'
                AND NOT (rolsuper OR rolcreatedb OR rolcreaterole OR rolinherit
                         OR rolreplication OR rolbypassrls)
                AND has_table_privilege(current_user, 'platform.tenants', 'SELECT')
                AND NOT has_table_privilege(current_user, 'platform.tenants', 'INSERT, UPDATE, DELETE')
                AND NOT has_table_privilege(current_user, 'platform.tenant_memberships', 'SELECT')
                AND has_table_privilege(current_user, 'outbox.messages', 'SELECT')
                AND has_table_privilege(current_user, 'outbox.messages', 'UPDATE')
                AND NOT has_table_privilege(current_user, 'outbox.messages', 'INSERT, DELETE, TRUNCATE')
                AND NOT has_schema_privilege(current_user, 'catalog', 'USAGE')
            FROM pg_roles WHERE rolname = current_user;
            """;
        Assert.Equal(true, await privileges.ExecuteScalarAsync(cancellationToken));
    }
}
