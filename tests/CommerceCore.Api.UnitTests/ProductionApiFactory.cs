using CommerceCore.Platform.Contracts;
using CommerceCore.Platform.ControlPlane;
using CommerceCore.Platform.ControlPlane.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace CommerceCore.Api.UnitTests;

// Hosts the API in the Production environment with the settings it requires
// there: explicit AllowedHosts, and a bearer scheme configured by Authority
// and Audience instead of the Development user-jwts. The tests send no token,
// so the handler never asks the authority for its metadata. Every host that
// passes host filtering resolves to one test storefront.
public sealed class ProductionApiFactory : WebApplicationFactory<Program>
{
    public const string StoreHostName = "store.test";

    public ProductionApiFactory()
    {
        TenantStore.GetStorefrontByHostAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Storefront.Create(
                StorefrontId.New(),
                TenantId.New(),
                StoreHostName,
                MarketId.From("AZ"),
                "az-AZ"));
    }

    public IPlatformTenantStore TenantStore { get; } = Substitute.For<IPlatformTenantStore>();

    public HttpClient CreateClient(string hostName)
    {
        return CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri($"https://{hostName}"),
            AllowAutoRedirect = false,
        });
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseSetting("AllowedHosts", StoreHostName);
        builder.UseSetting("Authentication:Schemes:Bearer:Authority", "https://identity.test/");
        builder.UseSetting("Authentication:Schemes:Bearer:Audience", "commercecore-api");
        builder.UseSetting(
            "ConnectionStrings:CommerceCoreDatabase",
            "Host=localhost;Database=unused;Username=unused;Password=unused");

        builder.ConfigureTestServices(services => services.AddScoped(_ => TenantStore));
    }
}
