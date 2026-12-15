using System.Net;
using System.Text;
using System.Text.Json;

namespace CommerceCore.Api.UnitTests;

// Sends one invalid request to every admin endpoint whose command or query has
// a validator and checks the 400 problem that GlobalExceptionHandler writes.
// The validator unit tests pin each rule and message; these tests pin that the
// endpoint runs its validator and reports the failure as a validation problem.
// GetProductVariants and GetProductVariantById have no validator yet (S2-API-15,
// R1.2). Error keys are compared ignoring case because R2.5 (S2-API-18) makes
// them camelCase. The title, traceId and any other members are not checked
// because R2.5 (S2-API-05, S2-API-06) changes how the problem is written.
public sealed class AdminValidationProblemTests(AdminApiFactory factory)
    : IClassFixture<AdminApiFactory>
{
    private const string EmptyId = "00000000-0000-0000-0000-000000000000";
    private const string NonEmptyId = "0f8fad5b-d9cb-469f-a165-70867728950e";

    [Theory]
    [InlineData("GET", $"/api/products/{EmptyId}", "ProductId")]
    [InlineData("POST", $"/api/products/{EmptyId}/activate", "ProductId")]
    [InlineData("POST", $"/api/products/{EmptyId}/deactivate", "ProductId")]
    [InlineData("POST", $"/api/products/{EmptyId}/archive", "ProductId")]
    [InlineData("POST", $"/api/products/{EmptyId}/restore", "ProductId")]
    [InlineData("POST", $"/api/products/{NonEmptyId}/variants/{EmptyId}/activate", "ProductVariantId")]
    [InlineData("POST", $"/api/products/{NonEmptyId}/variants/{EmptyId}/deactivate", "ProductVariantId")]
    [InlineData("PUT", $"/api/products/{NonEmptyId}/variants/{EmptyId}/default", "ProductVariantId")]
    public async Task AdminEndpoint_EmptyRouteId_ReturnsValidationProblem(
        string method,
        string path,
        string expectedErrorKey)
    {
        await AssertValidationProblemAsync(new HttpMethod(method), path, body: null, expectedErrorKey);
    }

    [Fact]
    public async Task CreateProduct_InvalidLanguageCode_ReturnsValidationProblem()
    {
        await AssertValidationProblemAsync(
            HttpMethod.Post,
            "/api/products",
            $$"""
            {
              "productTypeId": "{{NonEmptyId}}",
              "defaultLanguage": "en",
              "nameTranslations": { "en": "Desk lamp", "xx-!!": "Lamp" },
              "priceAmount": 19.99,
              "currency": "AZN"
            }
            """,
            "NameTranslations");
    }

    [Fact]
    public async Task AddProductVariant_InvalidSku_ReturnsValidationProblem()
    {
        await AssertValidationProblemAsync(
            HttpMethod.Post,
            $"/api/products/{NonEmptyId}/variants",
            """
            {
              "sku": "LAMP 1",
              "priceAmount": 24.50,
              "currency": "AZN",
              "options": {},
              "isDefault": false
            }
            """,
            "Sku");
    }

    [Fact]
    public async Task ChangeProductPrice_FiveDecimalPlaces_ReturnsValidationProblem()
    {
        await AssertValidationProblemAsync(
            HttpMethod.Put,
            $"/api/products/{NonEmptyId}/price",
            """
            {
              "priceAmount": 1.00001,
              "currency": "AZN"
            }
            """,
            "PriceAmount");
    }

    [Fact]
    public async Task ChangeProductName_MissingDefaultLanguageTranslation_ReturnsValidationProblem()
    {
        await AssertValidationProblemAsync(
            HttpMethod.Put,
            $"/api/products/{NonEmptyId}/name",
            """
            {
              "defaultLanguage": "az",
              "nameTranslations": { "en": "Desk lamp" }
            }
            """,
            "NameTranslations");
    }

    [Fact]
    public async Task SetProductSpecifications_EmptyProductId_ReturnsValidationProblem()
    {
        await AssertValidationProblemAsync(
            HttpMethod.Put,
            $"/api/products/{EmptyId}/specifications",
            """
            {
              "specifications": {}
            }
            """,
            "ProductId");
    }

    [Fact]
    public async Task CreateProductType_InvalidCode_ReturnsValidationProblem()
    {
        await AssertValidationProblemAsync(
            HttpMethod.Post,
            "/api/product-types",
            """
            {
              "code": "Desk Lamps",
              "isAssignable": true
            }
            """,
            "Code");
    }

    [Fact]
    public async Task DefineAttribute_InvalidKey_ReturnsValidationProblem()
    {
        await AssertValidationProblemAsync(
            HttpMethod.Post,
            $"/api/product-types/{NonEmptyId}/attributes",
            """
            {
              "key": "Weight",
              "dataType": "boolean",
              "scope": "product_specification",
              "isRequired": false,
              "displayOrder": 0
            }
            """,
            "Key");
    }

    [Fact]
    public async Task AddAttributeOption_InvalidCode_ReturnsValidationProblem()
    {
        await AssertValidationProblemAsync(
            HttpMethod.Post,
            $"/api/product-types/{NonEmptyId}/attributes/{NonEmptyId}/options",
            """
            {
              "code": "Space Black",
              "displayOrder": 0
            }
            """,
            "Code");
    }

    private async Task AssertValidationProblemAsync(
        HttpMethod method,
        string path,
        string? body,
        string expectedErrorKey)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using HttpClient client = factory.CreateAdminClient();
        using HttpRequestMessage request = new(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using JsonDocument document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));
        JsonElement problem = document.RootElement;
        Assert.Equal("/problems/validation", problem.GetProperty("type").GetString());
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
        Assert.Equal(path, problem.GetProperty("instance").GetString());

        JsonProperty error = Assert.Single(problem.GetProperty("errors").EnumerateObject());
        Assert.Equal(expectedErrorKey, error.Name, ignoreCase: true);
        JsonElement message = Assert.Single(error.Value.EnumerateArray());
        Assert.False(string.IsNullOrWhiteSpace(message.GetString()));
    }
}
