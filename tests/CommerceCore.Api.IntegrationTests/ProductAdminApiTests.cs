using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CommerceCore.Api.IntegrationTests.Infrastructure;
using Npgsql;

namespace CommerceCore.Api.IntegrationTests;

// Sends authorized admin requests through the whole pipeline: host tenant,
// membership, scope policies, validation, the handlers, the EF interceptors
// and the response serializer. Rows are read back through the admin
// connection, which bypasses row-level security. The class has its own
// fixture, so its writes never reach the storefront tests.
public sealed class ProductAdminApiTests(StorefrontApiFixture fixture)
    : IClassFixture<StorefrontApiFixture>
{
    private const string ProductsPath = "/api/products";
    private const string ProductTypesPath = "/api/product-types";
    private const string StorefrontProductsPath = "/api/storefront/products";

    // The outbox stores the CLR name of the domain event, and the worker
    // matches these names literally.
    private const string ProductCreatedEventType =
        "CommerceCore.Domain.Catalog.Products.Events.ProductCreatedDomainEvent";

    private const string ProductArchivedEventType =
        "CommerceCore.Domain.Catalog.Products.Events.ProductArchivedDomainEvent";

    [Fact]
    public async Task CreateProduct_ThenGetById_ReturnsSpecificationsAndAuditUser()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        using HttpClient client = fixture.CreateAdminClient(
            fixture.StoreA.HostName);

        Guid productTypeId = await CreateProductTypeAsync(
            client,
            cancellationToken);

        // One attribute per value tag, so that every tag goes through the
        // request parser and comes back through the response serializer.
        await DefineAttributeAsync(
            client, productTypeId, "dimmable", "boolean", 0, cancellationToken);

        Guid finish = await DefineAttributeAsync(
            client, productTypeId, "finish", "single_select", 1, cancellationToken);

        await AddOptionAsync(
            client, productTypeId, finish, "matte", 0, cancellationToken);

        await DefineAttributeAsync(
            client,
            productTypeId,
            "height",
            "measurement",
            2,
            cancellationToken,
            measurementUnitFamily: "length");

        await DefineAttributeAsync(
            client, productTypeId, "material", "text", 3, cancellationToken);

        await DefineAttributeAsync(
            client, productTypeId, "power_factor", "decimal", 4, cancellationToken);

        Guid rooms = await DefineAttributeAsync(
            client, productTypeId, "rooms", "multi_select", 5, cancellationToken);

        await AddOptionAsync(
            client, productTypeId, rooms, "kitchen", 0, cancellationToken);

        await AddOptionAsync(
            client, productTypeId, rooms, "office", 1, cancellationToken);

        await DefineAttributeAsync(
            client,
            productTypeId,
            "warranty_months",
            "integer",
            6,
            cancellationToken);

        Guid productId = await CreateProductAsync(
            client,
            productTypeId,
            cancellationToken);

        using StringContent specifications = JsonBody("""
            {
              "specifications": {
                "dimmable": { "t": "boolean", "v": true },
                "finish": { "t": "singleSelect", "v": "matte" },
                "height": {
                  "t": "measurement",
                  "v": { "value": 35.5, "unit": "cm" }
                },
                "material": { "t": "text", "v": "Steel" },
                "power_factor": { "t": "decimal", "v": 0.95 },
                "rooms": { "t": "multiSelect", "v": ["kitchen", "office"] },
                "warranty_months": { "t": "integer", "v": 24 }
              }
            }
            """);

        using HttpResponseMessage specified = await client.PutAsync(
            $"{ProductsPath}/{productId}/specifications",
            specifications,
            cancellationToken);

        await EnsureStatusAsync(
            specified,
            HttpStatusCode.OK,
            cancellationToken);

        using JsonDocument specifiedBody = await ReadJsonAsync(
            specified,
            cancellationToken);

        JsonElement specifiedRoot = specifiedBody.RootElement;

        Assert.Equal(productId, specifiedRoot.GetProperty("productId").GetGuid());
        Assert.True(specifiedRoot.GetProperty("changed").GetBoolean());

        long schemaVersion = specifiedRoot
            .GetProperty("validatedAgainstVersion")
            .GetInt64();

        Assert.True(schemaVersion > 0);

        using HttpResponseMessage read = await client.GetAsync(
            $"{ProductsPath}/{productId}",
            cancellationToken);

        await EnsureStatusAsync(read, HttpStatusCode.OK, cancellationToken);

        using JsonDocument readBody = await ReadJsonAsync(
            read,
            cancellationToken);

        JsonElement product = readBody.RootElement;

        Assert.Equal(productId, product.GetProperty("productId").GetGuid());
        Assert.Equal(
            productTypeId,
            product.GetProperty("productTypeId").GetGuid());
        Assert.Equal("en", product.GetProperty("defaultLanguage").GetString());
        Assert.Equal(25.5m, product.GetProperty("priceAmount").GetDecimal());
        Assert.Equal("AZN", product.GetProperty("currency").GetString());
        Assert.Equal("Draft", product.GetProperty("status").GetString());
        Assert.Equal(
            schemaVersion,
            product.GetProperty("validatedAgainstVersion").GetInt64());

        JsonElement names = product.GetProperty("nameTranslations");

        Assert.Equal(2, names.EnumerateObject().Count());
        Assert.Equal("Desk lamp", names.GetProperty("en").GetString());
        Assert.Equal("Stolüstü lampa", names.GetProperty("az").GetString());

        JsonElement values = product.GetProperty("specifications");

        // The serializer writes the keys in ordinal order.
        Assert.Equal(
            [
                "dimmable",
                "finish",
                "height",
                "material",
                "power_factor",
                "rooms",
                "warranty_months"
            ],
            values.EnumerateObject().Select(property => property.Name));

        Assert.True(TaggedValue(values, "dimmable", "boolean").GetBoolean());

        Assert.Equal(
            "matte",
            TaggedValue(values, "finish", "singleSelect").GetString());

        JsonElement height = TaggedValue(values, "height", "measurement");

        Assert.Equal(35.5m, height.GetProperty("value").GetDecimal());
        Assert.Equal("cm", height.GetProperty("unit").GetString());
        Assert.Equal(355m, height.GetProperty("canonicalValue").GetDecimal());
        Assert.Equal("mm", height.GetProperty("canonicalUnit").GetString());

        Assert.Equal(
            "Steel",
            TaggedValue(values, "material", "text").GetString());

        Assert.Equal(
            0.95m,
            TaggedValue(values, "power_factor", "decimal").GetDecimal());

        Assert.Equal(
            ["kitchen", "office"],
            TaggedValue(values, "rooms", "multiSelect")
                .EnumerateArray()
                .Select(option => option.GetString()));

        Assert.Equal(
            24L,
            TaggedValue(values, "warranty_months", "integer").GetInt64());

        ProductRow row = await ReadProductRowAsync(
            productId,
            cancellationToken);

        // HttpCurrentUser reads the token's sub for the audit columns.
        Assert.Equal(fixture.StoreA.TenantId, row.TenantId);
        Assert.Equal(StorefrontApiFixture.AdminSubject, row.CreatedBy);
        Assert.Equal(StorefrontApiFixture.AdminSubject, row.UpdatedBy);

        // Setting specifications raises no event, so creation wrote the only
        // outbox row of the product.
        OutboxRow created = Assert.Single(
            await ReadOutboxRowsAsync(productId, cancellationToken));

        Assert.Equal(ProductCreatedEventType, created.Type);
        Assert.Equal(fixture.StoreA.TenantId, created.TenantId);
    }

    [Fact]
    public async Task ArchiveProduct_HidesFromStorefrontAndWritesOutboxRow()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        using HttpClient client = fixture.CreateAdminClient(
            fixture.StoreA.HostName);

        using HttpClient storefront = fixture.CreateClient(
            fixture.StoreA.HostName);

        Guid productId = await CreateVisibleProductAsync(
            client,
            storefront,
            cancellationToken);

        using HttpResponseMessage archived = await client.PostAsync(
            $"{ProductsPath}/{productId}/archive",
            content: null,
            cancellationToken);

        await EnsureStatusAsync(
            archived,
            HttpStatusCode.OK,
            cancellationToken);

        using JsonDocument archivedBody = await ReadJsonAsync(
            archived,
            cancellationToken);

        Assert.Equal(
            productId,
            archivedBody.RootElement.GetProperty("productId").GetGuid());

        DateTimeOffset archivedAtUtc = archivedBody.RootElement
            .GetProperty("archivedAtUtc")
            .GetDateTimeOffset();

        Assert.Equal(
            HttpStatusCode.NotFound,
            await GetStatusAsync(
                storefront,
                $"{StorefrontProductsPath}/{productId}",
                cancellationToken));

        Assert.DoesNotContain(
            productId,
            await ReadStorefrontProductIdsAsync(storefront, cancellationToken));

        // The admin API hides archived products as well.
        Assert.Equal(
            HttpStatusCode.NotFound,
            await GetStatusAsync(
                client,
                $"{ProductsPath}/{productId}",
                cancellationToken));

        ProductRow row = await ReadProductRowAsync(
            productId,
            cancellationToken);

        Assert.True(row.IsDeleted);
        Assert.NotNull(row.DeletedAtUtc);

        // PostgreSQL keeps microseconds; the response carries the full value.
        Assert.Equal(
            archivedAtUtc,
            row.DeletedAtUtc.Value,
            TimeSpan.FromMilliseconds(1));

        Assert.Equal(StorefrontApiFixture.AdminSubject, row.DeletedBy);
        Assert.Equal(StorefrontApiFixture.AdminSubject, row.UpdatedBy);

        IReadOnlyList<OutboxRow> outbox = await ReadOutboxRowsAsync(
            productId,
            cancellationToken);

        Assert.Equal(
            [ProductCreatedEventType, ProductArchivedEventType],
            outbox.Select(message => message.Type));

        Assert.All(
            outbox,
            message => Assert.Equal(fixture.StoreA.TenantId, message.TenantId));

        Assert.Equal(StorefrontApiFixture.AdminSubject, outbox[1].ArchivedBy);
    }

    [Fact]
    public async Task DeactivateProduct_RemovesFromStorefront()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        using HttpClient client = fixture.CreateAdminClient(
            fixture.StoreA.HostName);

        using HttpClient storefront = fixture.CreateClient(
            fixture.StoreA.HostName);

        Guid productId = await CreateVisibleProductAsync(
            client,
            storefront,
            cancellationToken);

        using HttpResponseMessage deactivated = await client.PostAsync(
            $"{ProductsPath}/{productId}/deactivate",
            content: null,
            cancellationToken);

        await EnsureStatusAsync(
            deactivated,
            HttpStatusCode.OK,
            cancellationToken);

        using JsonDocument deactivatedBody = await ReadJsonAsync(
            deactivated,
            cancellationToken);

        Assert.Equal(
            productId,
            deactivatedBody.RootElement.GetProperty("productId").GetGuid());

        Assert.Equal(
            "Inactive",
            deactivatedBody.RootElement.GetProperty("status").GetString());

        Assert.Equal(
            HttpStatusCode.NotFound,
            await GetStatusAsync(
                storefront,
                $"{StorefrontProductsPath}/{productId}",
                cancellationToken));

        Assert.DoesNotContain(
            productId,
            await ReadStorefrontProductIdsAsync(storefront, cancellationToken));

        // Unlike archiving, deactivation keeps the product readable by admins.
        using HttpResponseMessage read = await client.GetAsync(
            $"{ProductsPath}/{productId}",
            cancellationToken);

        await EnsureStatusAsync(read, HttpStatusCode.OK, cancellationToken);

        using JsonDocument readBody = await ReadJsonAsync(
            read,
            cancellationToken);

        Assert.Equal(
            "Inactive",
            readBody.RootElement.GetProperty("status").GetString());

        ProductRow row = await ReadProductRowAsync(
            productId,
            cancellationToken);

        Assert.Equal("Inactive", row.Status);
        Assert.False(row.IsDeleted);
        Assert.Equal(StorefrontApiFixture.AdminSubject, row.UpdatedBy);

        // Deactivation raises no event. A new event type without an
        // integration contract would be dead-lettered by the worker.
        OutboxRow created = Assert.Single(
            await ReadOutboxRowsAsync(productId, cancellationToken));

        Assert.Equal(ProductCreatedEventType, created.Type);
    }

    [Fact]
    public async Task CreateProduct_InvalidPayload_Returns400ProblemDetails()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        using HttpClient client = fixture.CreateAdminClient(
            fixture.StoreA.HostName);

        (long Products, long OutboxMessages) before =
            await CountTenantRowsAsync(cancellationToken);

        // The name is valid, so each error belongs to one field.
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            ProductsPath,
            new
            {
                productTypeId = Guid.Empty,
                defaultLanguage = "en",
                nameTranslations = new Dictionary<string, string>
                {
                    ["en"] = "Desk lamp"
                },
                priceAmount = -1m,
                currency = "AZ"
            },
            cancellationToken);

        await EnsureStatusAsync(
            response,
            HttpStatusCode.BadRequest,
            cancellationToken);

        Assert.Equal(
            "application/problem+json",
            response.Content.Headers.ContentType?.MediaType);

        using JsonDocument body = await ReadJsonAsync(
            response,
            cancellationToken);

        JsonElement problem = body.RootElement;

        Assert.Equal(
            "/problems/validation",
            problem.GetProperty("type").GetString());

        Assert.Equal(400, problem.GetProperty("status").GetInt32());
        Assert.Equal(ProductsPath, problem.GetProperty("instance").GetString());

        JsonElement errors = problem.GetProperty("errors");

        Assert.Equal(
            ["Currency", "PriceAmount", "ProductTypeId"],
            errors.EnumerateObject()
                .Select(property => property.Name)
                .Order(StringComparer.Ordinal));

        Assert.Equal(
            "Product type ID cannot be empty.",
            Assert.Single(errors.GetProperty("ProductTypeId").EnumerateArray())
                .GetString());

        // Validation runs before the handler, so nothing was written.
        Assert.Equal(before, await CountTenantRowsAsync(cancellationToken));
    }

    private static async Task<Guid> CreateVisibleProductAsync(
        HttpClient client,
        HttpClient storefront,
        CancellationToken cancellationToken)
    {
        Guid productTypeId = await CreateProductTypeAsync(
            client,
            cancellationToken);

        Guid productId = await CreateProductAsync(
            client,
            productTypeId,
            cancellationToken);

        using HttpResponseMessage variant = await client.PostAsJsonAsync(
            $"{ProductsPath}/{productId}/variants",
            new
            {
                sku = $"LAMP-{Guid.NewGuid():N}",
                priceAmount = 25.5m,
                currency = "AZN",
                options = new { },
                isDefault = true
            },
            cancellationToken);

        Guid variantId = await ReadCreatedIdAsync(
            variant,
            "productVariantId",
            cancellationToken);

        await PostExpectingOkAsync(
            client,
            $"{ProductsPath}/{productId}/variants/{variantId}/activate",
            cancellationToken);

        await PostExpectingOkAsync(
            client,
            $"{ProductsPath}/{productId}/activate",
            cancellationToken);

        // The product is on the storefront before the change under test.
        Assert.Equal(
            HttpStatusCode.OK,
            await GetStatusAsync(
                storefront,
                $"{StorefrontProductsPath}/{productId}",
                cancellationToken));

        Assert.Contains(
            productId,
            await ReadStorefrontProductIdsAsync(storefront, cancellationToken));

        return productId;
    }

    private static async Task<Guid> CreateProductTypeAsync(
        HttpClient client,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            ProductTypesPath,
            new
            {
                code = $"lamp_{Guid.NewGuid():N}",
                isAssignable = true
            },
            cancellationToken);

        return await ReadCreatedIdAsync(
            response,
            "productTypeId",
            cancellationToken);
    }

    private static async Task<Guid> DefineAttributeAsync(
        HttpClient client,
        Guid productTypeId,
        string key,
        string dataType,
        int displayOrder,
        CancellationToken cancellationToken,
        string? measurementUnitFamily = null)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            $"{ProductTypesPath}/{productTypeId}/attributes",
            new
            {
                key,
                dataType,
                scope = "product_specification",
                isRequired = false,
                displayOrder,
                measurementUnitFamily
            },
            cancellationToken);

        return await ReadCreatedIdAsync(
            response,
            "attributeDefinitionId",
            cancellationToken);
    }

    private static async Task AddOptionAsync(
        HttpClient client,
        Guid productTypeId,
        Guid attributeDefinitionId,
        string code,
        int displayOrder,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            $"{ProductTypesPath}/{productTypeId}/attributes/" +
            $"{attributeDefinitionId}/options",
            new { code, displayOrder },
            cancellationToken);

        await ReadCreatedIdAsync(
            response,
            "attributeOptionId",
            cancellationToken);
    }

    private static async Task<Guid> CreateProductAsync(
        HttpClient client,
        Guid productTypeId,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            ProductsPath,
            new
            {
                productTypeId,
                defaultLanguage = "en",
                nameTranslations = new Dictionary<string, string>
                {
                    ["en"] = "Desk lamp",
                    ["az"] = "Stolüstü lampa"
                },
                priceAmount = 25.5m,
                currency = "AZN"
            },
            cancellationToken);

        Guid productId = await ReadCreatedIdAsync(
            response,
            "productId",
            cancellationToken);

        // CreatedAtRoute points at the read endpoint of the new product.
        Assert.EndsWith(
            $"{ProductsPath}/{productId}",
            response.Headers.Location?.OriginalString);

        return productId;
    }

    private static async Task PostExpectingOkAsync(
        HttpClient client,
        string path,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.PostAsync(
            path,
            content: null,
            cancellationToken);

        await EnsureStatusAsync(
            response,
            HttpStatusCode.OK,
            cancellationToken);
    }

    private static async Task<HttpStatusCode> GetStatusAsync(
        HttpClient client,
        string path,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(
            path,
            cancellationToken);

        return response.StatusCode;
    }

    private static async Task<IReadOnlyList<Guid>> ReadStorefrontProductIdsAsync(
        HttpClient storefront,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await storefront.GetAsync(
            $"{StorefrontProductsPath}?pageSize=100",
            cancellationToken);

        await EnsureStatusAsync(
            response,
            HttpStatusCode.OK,
            cancellationToken);

        using JsonDocument page = await ReadJsonAsync(
            response,
            cancellationToken);

        return [.. page.RootElement
            .GetProperty("items")
            .EnumerateArray()
            .Select(item => item.GetProperty("productId").GetGuid())];
    }

    private static async Task<Guid> ReadCreatedIdAsync(
        HttpResponseMessage response,
        string propertyName,
        CancellationToken cancellationToken)
    {
        await EnsureStatusAsync(
            response,
            HttpStatusCode.Created,
            cancellationToken);

        using JsonDocument body = await ReadJsonAsync(
            response,
            cancellationToken);

        return body.RootElement.GetProperty(propertyName).GetGuid();
    }

    // Shows the response body when the status is wrong, for example the
    // code of a business rule that rejected a request.
    private static async Task EnsureStatusAsync(
        HttpResponseMessage response,
        HttpStatusCode expected,
        CancellationToken cancellationToken)
    {
        if (response.StatusCode == expected)
        {
            return;
        }

        string body = await response.Content.ReadAsStringAsync(
            cancellationToken);

        Assert.Fail(
            $"Expected {(int)expected}, got {(int)response.StatusCode}: {body}");
    }

    private static async Task<JsonDocument> ReadJsonAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(
            cancellationToken);

        return await JsonDocument.ParseAsync(
            stream,
            cancellationToken: cancellationToken);
    }

    private static StringContent JsonBody(string json) =>
        new(json, Encoding.UTF8, "application/json");

    private static JsonElement TaggedValue(
        JsonElement specifications,
        string key,
        string expectedTag)
    {
        JsonElement value = specifications.GetProperty(key);

        Assert.Equal(expectedTag, value.GetProperty("t").GetString());

        return value.GetProperty("v");
    }

    private async Task<ProductRow> ReadProductRowAsync(
        Guid productId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                tenant_id,
                status,
                is_deleted,
                deleted_at_utc,
                deleted_by,
                created_by,
                updated_by
            FROM catalog.products
            WHERE id = @productId
            """;

        await using var connection = new NpgsqlConnection(
            fixture.AdminConnectionString);

        await connection.OpenAsync(cancellationToken);

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("productId", productId);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(
            cancellationToken);

        Assert.True(await reader.ReadAsync(cancellationToken));

        return new ProductRow(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetBoolean(2),
            reader.IsDBNull(3)
                ? null
                : reader.GetFieldValue<DateTimeOffset>(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6));
    }

    private async Task<IReadOnlyList<OutboxRow>> ReadOutboxRowsAsync(
        Guid productId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT type, tenant_id, content ->> 'archivedBy'
            FROM outbox.messages
            WHERE (content -> 'productId' ->> 'value')::uuid = @productId
            ORDER BY occurred_on_utc, id
            """;

        await using var connection = new NpgsqlConnection(
            fixture.AdminConnectionString);

        await connection.OpenAsync(cancellationToken);

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("productId", productId);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(
            cancellationToken);

        List<OutboxRow> rows = [];

        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new OutboxRow(
                reader.GetString(0),
                reader.GetGuid(1),
                reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return rows;
    }

    private async Task<(long Products, long OutboxMessages)> CountTenantRowsAsync(
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                (SELECT count(*) FROM catalog.products
                 WHERE tenant_id = @tenantId),
                (SELECT count(*) FROM outbox.messages
                 WHERE tenant_id = @tenantId)
            """;

        await using var connection = new NpgsqlConnection(
            fixture.AdminConnectionString);

        await connection.OpenAsync(cancellationToken);

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("tenantId", fixture.StoreA.TenantId);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(
            cancellationToken);

        Assert.True(await reader.ReadAsync(cancellationToken));

        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private sealed record ProductRow(
        Guid TenantId,
        string Status,
        bool IsDeleted,
        DateTimeOffset? DeletedAtUtc,
        string? DeletedBy,
        string? CreatedBy,
        string? UpdatedBy);

    private sealed record OutboxRow(
        string Type,
        Guid TenantId,
        string? ArchivedBy);
}
