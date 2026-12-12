using System.Text.Json;
using SmartSolar.Modules.Catalog.Constants;

namespace SmartSolar.Modules.Warranty;

/// <summary>
/// Builds a contract's warranty schedule from its quotation lines and the ACTIVE policy versions: one row per tracked-equipment line (manufacturer warranty)
/// and one for the installation workmanship. A line without an active policy gets an explicit POLICY_MISSING row (never a guessed policy). Runs inside the
/// caller's transaction; only allowed while the contract is an unsigned draft whose technical review is not approved (the caller checks).
/// </summary>
public static class ContractWarrantySchedule
{
    public const string InstallationLineKey = "INSTALLATION";
    /// <summary>Repair-workmanship commitment of a service item (snapshotted at quotation / authorization).</summary>
    public static string RepairLineKey(Guid serviceItemId) => $"REPAIR:{serviceItemId}";
    /// <summary>Manufacturer commitment of a newly purchased replacement device.</summary>
    public static string ReplacementLineKey(Guid assetId) => $"REPLACEMENT:{assetId}";

    public static bool IsContractLine(ContractWarrantyItem item) => item.LineKey == InstallationLineKey || item.LineKey.StartsWith("LINE:", StringComparison.Ordinal);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<IReadOnlyList<ContractWarrantyItem>> RebuildAsync(IWarrantyUnitOfWork data, Guid contractId, Guid quotationId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await data.RemoveContractItemsAsync(contractId, cancellationToken);
        var lines = (await data.ListScheduleLinesAsync(quotationId, cancellationToken))
            .Where(l => l.ProductId is not null && WarrantyCatalogHandlers.AssetScopeOf(l.ProductType) is not null).ToList();
        var keys = lines.Select(l => WarrantyPolicy.KeyFor(WarrantyCategories.Manufacturer, l.ProductId)).Append(WarrantyCategories.InstallationWorkmanship).Distinct().ToList();
        var policies = (await data.ListActivePoliciesAsync(keys, cancellationToken)).ToDictionary(p => p.PolicyKey);
        var links = await data.ListPolicyFaultsAsync(policies.Values.Select(p => p.Id).ToList(), false, cancellationToken);
        var faults = (await data.ListFaultsAsync(links.Select(l => l.FaultId).Distinct().ToList(), cancellationToken)).ToDictionary(f => f.Id);

        var items = new List<ContractWarrantyItem>();
        foreach (var line in lines)
        {
            policies.TryGetValue(WarrantyPolicy.KeyFor(WarrantyCategories.Manufacturer, line.ProductId), out var policy);
            items.Add(Item(contractId, $"LINE:{line.LineNumber}", line.LineNumber, line.ProductId, line.Sku, line.Name, line.Brand, line.Model,
                ProductTypes.Normalize(line.ProductType!), line.Quantity, WarrantyCategories.Manufacturer, policy, links, faults, now));
        }
        policies.TryGetValue(WarrantyCategories.InstallationWorkmanship, out var workmanship);
        items.Add(Item(contractId, InstallationLineKey, null, null, null, "Bảo hành thi công lắp đặt (installation workmanship)", "SmartSolar", null, null, 1,
            WarrantyCategories.InstallationWorkmanship, workmanship, links, faults, now));
        foreach (var item in items) data.AddContractItem(item);
        return items;
    }

    /// <summary>
    /// A stable fingerprint of the schedule (part of what the Manager approves: a later change invalidates the approval). The free-replacement model and terms
    /// are appended only for INDEPENDENT lines, so the fingerprint of a legacy schedule (snapshotted before 2026-12-12) is unchanged.
    /// </summary>
    public static string Fingerprint(IEnumerable<ContractWarrantyItem> items)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("|", items.OrderBy(i => i.LineKey, StringComparer.Ordinal)
            .Select(i => $"{i.LineKey};{i.Status};{i.PolicyId};{i.PolicyVersion};{i.DurationMonths};{i.Quantity}" + ReplacementFingerprint(i)))))).ToLowerInvariant();

    private static string ReplacementFingerprint(ContractWarrantyItem item)
    {
        if (item.ReplacementTermsModel != ReplacementTermsModels.Independent) return "";
        if (item.ReplacementDurationMonths is not { } months) return ";RNONE";
        var faults = string.Join(",", WarrantyEligibilityEngine.Faults(item).Where(f => f.ReplacementEligible).Select(f => f.Code).OrderBy(c => c, StringComparer.Ordinal));
        var terms = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{item.ReplacementConditions}\u001f{item.ReplacementExclusions}")));
        return $";R{months};{faults};{terms}";
    }

    /// <summary>
    /// The end of the free-replacement period: the original warranty start plus the snapshotted replacement months (local calendar months, as every
    /// warranty end). Null when the line has no replacement entitlement or the warranty start is not recorded yet. Computed, never stored.
    /// </summary>
    public static DateTimeOffset? ReplacementEndsAt(ContractWarrantyItem? item, DateTimeOffset? warrantyStartsAt, TimeZoneInfo zone)
        => item?.ReplacementDurationMonths is { } months && warrantyStartsAt is { } start
            ? TimeZoneInfo.ConvertTime(start, zone).AddMonths(months).ToUniversalTime()
            : null;

    public static ContractWarrantyItem BuildItem(Guid contractId, string lineKey, int? lineNumber, Guid? productId, string? sku, string name, string? manufacturer,
        string? model, string? productType, decimal quantity, string category, WarrantyPolicy? policy, IReadOnlyList<WarrantyPolicyFault> links,
        IReadOnlyDictionary<Guid, DiagnosticFault> faults, DateTimeOffset now)
        => Item(contractId, lineKey, lineNumber, productId, sku, name, manufacturer, model, productType, quantity, category, policy, links, faults, now);

    private static ContractWarrantyItem Item(Guid contractId, string lineKey, int? lineNumber, Guid? productId, string? sku, string name, string? manufacturer,
        string? model, string? productType, decimal quantity, string category, WarrantyPolicy? policy, IReadOnlyList<WarrantyPolicyFault> links,
        IReadOnlyDictionary<Guid, DiagnosticFault> faults, DateTimeOffset now)
    {
        var item = new ContractWarrantyItem
        {
            Id = Guid.NewGuid(), ContractId = contractId, LineKey = lineKey, LineNumber = lineNumber, ProductId = productId, Sku = sku, Name = name,
            Manufacturer = manufacturer, Model = model, ProductType = productType, Quantity = quantity, Category = category, CreatedAt = now,
            Status = policy is null ? ContractWarrantyItemStatuses.PolicyMissing : ContractWarrantyItemStatuses.Snapshotted,
            // The policy version's model is copied as agreed: a legacy version keeps the previous replacement rule for this contract.
            ReplacementTermsModel = policy?.ReplacementTermsModel ?? ReplacementTermsModels.Independent,
        };
        if (policy is null) return item;
        item.PolicyId = policy.Id;
        item.PolicyKey = policy.PolicyKey;
        item.PolicyVersion = policy.Version;
        item.Provider = policy.Provider;
        item.ProviderName = policy.ProviderName;
        item.DurationMonths = policy.DurationMonths;
        item.StartRule = policy.StartRule;
        item.Conditions = policy.Conditions;
        item.Exclusions = policy.Exclusions;
        item.RequiredEvidence = policy.RequiredEvidence;
        item.RemedyScope = policy.RemedyScope;
        item.SourceReference = policy.SourceReference;
        item.ReplacementDurationMonths = policy.ReplacementDurationMonths;
        item.ReplacementConditions = policy.ReplacementConditions;
        item.ReplacementExclusions = policy.ReplacementExclusions;
        item.FaultsJson = JsonSerializer.Serialize(links.Where(l => l.PolicyId == policy.Id && faults.ContainsKey(l.FaultId))
            .Select(l => faults[l.FaultId] is var f
                ? new SnapshotFault(f.Id, f.Code, f.Name, f.Description, l.Treatment, l.Treatment == FaultTreatments.Covered && l.ReplacementEligible)
                : null)
            .OrderBy(f => f!.Code, StringComparer.Ordinal).ToList(), Json);
        return item;
    }
}
