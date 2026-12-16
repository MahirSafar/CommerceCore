using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using NSubstitute;

namespace CommerceCore.Api.UnitTests;

// Every other host test runs as Development. These run the pipeline as
// Production, with the settings ProductionApiFactory supplies.
public sealed class ProductionPipelineTests
{
    private const string OtherHostName = "other.test";

    [Fact]
    public async Task ApiRequest_WithoutToken_Returns401()
    {
        await using var factory = new ProductionApiFactory();
        using HttpClient client = factory.CreateClient(ProductionApiFactory.StoreHostName);

        using HttpResponseMessage response = await client.GetAsync(
            $"/api/products/{Guid.NewGuid()}",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await factory.TenantStore.Received(1).GetStorefrontByHostAsync(
            ProductionApiFactory.StoreHostName,
            Arg.Any<CancellationToken>());
    }

    // Host filtering answers before tenant resolution runs.
    [Fact]
    public async Task ApiRequest_WithHostOutsideAllowedHosts_Returns400WithoutTenantLookup()
    {
        await using var factory = new ProductionApiFactory();
        using HttpClient client = factory.CreateClient(OtherHostName);

        using HttpResponseMessage response = await client.GetAsync(
            $"/api/products/{Guid.NewGuid()}",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await factory.TenantStore.DidNotReceive().GetStorefrontByHostAsync(
            Arg.Any<string>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Startup_WithWildcardAllowedHosts_Throws()
    {
        using var factory = new ProductionApiFactory();
        using WebApplicationFactory<Program> application = factory.WithWebHostBuilder(
            builder => builder.UseSetting("AllowedHosts", "*"));

        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(() => application.CreateClient());

        Assert.Contains("AllowedHosts", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Startup_WithoutBearerSettings_Throws()
    {
        using var factory = new ProductionApiFactory();
        using WebApplicationFactory<Program> application = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Authentication:Schemes:Bearer:Authority", string.Empty);
            builder.UseSetting("Authentication:Schemes:Bearer:Audience", string.Empty);
        });

        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(() => application.CreateClient());

        Assert.Contains("Bearer", exception.Message, StringComparison.Ordinal);
    }
}
