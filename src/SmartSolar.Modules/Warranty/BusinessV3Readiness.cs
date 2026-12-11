using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;

namespace SmartSolar.Modules.Warranty;

public sealed record TrackedProductFact(Guid ProductId, string Sku, string Name, string ProductType);

public sealed record ReadinessCheck(string Code, bool Ready, string Detail);

public sealed record ProductWithoutPolicy(Guid ProductId, string Sku, string Name, string ProductType);

/// <summary>
/// Go-live configuration of Business V3 (read only; nothing is seeded): an active company signatory, the company identity printed on contracts, private storage
/// configured, active diagnostic fault codes for every active equipment scope and the installation workmanship, and valid active policies (manufacturer per active
/// tracked product, installation and repair workmanship) each listing at least one ACTIVE covered fault. <see cref="Operational"/> reports separately whether
/// storage writes and PDF rendering were actually verified — only by a generated finalized document, never by configuration alone.
/// </summary>
public sealed record BusinessV3ReadinessView(bool ConfigurationReady, IReadOnlyList<ReadinessCheck> Checks, IReadOnlyList<ReadinessCheck> Operational, int ActiveSignatories,
    int ActiveFaultCodes, IReadOnlyDictionary<string, int> ActiveFaultCodesByScope, IReadOnlyList<ProductWithoutPolicy> ProductsWithoutActivePolicy,
    IReadOnlyList<string> PoliciesWithoutActiveCoveredFault);

public sealed class BusinessV3ReadinessQuery(IWarrantyUnitOfWork warranty, IContractUnitOfWork contracts, ContractDocumentOptions documentOptions, IServerStorageObjects storage)
{
    public async Task<BusinessV3ReadinessView> GetAsync(CancellationToken cancellationToken)
    {
        var signatories = (await contracts.ListActiveSignatoryUserIdsAsync(cancellationToken)).Count;
        var faultScopes = await warranty.ListActiveFaultScopesAsync(cancellationToken);
        var byScope = FaultScopes.All.ToDictionary(s => s, s => faultScopes.Count(f => FaultScopes.Parse(f).Contains(s)));
        var products = await warranty.ListActiveTrackedProductsAsync(cancellationToken);
        // Every equipment scope actually sold (active tracked products) needs its own active fault codes, plus the installation workmanship scope.
        var requiredScopes = products.Select(p => WarrantyCatalogHandlers.AssetScopeOf(p.ProductType)).OfType<string>().Append(FaultScopes.Installation).Distinct().ToList();
        var scopesWithoutFaults = requiredScopes.Where(s => byScope.GetValueOrDefault(s) == 0).ToList();
        var keys = products.Select(p => WarrantyPolicy.KeyFor(WarrantyCategories.Manufacturer, p.ProductId))
            .Append(WarrantyCategories.InstallationWorkmanship).Append(WarrantyCategories.RepairWorkmanship).ToList();
        var activePolicies = await warranty.ListActivePoliciesAsync(keys, cancellationToken);
        var active = activePolicies.Select(p => p.PolicyKey).ToHashSet();
        // A policy is usable only if it lists at least one covered fault that is still active.
        var links = await warranty.ListPolicyFaultsAsync(activePolicies.Select(p => p.Id).ToList(), false, cancellationToken);
        var activeFaults = (await warranty.ListFaultsAsync(links.Select(l => l.FaultId).Distinct().ToList(), cancellationToken)).Where(f => f.IsActive).Select(f => f.Id).ToHashSet();
        var invalidPolicies = activePolicies.Where(p => !links.Any(l => l.PolicyId == p.Id && l.Treatment == FaultTreatments.Covered && activeFaults.Contains(l.FaultId)))
            .Select(p => $"{p.PolicyKey} v{p.Version}").ToList();
        var missing = products.Where(p => !active.Contains(WarrantyPolicy.KeyFor(WarrantyCategories.Manufacturer, p.ProductId)))
            .Select(p => new ProductWithoutPolicy(p.ProductId, p.Sku, p.Name, p.ProductType)).ToList();
        var checks = new List<ReadinessCheck>
        {
            new("COMPANY_SIGNATORY", signatories > 0, $"{signatories} active authorized company signatory account(s)"),
            new("COMPANY_IDENTITY", documentOptions.IsCompanyConfigured, "ContractDocument:Company LegalName and Address configured"),
            new("PRIVATE_STORAGE_CONFIGURED", storage.IsEnabled, "Server-side storage is configured (not proof that writes work: see operational checks)"),
            new("DIAGNOSTIC_FAULTS", scopesWithoutFaults.Count == 0,
                scopesWithoutFaults.Count == 0 ? $"active fault codes for every required scope ({string.Join(", ", requiredScopes)})"
                    : $"no active fault code for: {string.Join(", ", scopesWithoutFaults)}"),
            new("INSTALLATION_WORKMANSHIP_POLICY", active.Contains(WarrantyCategories.InstallationWorkmanship), "Active installation workmanship policy"),
            new("REPAIR_WORKMANSHIP_POLICY", active.Contains(WarrantyCategories.RepairWorkmanship), "Active repair workmanship policy"),
            new("MANUFACTURER_POLICIES", products.Count > 0 && missing.Count == 0,
                $"{products.Count - missing.Count} of {products.Count} active tracked-equipment products have an active manufacturer policy"),
            new("POLICY_FAULT_DEFINITIONS", invalidPolicies.Count == 0,
                invalidPolicies.Count == 0 ? "every active policy lists at least one active covered fault" : $"without an active covered fault: {string.Join(", ", invalidPolicies)}"),
        };
        var lastGenerated = await contracts.LatestGeneratedFinalDocumentAtAsync(cancellationToken);
        var operational = new List<ReadinessCheck>
        {
            new("STORAGE_WRITE_VERIFIED", lastGenerated is not null,
                lastGenerated is { } at ? $"a finalized PDF was stored and registered at {at:O}" : "NOT_VERIFIED: no finalized PDF has been stored yet"),
            new("PDF_RENDERING_VERIFIED", lastGenerated is not null,
                lastGenerated is { } at2 ? $"a finalized PDF was rendered at {at2:O}" : "NOT_VERIFIED: no finalized PDF has been rendered yet"),
        };
        return new BusinessV3ReadinessView(checks.All(c => c.Ready), checks, operational, signatories, faultScopes.Count, byScope, missing, invalidPolicies);
    }
}
