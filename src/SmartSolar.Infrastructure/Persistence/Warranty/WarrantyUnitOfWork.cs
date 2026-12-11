using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Common.Paging;
using SmartSolar.Modules.Identity.Enums;
using SmartSolar.Modules.Warranty;

namespace SmartSolar.Infrastructure.Persistence.Warranty;

/// <summary>EF persistence of the structured warranty data. Shares the scoped <see cref="AppDbContext"/> (and so the transaction) with the other units of work.</summary>
public sealed class WarrantyUnitOfWork(AppDbContext db) : TransactionalUnitOfWork(db), IWarrantyUnitOfWork
{
    public Task<DiagnosticFault?> FindFaultAsync(Guid faultId, bool track, CancellationToken cancellationToken)
        => (track ? Db.DiagnosticFaults : Db.DiagnosticFaults.AsNoTracking()).FirstOrDefaultAsync(f => f.Id == faultId, cancellationToken);

    public Task<DiagnosticFault?> FindFaultByCodeAsync(string code, CancellationToken cancellationToken)
        => Db.DiagnosticFaults.AsNoTracking().FirstOrDefaultAsync(f => f.Code == code, cancellationToken);

    public async Task<IReadOnlyList<DiagnosticFault>> ListFaultsAsync(IReadOnlyCollection<Guid> faultIds, CancellationToken cancellationToken)
        => faultIds.Count == 0 ? [] : await Db.DiagnosticFaults.AsNoTracking().Where(f => faultIds.Contains(f.Id)).ToListAsync(cancellationToken);

    public async Task<PagedResult<DiagnosticFault>> PageFaultsAsync(FaultFilter filter, PageRequest page, CancellationToken cancellationToken)
    {
        var query = Db.DiagnosticFaults.AsNoTracking();
        if (filter.Active is { } active) query = query.Where(f => f.IsActive == active);
        // applies_to is a short sorted comma list: match the whole scope token.
        if (filter.Scope is { } scope)
            query = query.Where(f => f.AppliesTo == scope || f.AppliesTo.StartsWith(scope + ",") || f.AppliesTo.EndsWith("," + scope) || f.AppliesTo.Contains("," + scope + ","));
        if (filter.Search is { } search)
        {
            var upper = search.ToUpper();
            query = query.Where(f => f.Code.Contains(upper) || f.Name.ToUpper().Contains(upper));
        }
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderBy(f => f.Code).Skip(page.Skip).Take(page.PageSize).ToListAsync(cancellationToken);
        return page.Result<DiagnosticFault>(rows, total);
    }

    public void AddFault(DiagnosticFault fault) => Db.DiagnosticFaults.Add(fault);

    public Task<WarrantyPolicy?> FindPolicyAsync(Guid policyId, bool track, CancellationToken cancellationToken)
        => (track ? Db.WarrantyPolicies : Db.WarrantyPolicies.AsNoTracking()).FirstOrDefaultAsync(p => p.Id == policyId, cancellationToken);

    public async Task<PagedResult<WarrantyPolicy>> PagePoliciesAsync(PolicyFilter filter, PageRequest page, CancellationToken cancellationToken)
    {
        var query = Db.WarrantyPolicies.AsNoTracking();
        if (filter.Category is { } category) query = query.Where(p => p.Category == category);
        if (filter.ProductId is { } productId) query = query.Where(p => p.ProductId == productId);
        if (filter.Status is { } status) query = query.Where(p => p.Status == status);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderBy(p => p.PolicyKey).ThenByDescending(p => p.Version).Skip(page.Skip).Take(page.PageSize).ToListAsync(cancellationToken);
        return page.Result<WarrantyPolicy>(rows, total);
    }

    public async Task<int> MaxPolicyVersionAsync(string policyKey, CancellationToken cancellationToken)
        => await Db.WarrantyPolicies.Where(p => p.PolicyKey == policyKey).MaxAsync(p => (int?)p.Version, cancellationToken) ?? 0;

    public Task<WarrantyPolicy?> FindActivePolicyAsync(string policyKey, bool track, CancellationToken cancellationToken)
        => (track ? Db.WarrantyPolicies : Db.WarrantyPolicies.AsNoTracking())
            .FirstOrDefaultAsync(p => p.PolicyKey == policyKey && p.Status == WarrantyPolicyStatuses.Active, cancellationToken);

    public async Task<IReadOnlyList<WarrantyPolicy>> ListActivePoliciesAsync(IReadOnlyCollection<string> policyKeys, CancellationToken cancellationToken)
        => policyKeys.Count == 0 ? []
            : await Db.WarrantyPolicies.AsNoTracking().Where(p => policyKeys.Contains(p.PolicyKey) && p.Status == WarrantyPolicyStatuses.Active).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<WarrantyPolicyFault>> ListPolicyFaultsAsync(IReadOnlyCollection<Guid> policyIds, bool track, CancellationToken cancellationToken)
        => policyIds.Count == 0 ? []
            : await (track ? Db.WarrantyPolicyFaults : Db.WarrantyPolicyFaults.AsNoTracking()).Where(f => policyIds.Contains(f.PolicyId)).ToListAsync(cancellationToken);

    public void AddPolicy(WarrantyPolicy policy) => Db.WarrantyPolicies.Add(policy);
    public void AddPolicyFault(WarrantyPolicyFault fault) => Db.WarrantyPolicyFaults.Add(fault);
    public void RemovePolicyFaults(IEnumerable<WarrantyPolicyFault> faults) => Db.WarrantyPolicyFaults.RemoveRange(faults);

    public async Task LockPolicyKeyAsync(string policyKey, CancellationToken cancellationToken)
    {
        // SQLite serialises writers itself; PostgreSQL: a transaction-scoped advisory lock on the family key.
        if (Db.Database.IsNpgsql())
            await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"warranty_policy:" + policyKey}))", cancellationToken);
    }

    public Task<bool> ProductExistsAsync(Guid productId, CancellationToken cancellationToken)
        => Db.Products.AsNoTracking().AnyAsync(p => p.Id == productId && p.DeletedAt == null, cancellationToken);

    public Task<string?> GetProductTypeAsync(Guid productId, CancellationToken cancellationToken)
        => Db.Products.AsNoTracking().Where(p => p.Id == productId).Select(p => p.ProductType).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<ContractWarrantyItem>> ListContractItemsAsync(Guid contractId, CancellationToken cancellationToken)
        => (await Db.ContractWarrantyItems.AsNoTracking()
                .Where(i => i.ContractId == contractId && (i.LineKey == ContractWarrantySchedule.InstallationLineKey || i.LineKey.StartsWith("LINE:")))
                .ToListAsync(cancellationToken))
            .Concat(Db.ContractWarrantyItems.Local.Where(i => i.ContractId == contractId && Db.Entry(i).State == EntityState.Added && ContractWarrantySchedule.IsContractLine(i)))
            .DistinctBy(i => i.Id).OrderBy(i => i.LineNumber ?? int.MaxValue).ToList();

    public async Task<IReadOnlyList<ContractWarrantyItem>> ListContractItemsByIdsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
        => itemIds.Count == 0 ? [] : await Db.ContractWarrantyItems.AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ScheduleLine>> ListScheduleLinesAsync(Guid quotationId, CancellationToken cancellationToken)
        => await (from l in Db.QuotationLines.AsNoTracking()
                  where l.QuotationId == quotationId
                  join p in Db.Products.AsNoTracking() on l.ProductId equals p.Id into products
                  from p in products.DefaultIfEmpty()
                  orderby l.LineNumber
                  select new ScheduleLine(l.LineNumber, l.ProductId, l.Sku, l.Name, l.Brand, l.Model, l.Quantity, p == null ? null : p.ProductType,
                      p == null ? null : p.WarrantyMonth, p == null ? null : p.RatedPowerW))
            .ToListAsync(cancellationToken);

    public void AddContractItem(ContractWarrantyItem item) => Db.ContractWarrantyItems.Add(item);

    public async Task RemoveContractItemsAsync(Guid contractId, CancellationToken cancellationToken)
        // Only the contract's own schedule (equipment + installation workmanship): repair / replacement commitments added after signing are never removed.
        => Db.ContractWarrantyItems.RemoveRange(await Db.ContractWarrantyItems
            .Where(i => i.ContractId == contractId && (i.LineKey == ContractWarrantySchedule.InstallationLineKey || i.LineKey.StartsWith("LINE:")))
            .ToListAsync(cancellationToken));

    public async Task<IReadOnlyList<string>> ListActiveFaultScopesAsync(CancellationToken cancellationToken)
        => await Db.DiagnosticFaults.AsNoTracking().Where(f => f.IsActive).Select(f => f.AppliesTo).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TrackedProductFact>> ListActiveTrackedProductsAsync(CancellationToken cancellationToken)
    {
        var types = SmartSolar.Modules.Catalog.Constants.ProductTypes.TrackedEquipmentTypes.ToList();
        return (await Db.Products.AsNoTracking()
                .Where(p => p.DeletedAt == null && p.Status == SmartSolar.Modules.Catalog.Enums.ProductStatus.Active)
                .Select(p => new { p.Id, p.Sku, p.Name, p.ProductType }).ToListAsync(cancellationToken))
            .Where(p => types.Contains(SmartSolar.Modules.Catalog.Constants.ProductTypes.Normalize(p.ProductType)))
            .Select(p => new TrackedProductFact(p.Id, p.Sku, p.Name, p.ProductType)).OrderBy(p => p.Sku).ToList();
    }

    public Task<bool> IsActiveUserWithRoleAsync(Guid userId, string roleCode, CancellationToken cancellationToken)
        => Db.UserAccounts.AsNoTracking()
            .AnyAsync(u => u.Id == userId && u.DeletedAt == null && u.Status == UserStatus.Active && u.UserRoles.Any(r => r.Role.Code == roleCode), cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListActiveUserIdsWithRoleAsync(string roleCode, CancellationToken cancellationToken)
        => await Db.UserAccounts.AsNoTracking()
            .Where(u => u.DeletedAt == null && u.Status == UserStatus.Active && u.UserRoles.Any(r => r.Role.Code == roleCode))
            .OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(cancellationToken);
}
