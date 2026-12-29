using CommerceCore.Bootstrap;
using CommerceCore.Persistence.IntegrationTests.Infrastructure;
using CommerceCore.Platform.ControlPlane.Entities;
using Microsoft.EntityFrameworkCore;

namespace CommerceCore.Persistence.IntegrationTests.MultiTenancy;

[Collection(nameof(PostgreSqlCollection))]
public sealed class TenantProvisionerIntegrationTests(PostgreSqlFixture fixture)
{
    [Fact]
    public async Task ProvisionAsync_FirstRun_CreatesTenantStorefrontAndAdminMembership()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        // Not the defaults of the entities, so a value that is not passed on shows.
        TenantProvisioningRequest request =
            CreateRequest() with { MarketCode = "TR", DefaultLocale = "tr-TR" };

        TenantProvisioningResult result = await ProvisionAsync(request);

        await using CommerceCoreDbContext dbContext = CreateAdminDbContext();

        Tenant tenant = await dbContext.Tenants.SingleAsync(
            item => item.Slug == request.TenantSlug,
            cancellationToken);

        Assert.Equal(result.TenantId, tenant.Id);
        Assert.Equal(request.TenantName, tenant.Name);
        Assert.Equal(TenantStatuses.Active, tenant.Status);

        Storefront storefront = await dbContext.Storefronts.SingleAsync(
            item => item.HostName == request.HostName,
            cancellationToken);

        Assert.Equal(tenant.Id, storefront.TenantId);
        Assert.Equal("TR", storefront.MarketCode);
        Assert.Equal("tr-TR", storefront.DefaultLocale);
        Assert.True(storefront.IsActive);

        TenantMembership membership = await dbContext.TenantMemberships.SingleAsync(
            item => item.UserSubject == request.AdminSubject,
            cancellationToken);

        Assert.Equal(tenant.Id, membership.TenantId);
        Assert.Equal(TenantMembershipRoles.Admin, membership.Role);
        Assert.Equal(TenantMembershipStatuses.Active, membership.Status);
    }

    [Fact]
    public async Task ProvisionAsync_IdenticalRerun_ReturnsSameTenantAndChangesNothing()
    {
        TenantProvisioningRequest request = CreateRequest();
        TenantProvisioningResult firstRun = await ProvisionAsync(request);
        string[] rows = await ReadPlatformRowsAsync();

        TenantProvisioningResult secondRun = await ProvisionAsync(request);

        Assert.Equal(firstRun, secondRun);
        Assert.Equal(rows, await ReadPlatformRowsAsync());
    }

    [Fact]
    public async Task ProvisionAsync_SlugOfTenantWithAnotherName_ThrowsAndChangesNothing()
    {
        TenantProvisioningRequest existing = CreateRequest();
        await ProvisionAsync(existing);

        // Names are compared ordinally, so another casing is another name.
        await AssertRejectedAsync(
            CreateRequest() with
            {
                TenantSlug = existing.TenantSlug,
                TenantName = existing.TenantName.ToUpperInvariant()
            },
            $"Tenant slug '{existing.TenantSlug}' already belongs to another name.");
    }

    [Theory]
    [InlineData("TR", "az-AZ")]
    [InlineData("AZ", "tr-TR")]
    public async Task ProvisionAsync_HostWithAnotherMarketOrLocale_ThrowsAndChangesNothing(
        string marketCode,
        string defaultLocale)
    {
        TenantProvisioningRequest existing = CreateRequest();
        await ProvisionAsync(existing);

        await AssertRejectedAsync(
            existing with { MarketCode = marketCode, DefaultLocale = defaultLocale },
            $"Storefront host '{existing.HostName}' already has incompatible settings.");
    }

    [Fact]
    public async Task ProvisionAsync_HostOfInactiveStorefront_ThrowsAndChangesNothing()
    {
        TenantProvisioningRequest existing = CreateRequest();
        await ProvisionAsync(existing);

        await using (CommerceCoreDbContext dbContext = CreateAdminDbContext())
        {
            Storefront storefront = await dbContext.Storefronts.SingleAsync(
                item => item.HostName == existing.HostName,
                TestContext.Current.CancellationToken);

            storefront.Deactivate();
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await AssertRejectedAsync(
            existing,
            $"Storefront host '{existing.HostName}' already has incompatible settings.");
    }

    [Fact]
    public async Task ProvisionAsync_HostOfAnotherTenant_ThrowsAndChangesNothing()
    {
        TenantProvisioningRequest existing = CreateRequest();
        await ProvisionAsync(existing);

        await AssertRejectedAsync(
            CreateRequest() with { HostName = existing.HostName },
            $"Storefront host '{existing.HostName}' already has incompatible settings.");
    }

    [Theory]
    [InlineData(false, TenantMembershipStatuses.Active)]
    [InlineData(false, TenantMembershipStatuses.Inactive)]
    [InlineData(true, TenantMembershipStatuses.Active)]
    public async Task ProvisionAsync_AdminSubjectOfAnotherTenant_ThrowsAndChangesNothing(
        bool isAdminOfThisTenant,
        string statusInOtherTenant)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        TenantProvisioningRequest request = CreateRequest();

        if (isAdminOfThisTenant)
        {
            await ProvisionAsync(request);
        }

        await fixture.CreateMembershipAsync(
            await fixture.CreateTenantAsync(cancellationToken),
            request.AdminSubject,
            TenantMembershipRoles.Admin,
            statusInOtherTenant,
            cancellationToken);

        await AssertRejectedAsync(
            request,
            $"User subject '{request.AdminSubject}' already belongs to another tenant.");
    }

    [Theory]
    [InlineData("Viewer", TenantMembershipStatuses.Active)]
    [InlineData(TenantMembershipRoles.Admin, TenantMembershipStatuses.Inactive)]
    public async Task ProvisionAsync_IncompatibleMembership_ThrowsAndChangesNothing(
        string role,
        string status)
    {
        TenantProvisioningRequest existing = CreateRequest();
        TenantProvisioningResult result = await ProvisionAsync(existing);
        string subject = $"member-of-{existing.TenantSlug}";

        await fixture.CreateMembershipAsync(
            result.TenantId,
            subject,
            role,
            status,
            TestContext.Current.CancellationToken);

        await AssertRejectedAsync(
            existing with { AdminSubject = subject },
            $"User subject '{subject}' already has incompatible membership.");
    }

    private static TenantProvisioningRequest CreateRequest()
    {
        string suffix = Guid.NewGuid().ToString("N");

        return new TenantProvisioningRequest(
            TenantSlug: $"provision-{suffix}",
            TenantName: $"Provision {suffix}",
            HostName: $"provision-{suffix}.example.com",
            MarketCode: "AZ",
            DefaultLocale: "az-AZ",
            AdminSubject: $"admin-{suffix}");
    }

    // The admin connection without interceptors, as Program.cs builds it.
    private CommerceCoreDbContext CreateAdminDbContext() =>
        new(new DbContextOptionsBuilder<CommerceCoreDbContext>()
            .UseNpgsql(fixture.AdminConnectionString)
            .Options);

    private async Task<TenantProvisioningResult> ProvisionAsync(
        TenantProvisioningRequest request)
    {
        await using CommerceCoreDbContext dbContext = CreateAdminDbContext();

        return await new TenantProvisioner(dbContext)
            .ProvisionAsync(request, TestContext.Current.CancellationToken);
    }

    private async Task AssertRejectedAsync(
        TenantProvisioningRequest request,
        string expectedMessage)
    {
        string[] rows = await ReadPlatformRowsAsync();

        InvalidOperationException exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => ProvisionAsync(request));

        Assert.Equal(expectedMessage, exception.Message);
        Assert.Equal(rows, await ReadPlatformRowsAsync());
    }

    private async Task<string[]> ReadPlatformRowsAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await using CommerceCoreDbContext dbContext = CreateAdminDbContext();

        Tenant[] tenants = await dbContext.Tenants
            .OrderBy(item => item.Id)
            .ToArrayAsync(cancellationToken);

        Storefront[] storefronts = await dbContext.Storefronts
            .OrderBy(item => item.Id)
            .ToArrayAsync(cancellationToken);

        TenantMembership[] memberships = await dbContext.TenantMemberships
            .OrderBy(item => item.TenantId)
            .ThenBy(item => item.UserSubject)
            .ToArrayAsync(cancellationToken);

        return
        [
            .. tenants.Select(item =>
                $"tenant {item.Id} {item.Slug} {item.Name} {item.Status} {item.CreatedAtUtc:O}"),
            .. storefronts.Select(item =>
                $"storefront {item.Id} {item.TenantId} {item.HostName} " +
                $"{item.MarketCode} {item.DefaultLocale} {item.IsActive}"),
            .. memberships.Select(item =>
                $"membership {item.TenantId} {item.UserSubject} {item.Role} {item.Status}")
        ];
    }
}
