using SmartSolar.Modules.Common.Notifications;
using SmartSolar.Modules.Common.Paging;
using SmartSolar.Modules.Common.Persistence;

namespace SmartSolar.Modules.Warranty;

public sealed record FaultFilter(string? Scope, bool? Active, string? Search);

public sealed record PolicyFilter(string? Category, Guid? ProductId, string? Status);

/// <summary>A quotation line as the warranty schedule needs it (the product type is read from the catalog row of the line's product).</summary>
public sealed record ScheduleLine(int LineNumber, Guid? ProductId, string? Sku, string Name, string? Brand, string? Model, decimal Quantity, string? ProductType,
    int? CatalogWarrantyMonths, decimal? RatedPowerW = null);

/// <summary>Persistence of the structured warranty data (fault catalog, policy versions, contract warranty schedules).</summary>
public interface IWarrantyUnitOfWork : ITransactionalUnitOfWork, IInAppNotificationWriter
{
    Task<DiagnosticFault?> FindFaultAsync(Guid faultId, bool track, CancellationToken cancellationToken);
    Task<DiagnosticFault?> FindFaultByCodeAsync(string code, CancellationToken cancellationToken);
    Task<IReadOnlyList<DiagnosticFault>> ListFaultsAsync(IReadOnlyCollection<Guid> faultIds, CancellationToken cancellationToken);
    Task<PagedResult<DiagnosticFault>> PageFaultsAsync(FaultFilter filter, PageRequest page, CancellationToken cancellationToken);
    void AddFault(DiagnosticFault fault);

    Task<WarrantyPolicy?> FindPolicyAsync(Guid policyId, bool track, CancellationToken cancellationToken);
    Task<PagedResult<WarrantyPolicy>> PagePoliciesAsync(PolicyFilter filter, PageRequest page, CancellationToken cancellationToken);
    Task<int> MaxPolicyVersionAsync(string policyKey, CancellationToken cancellationToken);
    Task<WarrantyPolicy?> FindActivePolicyAsync(string policyKey, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<WarrantyPolicy>> ListActivePoliciesAsync(IReadOnlyCollection<string> policyKeys, CancellationToken cancellationToken);
    Task<IReadOnlyList<WarrantyPolicyFault>> ListPolicyFaultsAsync(IReadOnlyCollection<Guid> policyIds, bool track, CancellationToken cancellationToken);
    void AddPolicy(WarrantyPolicy policy);
    void AddPolicyFault(WarrantyPolicyFault fault);
    void RemovePolicyFaults(IEnumerable<WarrantyPolicyFault> faults);

    /// <summary>Row lock on the policy family (PostgreSQL advisory transaction lock): activation and version creation of one family run one at a time.</summary>
    Task LockPolicyKeyAsync(string policyKey, CancellationToken cancellationToken);

    Task<bool> ProductExistsAsync(Guid productId, CancellationToken cancellationToken);
    Task<string?> GetProductTypeAsync(Guid productId, CancellationToken cancellationToken);

    /// <summary>The contract's own schedule lines (LINE:n and INSTALLATION); repair and replacement commitments are read by id.</summary>
    Task<IReadOnlyList<ContractWarrantyItem>> ListContractItemsAsync(Guid contractId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ContractWarrantyItem>> ListContractItemsByIdsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<ScheduleLine>> ListScheduleLinesAsync(Guid quotationId, CancellationToken cancellationToken);
    void AddContractItem(ContractWarrantyItem item);
    Task RemoveContractItemsAsync(Guid contractId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Guid>> ListActiveUserIdsWithRoleAsync(string roleCode, CancellationToken cancellationToken);
    Task<bool> IsActiveUserWithRoleAsync(Guid userId, string roleCode, CancellationToken cancellationToken);

    /// <summary>The scope list (<see cref="DiagnosticFault.AppliesTo"/>) of every active fault code (readiness).</summary>
    Task<IReadOnlyList<string>> ListActiveFaultScopesAsync(CancellationToken cancellationToken);
    /// <summary>Active, not deleted catalog products of the tracked equipment types (SOLAR_PANEL, INVERTER, BATTERY, METER).</summary>
    Task<IReadOnlyList<TrackedProductFact>> ListActiveTrackedProductsAsync(CancellationToken cancellationToken);
}

/// <summary>Business V3 role ownership checked inside handlers (the route attribute is not the only guard).</summary>
public static class ActorRoles
{
    public const string ForbiddenCode = Common.Results.CommonErrorCodes.Forbidden;

    /// <summary>Null when <paramref name="userId"/> is an active <paramref name="role"/> (or no checker is wired, e.g. isolated unit use).</summary>
    public static async Task<Common.Results.OperationResult<bool>?> RequireAsync(IWarrantyUnitOfWork? roles, Guid userId, string role, CancellationToken token)
        => roles is null || await roles.IsActiveUserWithRoleAsync(userId, role, token) ? null
            : Common.Results.OperationResult<bool>.Fail(ForbiddenCode, $"Only an active {role} can perform this step.");
}
