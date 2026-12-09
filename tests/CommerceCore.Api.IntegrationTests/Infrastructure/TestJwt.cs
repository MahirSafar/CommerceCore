using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CommerceCore.Api.IntegrationTests.Infrastructure;

// Signs the bearer tokens of the admin API tests. The fixture makes the test
// host accept exactly these tokens. The key is new for every test run, so no
// token outlives it.
internal static class TestJwt
{
    public const string Issuer = "https://commercecore-api-tests";

    public const string Audience = "commercecore-api-tests";

    public const string AllCatalogScopes =
        "catalog.read catalog.manage catalog.schema.manage";

    public static SymmetricSecurityKey SigningKey { get; } =
        new(RandomNumberGenerator.GetBytes(32));

    public static string CreateToken(string subject, string scopes)
    {
        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = Issuer,
            Audience = Audience,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = subject,
                ["scope"] = scopes
            },
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(
                SigningKey,
                SecurityAlgorithms.HmacSha256)
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }
}
