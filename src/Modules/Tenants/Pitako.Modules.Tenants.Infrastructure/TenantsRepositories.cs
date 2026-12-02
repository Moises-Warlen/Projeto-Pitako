using Microsoft.EntityFrameworkCore;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Domain;

namespace Pitako.Modules.Tenants.Infrastructure;

public sealed class EfTenantRepository(TenantsDbContext db) : ITenantRepository
{
    public Task<Tenant?> FindByIdAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken);

    public Task<Tenant?> FindBySlugAsync(string slug, CancellationToken cancellationToken = default) =>
        db.Tenants.FirstOrDefaultAsync(t => t.Slug == slug.Trim().ToLowerInvariant(), cancellationToken);

    public async Task<IReadOnlyList<Tenant>> ListAllAsync(CancellationToken cancellationToken = default) =>
        await db.Tenants.OrderBy(t => t.TradeName).ToListAsync(cancellationToken);

    public async Task<(IReadOnlyList<Tenant> Items, int TotalCount)> SearchPagedAsync(
        string? search,
        TenantStatus? status,
        string? segmentCode,
        Guid? customerAccountId,
        IReadOnlyCollection<Guid>? includeTenantIds,
        IReadOnlyCollection<Guid>? excludeTenantIds,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var query = db.Tenants.AsNoTracking().AsQueryable();

        if (status.HasValue)
            query = query.Where(t => t.Status == status.Value);

        if (!string.IsNullOrWhiteSpace(segmentCode))
        {
            var seg = segmentCode.Trim().ToLowerInvariant();
            query = query.Where(t => t.SegmentCode == seg);
        }

        if (customerAccountId.HasValue)
            query = query.Where(t => t.CustomerAccountId == customerAccountId.Value);

        if (includeTenantIds is not null)
        {
            if (includeTenantIds.Count == 0)
                return ([], 0);
            query = query.Where(t => includeTenantIds.Contains(t.Id));
        }

        if (excludeTenantIds is { Count: > 0 })
            query = query.Where(t => !excludeTenantIds.Contains(t.Id));

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        var cleanSearch = search?.Trim() ?? string.Empty;
        var searchDigits = new string(cleanSearch.Where(char.IsDigit).ToArray());

        // Busca com dígitos parciais de CNPJ (<14) avalia após pré-filtragem SQL pois Cnpj usa ValueConverter.
        if (searchDigits.Length is >= 2 and < 14)
        {
            var candidates = await query.OrderBy(t => t.TradeName).ToListAsync(cancellationToken);
            var filtered = candidates.Where(t =>
                t.TradeName.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase) ||
                t.LegalName.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase) ||
                t.Slug.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase) ||
                t.Cnpj.Digits.Contains(searchDigits, StringComparison.Ordinal)).ToList();

            var total = filtered.Count;
            var pageItems = filtered.Skip((safePage - 1) * safeSize).Take(safeSize).ToList();
            return (pageItems, total);
        }

        if (!string.IsNullOrWhiteSpace(cleanSearch))
        {
            var pattern = $"%{cleanSearch}%";
            if (searchDigits.Length == 14 && Pitako.SharedKernel.ValueObjects.Cnpj.Create(searchDigits) is { IsSuccess: true } exactCnpj)
            {
                var cnpjVal = exactCnpj.Value;
                query = query.Where(t =>
                    EF.Functions.Like(t.TradeName, pattern) ||
                    EF.Functions.Like(t.LegalName, pattern) ||
                    EF.Functions.Like(t.Slug, pattern) ||
                    t.Cnpj == cnpjVal);
            }
            else
            {
                query = query.Where(t =>
                    EF.Functions.Like(t.TradeName, pattern) ||
                    EF.Functions.Like(t.LegalName, pattern) ||
                    EF.Functions.Like(t.Slug, pattern) ||
                    EF.Functions.Like(t.SegmentCode, pattern));
            }
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(t => t.TradeName)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    public Task<int> CountByCustomerAccountAsync(Guid customerAccountId, CancellationToken cancellationToken = default) =>
        db.Tenants.CountAsync(t => t.CustomerAccountId == customerAccountId && t.Status != TenantStatus.Cancelled, cancellationToken);

    public async Task AddAsync(Tenant tenant, CancellationToken cancellationToken = default) =>
        await db.Tenants.AddAsync(tenant, cancellationToken);

    public async Task RemoveWithChildrenAsync(Tenant tenant, CancellationToken cancellationToken = default)
    {
        var units = await db.StoreUnits.IgnoreQueryFilters().Where(u => u.TenantId == tenant.Id).ToListAsync(cancellationToken);
        var identities = await db.StoreVisualIdentities.IgnoreQueryFilters().Include(i => i.Banners).Where(i => i.TenantId == tenant.Id).ToListAsync(cancellationToken);
        if (units.Count > 0) db.StoreUnits.RemoveRange(units);
        if (identities.Count > 0) db.StoreVisualIdentities.RemoveRange(identities);
        db.Tenants.Remove(tenant);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfStoreUnitRepository(TenantsDbContext db) : IStoreUnitRepository
{
    public Task<StoreUnit?> FindByIdAsync(Guid unitId, CancellationToken cancellationToken = default) =>
        db.StoreUnits.FirstOrDefaultAsync(u => u.Id == unitId, cancellationToken);

    public async Task<int> CountByCustomerAccountAsync(Guid customerAccountId, CancellationToken cancellationToken = default)
    {
        var tenantIds = await db.Tenants
            .Where(t => t.CustomerAccountId == customerAccountId && t.Status != TenantStatus.Cancelled)
            .Select(t => t.Id)
            .ToListAsync(cancellationToken);

        if (tenantIds.Count == 0)
            return 0;

        return await db.StoreUnits
            .IgnoreQueryFilters()
            .CountAsync(u => tenantIds.Contains(u.TenantId) && u.IsActive, cancellationToken);
    }

    public async Task<IReadOnlyList<StoreUnit>> ListCurrentTenantUnitsAsync(CancellationToken cancellationToken = default) =>
        await db.StoreUnits.OrderBy(u => u.Name).ToListAsync(cancellationToken);

    public async Task AddAsync(StoreUnit unit, CancellationToken cancellationToken = default) =>
        await db.StoreUnits.AddAsync(unit, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}

public sealed class EfStoreVisualIdentityRepository(TenantsDbContext db) : IStoreVisualIdentityRepository
{
    public Task<StoreVisualIdentity?> FindCurrentTenantIdentityAsync(CancellationToken cancellationToken = default) =>
        db.StoreVisualIdentities
            .Include(i => i.Banners)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<StoreVisualIdentity?> FindByTenantIdForPublicViewAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        db.StoreVisualIdentities
            .IgnoreQueryFilters()
            .Include(i => i.Banners)
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.TenantId == tenantId, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, StoreVisualSummary>> ListVisualSummariesByTenantIdsAsync(
        IReadOnlyCollection<Guid> tenantIds,
        CancellationToken cancellationToken = default)
    {
        if (tenantIds.Count == 0)
            return new Dictionary<Guid, StoreVisualSummary>();

        var rows = await db.StoreVisualIdentities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i => tenantIds.Contains(i.TenantId))
            .Select(i => new StoreVisualSummary(
                i.TenantId,
                i.PublishedLogoUrl,
                i.DraftLogoUrl,
                i.PublishedPrimaryColorHex))
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(r => r.TenantId);
    }

    public async Task AddAsync(StoreVisualIdentity identity, CancellationToken cancellationToken = default) =>
        await db.StoreVisualIdentities.AddAsync(identity, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        db.SaveChangesAsync(cancellationToken);
}
