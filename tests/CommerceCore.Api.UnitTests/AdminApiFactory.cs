using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using CommerceCore.Platform.Contracts;
using CommerceCore.Platform.ControlPlane;
using CommerceCore.Platform.ControlPlane.Entities;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;

namespace CommerceCore.Api.UnitTests;

// Hosts the real API pipeline without a database. Every request host resolves
// to one test tenant, and CreateAdminClient sends a token for an admin member
// of that tenant that holds all three catalog scopes. A request that fails
// validation never opens a connection, so the connection string only has to
// exist for the API to start.
public sealed class AdminApiFactory : WebApplicationFactory<Program>
{
    private const string Issuer = "https://admin-api-tests";
    private const string Audience = "admin-api-tests";
    private const string AdminSubject = "admin-api-tests-user";
    private const string AdminScopes = "catalog.read catalog.manage catalog.schema.manage";

    private static readonly SymmetricSecurityKey SigningKey =
        new(Encoding.UTF8.GetBytes("AdminApiFactorySigningKeyOfAtLeast32Bytes!"));

    private static readonly TenantId TestTenantId = TenantId.New();

    public HttpClient CreateAdminClient()
    {
        HttpClient client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateAdminToken());

        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting(
            "ConnectionStrings:CommerceCoreDatabase",
            "Host=localhost;Database=unused;Username=unused;Password=unused");

        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<JwtBearerOptions>(
                JwtBearerDefaults.AuthenticationScheme,
                options =>
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidateAudience = true,
                        ValidateLifetime = true,
                        ValidateIssuerSigningKey = true,
                        ValidIssuer = Issuer,
                        ValidAudience = Audience,
                        IssuerSigningKey = SigningKey,
                        ClockSkew = TimeSpan.Zero,
                    };
                    options.Authority = string.Empty;
                    options.MetadataAddress = string.Empty;
                });

            IPlatformTenantStore tenantStore = Substitute.For<IPlatformTenantStore>();
            tenantStore.GetStorefrontByHostAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Storefront.Create(
                    StorefrontId.New(),
                    TestTenantId,
                    "localhost",
                    MarketId.From("AZ"),
                    "az-AZ"));
            tenantStore.GetActiveMembershipAsync(TestTenantId, AdminSubject, Arg.Any<CancellationToken>())
                .Returns(TenantMembership.Create(
                    TestTenantId,
                    AdminSubject,
                    TenantMembershipRoles.Admin));

            services.AddScoped(_ => tenantStore);
        });
    }

    private static string CreateAdminToken()
    {
        Claim[] claims =
        [
            new Claim(JwtRegisteredClaimNames.Sub, AdminSubject),
            new Claim("scope", AdminScopes),
        ];

        JwtSecurityToken token = new(
            Issuer,
            Audience,
            claims,
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
