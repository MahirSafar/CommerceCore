using CommerceCore.Api.Common.HealthChecks;
using CommerceCore.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CommerceCore.Api.UnitTests;

public sealed class PostgreSqlHealthCheckTests
{
    // Nothing listens on port 1 of the loopback address, so the connection is
    // refused. Timeout bounds the attempt if the refusal is slow, as it can be
    // on Windows.
    private const string UnreachableConnectionString =
        "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=5";

    // Only the status is asserted: the description depends on how the
    // connection fails, and R1.5 (S3-DOS-04) replaces this check.
    [Fact]
    public async Task PostgreSqlHealthCheck_WhenConnectionFails_ReturnsUnhealthy()
    {
        DbContextOptions<CommerceCoreDbContext> options =
            new DbContextOptionsBuilder<CommerceCoreDbContext>()
                .UseNpgsql(UnreachableConnectionString)
                .Options;

        await using var dbContext = new CommerceCoreDbContext(options);
        var healthCheck = new PostgreSqlHealthCheck(dbContext);

        HealthCheckResult result = await healthCheck.CheckHealthAsync(
            new HealthCheckContext(),
            TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }
}
