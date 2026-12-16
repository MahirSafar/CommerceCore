using System.Net;
using CommerceCore.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CommerceCore.Api.IntegrationTests;

// AuthorizationRegressionTests in Api.UnitTests replaces the readiness check
// with a stub. These tests run the real PostgreSQL check through the host.
// R1.5 (S3-DOS-04) moves the health endpoints to a management port and
// replaces the check.
public sealed class HealthEndpointTests(StorefrontApiFixture fixture)
    : IClassFixture<StorefrontApiFixture>
{
    private const string ReadyPath = "/health/ready";

    // Nothing listens on port 1 of the loopback address, so the connection is
    // refused. Timeout bounds the attempt if the refusal is slow, as it can be
    // on Windows.
    private const string UnreachableConnectionString =
        "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=5";

    [Fact]
    public async Task HealthReady_WithDatabaseReachable_Returns200()
    {
        using HttpClient client = fixture.CreateClient("localhost");

        using HttpResponseMessage response = await client.GetAsync(
            ReadyPath,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "Healthy",
            await response.Content.ReadAsStringAsync(
                TestContext.Current.CancellationToken));
    }

    // The host's DbContext retries the refused connection five times with
    // backoff, about 21 s of delays in all, so this test is slow until R1.5
    // (S3-DOS-04) gives readiness a connection without retries.
    [Fact]
    public async Task HealthReady_WithDatabaseUnreachable_Returns503()
    {
        await using WebApplicationFactory<Program> application =
            StorefrontApiFixture.CreateApplication(UnreachableConnectionString);

        using HttpClient client = application.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });

        using HttpResponseMessage response = await client.GetAsync(
            ReadyPath,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(
            "Unhealthy",
            await response.Content.ReadAsStringAsync(
                TestContext.Current.CancellationToken));
    }
}
