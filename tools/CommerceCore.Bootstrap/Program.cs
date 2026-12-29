using CommerceCore.Bootstrap;
using CommerceCore.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

try
{
    IConfiguration configuration = new ConfigurationBuilder()
        .AddUserSecrets<Program>(optional: false)
        .AddEnvironmentVariables(prefix: "COMMERCECORE_BOOTSTRAP_")
        .Build();

    string connectionString = Required(
        configuration,
        "ConnectionStrings:CommerceCoreDatabase");

    var request = new TenantProvisioningRequest(
        TenantSlug: TenantSlug(Required(configuration, "TENANT_SLUG")),
        TenantName: Required(configuration, "TENANT_NAME"),
        HostName: HostName(Required(configuration, "HOST_NAME")),
        MarketCode: Optional(configuration, "MARKET_CODE", "AZ")
            .ToUpperInvariant(),
        DefaultLocale: Optional(configuration, "DEFAULT_LOCALE", "az-AZ"),
        AdminSubject: Required(configuration, "ADMIN_SUBJECT"));

    var options = new DbContextOptionsBuilder<CommerceCoreDbContext>()
        .UseNpgsql(connectionString)
        .Options;

    await using var dbContext = new CommerceCoreDbContext(options);

    string[] pendingMigrations = [
        .. await dbContext.Database.GetPendingMigrationsAsync()
    ];

    if (pendingMigrations.Length > 0)
    {
        throw new InvalidOperationException(
            "Database has pending migrations. Apply migrations before bootstrapping.");
    }

    TenantProvisioningResult result = await new TenantProvisioner(dbContext)
        .ProvisionAsync(request, CancellationToken.None);

    Console.WriteLine(
        $"Bootstrap completed. TenantId={result.TenantId}; Host={request.HostName}");
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Bootstrap failed: {exception.Message}");
    return 1;
}

static string Required(IConfiguration configuration, string key)
{
    string? value = configuration[key]?.Trim();

    return string.IsNullOrWhiteSpace(value)
        ? throw new InvalidOperationException(
            $"Required configuration '{key}' was not supplied.")
        : value;
}

static string Optional(
    IConfiguration configuration,
    string key,
    string defaultValue) =>
    string.IsNullOrWhiteSpace(configuration[key])
        ? defaultValue
        : configuration[key]!.Trim();

static string TenantSlug(string value)
{
    string slug = value.Trim().ToLowerInvariant();

    if (slug.Length is < 3 or > 100 ||
        slug.Any(character =>
            !char.IsAsciiLetterOrDigit(character) && character != '-'))
    {
        throw new InvalidOperationException(
            "TENANT_SLUG must be 3–100 lowercase letters, digits, or hyphens.");
    }

    return slug;
}

static string HostName(string value)
{
    string hostName = value.Trim().TrimEnd('.').ToLowerInvariant();

    if (hostName.Length is 0 or > 255 ||
        Uri.CheckHostName(hostName) == UriHostNameType.Unknown)
    {
        throw new InvalidOperationException(
            "HOST_NAME must be a valid host name without protocol or port.");
    }

    return hostName;
}