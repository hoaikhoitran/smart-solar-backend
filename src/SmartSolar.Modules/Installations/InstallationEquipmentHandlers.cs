using System.Security.Cryptography;
using System.Text;
using SmartSolar.Modules.Common.Notifications;
using SmartSolar.Modules.Common.Results;

namespace SmartSolar.Modules.Installations;

/// <summary>A contracted panel / inverter product whose installed count differs from the accepted quotation (installed 0 = not installed, contracted 0 = not contracted).</summary>
public sealed record EquipmentDifference(Guid ProductId, string ProductType, string? Name, decimal ContractedQuantity, int InstalledQuantity);

/// <summary>An approval step; <see cref="ActorUserId"/> is null in the customer's view (no staff identity).</summary>
public sealed record InstallationApprovalStep(Guid? ActorUserId, string? Reason, DateTimeOffset At);

/// <summary>
/// Installed panels and inverters against the contract's accepted quotation. <see cref="Fingerprint"/> names the exact contracted and installed
/// sets: an approval only counts for the same sets, so registering other equipment afterwards needs new approvals.
/// </summary>
public sealed record EquipmentComparisonView(string Status, IReadOnlyList<EquipmentDifference> Differences, string Fingerprint,
    InstallationApprovalStep? ManagerApproval, InstallationApprovalStep? CustomerApproval, IReadOnlyList<SubstitutionRecordView>? History = null);

/// <summary>A stored substitution decision (staff view): what was approved, by whom, and how it ended.</summary>
public sealed record SubstitutionRecordView(Guid SubstitutionId, string Status, string Fingerprint, Guid QuotationId, Guid ManagerUserId, string ManagerReason,
    DateTimeOffset ManagerApprovedAt, DateTimeOffset? CustomerApprovedAt, DateTimeOffset? CustomerDeclinedAt, string? CustomerDeclineReason,
    DateTimeOffset? SupersededAt, IReadOnlyList<EquipmentDifference> Items);

public static class EquipmentComparisonStatuses
{
    /// <summary>The installed panels and inverters are exactly the contracted products and quantities.</summary>
    public const string Matches = "MATCHES";
    /// <summary>The accepted quotation lists no catalog panel / inverter (legacy or custom lines): nothing to compare against.</summary>
    public const string NotComparable = "NOT_COMPARABLE";
    /// <summary>
    /// The installed panels / inverters differ from the signed contract: completion cannot be reported or accepted until the contracted equipment is
    /// installed (2026-12-14: post-signing substitution is not supported; there is no approval).
    /// </summary>
    public const string Mismatch = "CONTRACT_MISMATCH";
    /// <summary>History only: a COMPLETED installation handed over with differences a Manager had approved (before 2026-12-14). Never shown for an open installation.</summary>
    public const string Approved = "SUBSTITUTION_APPROVED";
    /// <summary>
    /// A project handed over before the equipment check existed, with differences nobody approved: shown as history, never as a pending
    /// requirement (its records are not rewritten).
    /// </summary>
    public const string NotCheckedAtHandover = "NOT_CHECKED_AT_HANDOVER";
}

public sealed partial class InstallationHandlers
{
    /// <summary>
    /// PANEL / INVERTER assets registered by the installation itself (not by a later after-sales replacement, whatever their status now), per
    /// catalog product, against the accepted quotation's panels and inverters: the comparison of a handed-over project never changes afterwards.
    /// </summary>
    private async Task<EquipmentComparisonView> EquipmentComparisonAsync(InstallationProject p, CancellationToken cancellationToken)
    {
        // The comparison (and the fingerprint of historical approvals) covers panels and inverters, as it always did; the signed-equipment rules cover every
        // tracked type (SignedEquipmentDifferencesAsync).
        var contracted = (await unitOfWork.GetContractedEquipmentAsync(p.ContractId, cancellationToken))
            .Where(c => c.ProductType is Catalog.Constants.ProductTypes.SolarPanel or Catalog.Constants.ProductTypes.Inverter).ToList();
        // Units, not rows: a serialised device counts 1, a lot confirmed by quantity counts its quantity.
        var installed = (await unitOfWork.GetAssetsAsync(p.Id, cancellationToken))
            .Where(a => a.ServiceRequestId is null && a.AssetType is AssetTypes.Panel or AssetTypes.Inverter)
            .GroupBy(a => (a.ProductId, a.AssetType)).ToList();
        var fingerprint = Fingerprint(contracted, installed.Select(g => ($"{g.Key.ProductId}", g.Key.AssetType, g.Sum(a => a.Quantity))));
        if (contracted.Count == 0) return new(EquipmentComparisonStatuses.NotComparable, [], fingerprint, null, null);

        var differences = new List<EquipmentDifference>();
        foreach (var c in contracted)
        {
            var count = installed.Where(g => g.Key.ProductId == c.ProductId).Sum(g => g.Sum(a => a.Quantity));
            if (count != c.Quantity) differences.Add(new(c.ProductId, c.ProductType, c.Name, c.Quantity, count));
        }
        foreach (var g in installed.Where(g => g.Key.ProductId is not { } id || contracted.All(c => c.ProductId != id)))
            differences.Add(new(g.Key.ProductId ?? Guid.Empty, g.Key.AssetType == AssetTypes.Panel ? Catalog.Constants.ProductTypes.SolarPanel : Catalog.Constants.ProductTypes.Inverter,
                g.First().Model, 0, g.Sum(a => a.Quantity)));
        if (differences.Count == 0) return new(EquipmentComparisonStatuses.Matches, [], fingerprint, null, null);

        // Only the stored, active decision for exactly this comparison counts (events are the audit trail, not the source).
        var active = await unitOfWork.GetActiveSubstitutionAsync(p.Id, false, cancellationToken);
        var current = active is not null && active.Fingerprint == fingerprint ? active : null;
        var manager = current is null ? null : new InstallationApprovalStep(current.ManagerUserId, current.ManagerReason, current.ManagerApprovedAt);
        // Legacy rows may carry the customer's approval; it is shown as history, it is no longer required.
        var customer = current is { Status: EquipmentSubstitutionStatuses.Approved, CustomerApprovedAt: { } approvedAt }
            ? new InstallationApprovalStep(current.CustomerUserId, null, approvedAt) : null;
        // Owner decision 2026-12-14 (Option B): an open installation that differs from the contract is a mismatch, whatever was approved before; the
        // approval is shown as audit history only (managerApproval). A handed-over installation keeps its historical label.
        var status = p.Status != InstallationStatuses.Completed ? EquipmentComparisonStatuses.Mismatch
            : manager is null ? EquipmentComparisonStatuses.NotCheckedAtHandover
            : EquipmentComparisonStatuses.Approved;
        return new(status, differences, fingerprint, manager, customer);
    }

    /// <summary>Ends the active substitution of the project (SUPERSEDED or CUSTOMER_DECLINED); the row is kept.</summary>
    private static void End(EquipmentSubstitution substitution, string status, DateTimeOffset now, Guid? customerUserId = null, string? reason = null)
    {
        substitution.Status = status;
        if (status == EquipmentSubstitutionStatuses.Superseded) substitution.SupersededAt = now;
        if (status == EquipmentSubstitutionStatuses.CustomerDeclined)
        {
            substitution.CustomerUserId = customerUserId;
            substitution.CustomerDeclinedAt = now;
            substitution.CustomerDeclineReason = reason;
        }
        substitution.UpdatedAt = now;
        substitution.Revision++;
    }

    /// <summary>Installation assets changed: an active approval of the previous panels/inverters no longer applies.</summary>
    private async Task SupersedeActiveSubstitutionAsync(Guid projectId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await unitOfWork.GetActiveSubstitutionAsync(projectId, true, cancellationToken) is { } active)
            End(active, EquipmentSubstitutionStatuses.Superseded, now);
    }

    /// <summary>Stored substitution decisions of the project, oldest first (staff only).</summary>
    private async Task<IReadOnlyList<SubstitutionRecordView>> SubstitutionHistoryAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var records = await unitOfWork.ListSubstitutionsAsync(projectId, cancellationToken);
        if (records.Count == 0) return [];
        var items = (await unitOfWork.GetSubstitutionItemsAsync(records.Select(r => r.Id).ToList(), cancellationToken)).ToLookup(i => i.SubstitutionId);
        return records.Select(r => new SubstitutionRecordView(r.Id, r.Status, r.Fingerprint, r.QuotationId, r.ManagerUserId, r.ManagerReason, Local(r.ManagerApprovedAt)!.Value,
            Local(r.CustomerApprovedAt), Local(r.CustomerDeclinedAt), r.CustomerDeclineReason, Local(r.SupersededAt),
            items[r.Id].Select(i => new EquipmentDifference(i.ProductId ?? Guid.Empty, i.ProductType, i.Name, i.ContractedQuantity, i.InstalledQuantity)).ToList())).ToList();
    }

    private static string Fingerprint(IReadOnlyList<ContractedEquipment> contracted, IEnumerable<(string Product, string Type, int Count)> installed)
    {
        var s = new StringBuilder();
        foreach (var c in contracted.OrderBy(c => c.ProductId)) s.Append("c|").Append(c.ProductId).Append('|').Append(c.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
        foreach (var i in installed.OrderBy(i => i.Product, StringComparer.Ordinal).ThenBy(i => i.Type, StringComparer.Ordinal))
            s.Append("i|").Append(i.Product).Append('|').Append(i.Type).Append('|').Append(i.Count).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.ToString())), 0, 16).ToLowerInvariant();
    }
}
