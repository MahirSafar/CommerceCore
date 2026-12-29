using CommerceCore.Persistence;
using CommerceCore.Platform.Contracts;
using CommerceCore.Platform.ControlPlane.Entities;
using Microsoft.EntityFrameworkCore;

namespace CommerceCore.Bootstrap;

// Program.cs normalizes these values before it builds the request: slug and
// host name in lower case, market code in upper case.
internal sealed record TenantProvisioningRequest(
    string TenantSlug,
    string TenantName,
    string HostName,
    string MarketCode,
    string DefaultLocale,
    string AdminSubject);

internal sealed record TenantProvisioningResult(TenantId TenantId);

// Adds the tenant, storefront and admin membership that do not exist yet, and
// accepts existing ones that match the request. A conflict throws before
// anything is saved, so a rejected request changes nothing.
internal sealed class TenantProvisioner(CommerceCoreDbContext dbContext)
{
    public async Task<TenantProvisioningResult> ProvisionAsync(
        TenantProvisioningRequest request,
        CancellationToken cancellationToken)
    {
        await using var transaction =
            await dbContext.Database.BeginTransactionAsync(cancellationToken);

        Tenant tenant = await EnsureTenantAsync(request, cancellationToken);

        await EnsureStorefrontAsync(tenant.Id, request, cancellationToken);
        await EnsureAdminMembershipAsync(
            tenant.Id,
            request.AdminSubject,
            cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new TenantProvisioningResult(tenant.Id);
    }

    private async Task<Tenant> EnsureTenantAsync(
        TenantProvisioningRequest request,
        CancellationToken cancellationToken)
    {
        Tenant? tenant = await dbContext.Tenants.SingleOrDefaultAsync(
            item => item.Slug == request.TenantSlug,
            cancellationToken);

        if (tenant is null)
        {
            tenant = Tenant.Create(
                TenantId.New(),
                request.TenantSlug,
                request.TenantName);

            dbContext.Tenants.Add(tenant);
        }
        else if (!string.Equals(tenant.Name, request.TenantName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Tenant slug '{request.TenantSlug}' already belongs to another name.");
        }

        return tenant;
    }

    private async Task EnsureStorefrontAsync(
        TenantId tenantId,
        TenantProvisioningRequest request,
        CancellationToken cancellationToken)
    {
        Storefront? storefront = await dbContext.Storefronts.SingleOrDefaultAsync(
            item => item.HostName == request.HostName,
            cancellationToken);

        if (storefront is null)
        {
            dbContext.Storefronts.Add(Storefront.Create(
                StorefrontId.New(),
                tenantId,
                request.HostName,
                MarketId.From(request.MarketCode),
                request.DefaultLocale));
        }
        else if (storefront.TenantId != tenantId ||
                 storefront.MarketCode != request.MarketCode ||
                 storefront.DefaultLocale != request.DefaultLocale ||
                 !storefront.IsActive)
        {
            throw new InvalidOperationException(
                $"Storefront host '{request.HostName}' already has incompatible settings.");
        }
    }

    private async Task EnsureAdminMembershipAsync(
        TenantId tenantId,
        string adminSubject,
        CancellationToken cancellationToken)
    {
        bool hasMembershipForAnotherTenant =
            await dbContext.TenantMemberships.AnyAsync(
                item => item.UserSubject == adminSubject &&
                        item.TenantId != tenantId,
                cancellationToken);

        if (hasMembershipForAnotherTenant)
        {
            throw new InvalidOperationException(
                $"User subject '{adminSubject}' already belongs to another tenant.");
        }

        TenantMembership? membership =
            await dbContext.TenantMemberships.SingleOrDefaultAsync(
                item => item.TenantId == tenantId &&
                        item.UserSubject == adminSubject,
                cancellationToken);

        if (membership is null)
        {
            dbContext.TenantMemberships.Add(TenantMembership.Create(
                tenantId,
                adminSubject,
                TenantMembershipRoles.Admin));
        }
        else if (membership.Role != TenantMembershipRoles.Admin ||
                 membership.Status != TenantMembershipStatuses.Active)
        {
            throw new InvalidOperationException(
                $"User subject '{adminSubject}' already has incompatible membership.");
        }
    }
}
